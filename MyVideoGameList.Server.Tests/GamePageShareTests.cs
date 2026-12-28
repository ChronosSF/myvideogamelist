using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MyVideoGameList.Server.Services;
using NSubstitute;
using Polly.RateLimiting;

namespace MyVideoGameList.Server.Tests;

/// <summary>
/// Game pages have half of IGDB's calls between them, and what they do with it holds nothing else up
/// (ADR 0034 §6). The limiter is the one <c>Program.cs</c> puts on the client, with IGDB answering at once.
/// </summary>
public class GamePageShareTests
{
    private sealed class Answering : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddHttpClient("Igdb").ConfigurePrimaryHttpMessageHandler(() => new Answering()).AddIgdbResilience();
        return services.BuildServiceProvider();
    }

    private static Task<HttpResponseMessage> Call(ServiceProvider services, CancellationToken cancellationToken = default) =>
        services.GetRequiredService<IHttpClientFactory>().CreateClient("Igdb")
            .PostAsync("https://igdb.test/v4/games", new StringContent(string.Empty), cancellationToken);

    private static Task<HttpResponseMessage> Page(ServiceProvider services, CancellationToken cancellationToken = default) =>
        GamePageShare.ChargeAsync(GamePageShare.CallsPerPage, () => Call(services, cancellationToken));

    [Fact]
    public async Task ACrawlOfGamePages_IsRefusedPastItsShare_AndHoldsNothingElseUp()
    {
        await using var services = Services();
        using var over = new CancellationTokenSource();

        var pages = Enumerable.Range(0, 40).Select(_ => Page(services, over.Token)).ToList();

        // Two pages at once and four that wait. The rest are told so now, not after a queue's length.
        const int letIn = (IgdbResilience.GamePageBurst + IgdbResilience.GamePageQueue) / GamePageShare.CallsPerPage;
        var started = Stopwatch.GetTimestamp();
        while (pages.Count(page => page.IsFaulted) < 40 - letIn && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1))
            await Task.Delay(10);
        var refused = pages.Where(page => page.IsFaulted).ToList();
        Assert.Equal(40 - letIn, refused.Count);
        Assert.All(refused, page =>
        {
            var rejected = Assert.IsType<RateLimiterRejectedException>(page.Exception!.InnerException);
            Assert.NotNull(rejected.RetryAfter);
        });

        // With pages still waiting, a search goes out at once.
        started = Stopwatch.GetTimestamp();
        using var search = await Call(services);
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1), "A search waited behind game pages.");
        Assert.Contains(pages, page => !page.IsCompleted);

        await over.CancelAsync();
        await Task.WhenAll(pages.Select(page => page.ContinueWith(_ => { }, TaskScheduler.Default)));
    }

    [Fact]
    public async Task CallsThatAreNoGamePages_AreNotHeldToTheShare()
    {
        await using var services = Services();

        // More than a share's burst and queue together, all of which the shared queue has room for.
        using var over = new CancellationTokenSource();
        var calls = Enumerable.Range(0, IgdbResilience.GamePageBurst + IgdbResilience.GamePageQueue + 1)
            .Select(_ => Call(services, over.Token)).ToList();

        Assert.DoesNotContain(calls, call => call.IsFaulted);

        await over.CancelAsync();
        await Task.WhenAll(calls.Select(call => call.ContinueWith(_ => { }, TaskScheduler.Default)));
    }

    [Fact]
    public async Task GetGameByIdAsync_ChargesTheWholePageToTheGame_AndItsPartsNothing()
    {
        var charged = new List<(string Path, int Calls)>();
        var igdb = new StubIgdb(_ => """[{"id":7346,"name":"Breath of the Wild"}]""")
        {
            Hold = (path, _) =>
            {
                lock (charged) charged.Add((path, GamePageShare.Charged));
                return Task.CompletedTask;
            },
        };

        Assert.NotNull(await igdb.NewService().GetGameByIdAsync(7346));

        // The game, then its completion times and its related games, in whichever order.
        Assert.Equal(GamePageShare.CallsPerPage, charged.Count);
        Assert.Equal(GamePageShare.CallsPerPage, charged[0].Calls);
        Assert.All(charged.Skip(1), call => Assert.Equal(0, call.Calls));
        Assert.Equal(0, GamePageShare.Charged);
    }

    [Fact]
    public async Task AGamePagesNews_IsChargedToTheShare_AndTheNewsPagesIsNot()
    {
        var charged = new List<int>();
        var igdb = Substitute.For<IIgdbService>();
        igdb.GetSteamAppIdsAsync(Arg.Any<IEnumerable<int>>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            charged.Add(GamePageShare.Charged);
            return new Dictionary<int, int>();
        });
        var news = new SteamNewsService(
            Substitute.For<IHttpClientFactory>(), igdb, new MemoryCache(new MemoryCacheOptions()),
            TimeProvider.System, NullLogger<SteamNewsService>.Instance);

        await news.GetNewsForGameAsync(7346);
        await news.GetLatestNewsAsync([7346]);

        Assert.Equal([1, 0], charged);
    }
}
