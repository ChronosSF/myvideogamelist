using System.Threading.RateLimiting;
using Polly.RateLimiting;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// How many game pages may be read from IGDB, so that all of them together spend about half of what it allows and
/// the rest of the site has the other half (ADR 0034 §6).
/// </summary>
/// <remarks>
/// <para>
/// Game pages are what a crawler walks, one uncached game after another, and until this they could spend every call
/// there was: the home page, a search and a member's releases waited behind them, or were refused.
/// </para>
/// <para>
/// Counted in pages, and taken once, before a page's first call, rather than by a limiter on the HTTP client. There
/// it would be asked again for every retry and for the token, and its refusals would pass through the circuit
/// breaker, which takes an outcome it does not handle for a success: a crawl would hold the circuit closed through
/// an outage.
/// </para>
/// </remarks>
internal sealed class GamePageShare
{
    /// <summary>
    /// What a page is reckoned to cost: the game, its completion times and its related games, and the two its news
    /// takes, which a browser asks for once the page runs. The news is reckoned here and never refused, since a page
    /// the edge has kept asks for it too, and a refusal would show as a game with no news.
    /// </summary>
    public const int CallsPerPage = 5;

    /// <summary>How many pages may be read at once after a quiet spell, which is somebody opening several games in tabs.</summary>
    public const int AtOnce = 6;

    /// <summary>
    /// How many more may wait for their turn, ten seconds for the last of them. Past that a page is refused at once,
    /// a 503, rather than keeping somebody for longer than they would wait.
    /// </summary>
    public const int Waiting = 4;

    private readonly TokenBucketRateLimiter pages = new(new TokenBucketRateLimiterOptions
    {
        TokenLimit = AtOnce,
        TokensPerPeriod = 1,
        ReplenishmentPeriod = TimeSpan.FromSeconds(CallsPerPage / (IgdbResilience.RequestsPerSecond / 2.0)),
        QueueLimit = Waiting,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        AutoReplenishment = true,
    });

    /// <summary>Waits for a page's turn, or throws what <c>UpstreamBusyHandler</c> answers with a 503.</summary>
    public async Task TakeAsync(CancellationToken cancellationToken)
    {
        using var turn = await pages.AcquireAsync(1, cancellationToken);
        if (turn.IsAcquired) return;

        const string reason = "Game pages have spent their share of IGDB's calls, and as many are waiting as may.";
        throw turn.TryGetMetadata(MetadataName.RetryAfter, out var after)
            ? new RateLimiterRejectedException(reason, after)
            : new RateLimiterRejectedException(reason);
    }
}
