using System.Threading.RateLimiting;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.RateLimiting;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// What happens to an IGDB call when IGDB is slow, rate-limiting us, or down.
/// </summary>
/// <remarks>
/// <para>
/// Before this, every call was one attempt and <c>EnsureSuccessStatusCode</c>: a single dropped
/// connection became a 500 on somebody's game page, and a bad afternoon at IGDB became thousands
/// of them, each one waiting the full timeout first.
/// </para>
/// <para>
/// Retrying is safe here in a way it usually is not for the verb involved. IGDB's query protocol
/// is a POST with the query in the body, but every call this app makes is a read — there is no
/// IGDB write in the product at all — so a repeated request cannot duplicate anything.
/// </para>
/// </remarks>
public static class IgdbResilience
{
    /// <summary>
    /// IGDB's documented ceiling is four requests a second. The limiter is per process, so a
    /// second instance doubles what IGDB sees; the shared limit belongs with the distributed
    /// cache, which is what stops the instances duplicating each other's work in the first place.
    /// </summary>
    private const int RequestsPerSecond = 4;

    /// <summary>
    /// How many of those game pages may have between them: half, so that whatever walks them leaves the other
    /// half to everything else (ADR 0034 §6).
    /// </summary>
    private const int GamePageRequestsPerSecond = RequestsPerSecond / 2;

    /// <summary>
    /// What game pages may have at once after a quiet moment: two whole pages, so that opening one is as quick as
    /// it was without the share.
    /// </summary>
    internal const int GamePageBurst = 2 * GamePageShare.CallsPerPage;

    /// <summary>
    /// How much may wait for the share: four pages, which is six seconds for the last of them. Past that a page is
    /// refused at once, a 503, rather than keeping somebody for longer than they would wait.
    /// </summary>
    internal const int GamePageQueue = 4 * GamePageShare.CallsPerPage;

    /// <summary>
    /// The order below is the whole design, and the obvious arrangement is wrong.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A Polly pipeline runs outermost first, and the rate limiter used to be outermost. That
    /// paced <em>operations</em> rather than requests: one permit covered the original call and
    /// both of its retries, so four permits a second admitted up to twelve requests a second at
    /// IGDB — three times the limit the limiter exists to keep.
    /// </para>
    /// <para>
    /// So retry is outermost now and the limiter sits below it, where every actual attempt has to
    /// take a permit of its own. The breaker stays above the limiter deliberately: below it, a
    /// call that is going to be refused by an open circuit would first consume a permit and make
    /// real calls queue behind a failure that is already decided.
    /// </para>
    /// <para>
    /// The cost of the new order is latency — three attempts may now each wait for a permit — so a
    /// total timeout bounds the whole operation from the outside.
    /// </para>
    /// <para>
    /// The game pages' share is just above the limiter, so a game page takes its turn there before it can stand
    /// in the queue everybody shares: at half the pace that queue empties, it never fills it.
    /// </para>
    /// </remarks>
    public static IHttpClientBuilder AddIgdbResilience(this IHttpClientBuilder builder)
    {
        // Only what a game page is charged is counted, and nothing else is held up here at all.
        var gamePages = PartitionedRateLimiter.Create<int, bool>(charged => charged > 0
            ? RateLimitPartition.GetTokenBucketLimiter(true, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = GamePageBurst,
                TokensPerPeriod = 1,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1.0 / GamePageRequestsPerSecond),
                QueueLimit = GamePageQueue,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            })
            : RateLimitPartition.GetNoLimiter(false));

        builder.AddResilienceHandler("igdb", pipeline => pipeline

            // The ceiling on everything below, retries and queueing included. Somebody is waiting
            // for a page; half a minute is already longer than they will.
            .AddTimeout(TimeSpan.FromSeconds(30))

            // Twice, quickly. The caller is a page somebody is watching, so this is about riding
            // out a dropped connection or a single 429, not about persistence.
            .AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = 2,
                Delay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true
            })

            // Once half of a sample is failing, stop asking for fifteen seconds. Retrying into an
            // outage turns one upstream failure into three, and every one of them holds a request
            // open here. The features that can live without IGDB - stored lists, profile
            // statistics, the export - do not touch this client at all.
            .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                SamplingDuration = TimeSpan.FromSeconds(30),
                MinimumThroughput = 8,
                FailureRatio = 0.5,
                BreakDuration = TimeSpan.FromSeconds(15)
            })

            .AddRateLimiter(new RateLimiterStrategyOptions
            {
                Name = "GamePages",
                RateLimiter = arguments => gamePages.AcquireAsync(
                    GamePageShare.Charged, GamePageShare.Charged, arguments.Context.CancellationToken)
            })

            // A token bucket rather than a window, and the difference is the whole point: a
            // sliding window hands out its four permits at once and then returns them together a
            // second later, which is an average of four a second made of bursts. Measured, with
            // four a second over four segments: 0, 0, 0, 0, 1003, 1003, 1003, 1003ms.
            //
            // This bucket holds four tokens and gains one every 250ms, so an idle app still serves
            // a page that fans out without waiting - 0, 0, 0, 0, then 264, 512, 760ms - while
            // sustained load settles into one call every ~247ms. Capacity of one would pace
            // strictly, and was measured too, but it charges 250ms to the second and third call of
            // every cold games page and home composite, which are the pages that have to be fast
            // for a crawler. Nothing is gained: four in one second is what four a second allows.
            //
            // A burst waits its turn instead of failing; past the queue's depth it is refused, and
            // Errors/UpstreamBusyHandler.cs turns that into a 503 rather than letting our own
            // throttle look like an application fault.
            .AddRateLimiter(new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = RequestsPerSecond,
                TokensPerPeriod = 1,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1.0 / RequestsPerSecond),
                QueueLimit = 64,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true
            }))

            // Per attempt, innermost, so waiting for a permit is not charged to it. Well inside the
            // client's own 100-second default: a page that is going to fail should fail while the
            // reader is still watching.
            .AddTimeout(TimeSpan.FromSeconds(10)));

        return builder;
    }
}
