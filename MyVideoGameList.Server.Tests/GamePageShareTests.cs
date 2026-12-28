using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Services;
using Polly.CircuitBreaker;
using Polly.RateLimiting;

namespace MyVideoGameList.Server.Tests;

/// <summary>
/// Game pages have about half of IGDB's calls between them, and what they do with it neither holds up nor
/// misleads anything else (ADR 0034 §6). Each service here is behind the client <c>Program.cs</c> builds, retries,
/// breaker and limiter included, with an IGDB and a Steam that answer at once.
/// </summary>
public class GamePageShareTests
{
    /// <summary>As many pages as may be let in or kept waiting at one moment.</summary>
    private const int Room = GamePageShare.AtOnce + GamePageShare.Waiting;

    private sealed class Upstreams : HttpMessageHandler
    {
        /// <summary>Whether IGDB answers a query with a 500, asked with how many it has been asked so far.</summary>
        public Func<int, bool> Fails { get; init; } = _ => false;

        /// <summary>Awaited before IGDB answers a query, with the token it was sent under.</summary>
        public Func<CancellationToken, Task> Hold { get; init; } = _ => Task.CompletedTask;

        public ConcurrentQueue<string> Queries { get; } = new();

        /// <summary>How many times IGDB was asked for a page's game, which its parts' queries do not ask for by the id alone.</summary>
        public int Pages => Queries.Count(query => query.Contains("where id = 7346;"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "id.twitch.tv") return Json("""{"access_token":"t","expires_in":5000,"token_type":"bearer"}""");
            if (uri.Host == "api.steampowered.com")
                return Json("""{"appnews":{"newsitems":[{"gid":"1","title":"Patch 1.1","url":"https://steam.test/1","date":1700000000}]}}""");

            var query = await request.Content!.ReadAsStringAsync(cancellationToken);
            Queries.Enqueue(query);
            var fails = Fails(Queries.Count);
            await Hold(cancellationToken);
            if (fails) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            if (uri.AbsolutePath.EndsWith("/external_games")) return Json("""[{"game":7346,"uid":"440","external_game_source":1}]""");
            if (uri.AbsolutePath.EndsWith("/games") && query.Contains("where id = ")) return Json("""[{"id":7346,"name":"Breath of the Wild"}]""");
            return Json(uri.AbsolutePath.EndsWith("/games") && query.Contains("7346") ? """[{"id":7346,"name":"Breath of the Wild"}]""" : "[]");
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static (IgdbService Igdb, SteamNewsService News) Services(Upstreams upstreams)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("Igdb").ConfigurePrimaryHttpMessageHandler(() => upstreams).AddIgdbResilience();
        services.AddHttpClient("Steam").ConfigurePrimaryHttpMessageHandler(() => upstreams);
        var clients = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Igdb:ClientId"] = "id",
            ["Igdb:ClientSecret"] = "secret",
        }).Build();

        var igdb = new IgdbService(clients, configuration, new MemoryCache(new MemoryCacheOptions()), NullLogger<IgdbService>.Instance);
        return (igdb, new SteamNewsService(
            clients, igdb, new MemoryCache(new MemoryCacheOptions()), TimeProvider.System, NullLogger<SteamNewsService>.Instance));
    }

    /// <summary>Asks for this many games nobody has looked at, all at once.</summary>
    private static List<Task<GameDto?>> Crawl(IgdbService igdb, int pages, CancellationToken cancellationToken = default) =>
        [.. Enumerable.Range(1, pages).Select(id => igdb.GetGameByIdAsync(id, cancellationToken))];

    /// <summary>Waits, for a second at most, until this many of the pages have been refused, and answers with those that have.</summary>
    private static async Task<List<Exception>> Refusals(List<Task<GameDto?>> pages, int expected)
    {
        var started = Stopwatch.GetTimestamp();
        while (pages.Count(page => page.IsFaulted) < expected && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1))
            await Task.Delay(10);
        return [.. pages.Where(page => page.IsFaulted).Select(page => page.Exception!.InnerException!)];
    }

    [Fact]
    public async Task ACrawl_IsRefusedPastItsShare_AndASearchStillGoesOut()
    {
        var (igdb, _) = Services(new Upstreams());
        using var over = new CancellationTokenSource();

        var pages = Crawl(igdb, Room + 30, over.Token);

        // Told so at once, and when to come back, rather than after a queue's length.
        var refused = await Refusals(pages, 30);
        Assert.Equal(30, refused.Count);
        Assert.All(refused, refusal => Assert.NotNull(Assert.IsType<RateLimiterRejectedException>(refusal).RetryAfter));

        // Behind the few pages let in, and never behind the crawl: forty pages would be half a minute of IGDB.
        await igdb.GetGamesAsync(search: "zelda", cancellationToken: over.Token).WaitAsync(TimeSpan.FromSeconds(8));
        await over.CancelAsync();
    }

    [Fact]
    public async Task ACrawlDuringAnOutage_DoesNotKeepTheCircuitClosed()
    {
        // The breaker takes an outcome it does not handle for a success, and a refusal is one: seen by it, the
        // refusals of a crawl outnumber the failures of an outage, and everybody waits each of those out.
        var (igdb, _) = Services(new Upstreams { Fails = _ => true });
        using var over = new CancellationTokenSource();

        _ = Crawl(igdb, Room + 60, over.Token);
        var others = Enumerable.Range(1000, 4).Select(id => igdb.GetGamesByIdsUncachedAsync([id], over.Token)).ToList();
        await Task.WhenAll(others.Select(other => other.ContinueWith(_ => { }, TaskScheduler.Default)));

        await Assert.ThrowsAsync<BrokenCircuitException>(() => igdb.GetGamesByIdsUncachedAsync([2000], over.Token));
        await over.CancelAsync();
    }

    [Fact]
    public async Task ACrawl_LeavesTheNewsOnAGamePageThatIsAlreadyKept()
    {
        // A page the edge holds asks the API for nothing but its members' figures and this.
        var (igdb, news) = Services(new Upstreams());
        using var over = new CancellationTokenSource();
        await Refusals(Crawl(igdb, Room + 30, over.Token), 30);

        Assert.NotEmpty(await news.GetNewsForGameAsync(7346, cancellationToken: over.Token));
        await over.CancelAsync();
    }

    [Fact]
    public async Task APage_IsChargedOnce_WhateverItsTokenAndItsRetriesTake()
    {
        // The first page after a deploy, with no token yet, and IGDB failing it once.
        var (igdb, _) = Services(new Upstreams { Fails = asked => asked == 1 });
        using var over = new CancellationTokenSource();
        Assert.NotNull(await igdb.GetGameByIdAsync(7346, over.Token));

        // One page's worth is gone, and perhaps already back.
        Assert.Empty(await Refusals(Crawl(igdb, Room - 1, over.Token), 1));
        await over.CancelAsync();
    }

    [Fact]
    public async Task ReadersOfOneGameAtOnce_ShareOneRead()
    {
        var upstreams = new Upstreams { Hold = _ => Task.Delay(50, CancellationToken.None) };
        var (igdb, _) = Services(upstreams);

        var readers = await Task.WhenAll(Enumerable.Range(0, Room + 30).Select(_ => igdb.GetGameByIdAsync(7346)));

        Assert.All(readers, game => Assert.Equal("Breath of the Wild", game?.Title));
        Assert.Equal(1, upstreams.Pages);
        // The game and its two parts, whoever was waiting for them.
        Assert.Equal(3, upstreams.Queries.Count);
    }
}
