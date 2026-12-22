using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Services;
using NSubstitute;

namespace MyVideoGameList.Server.Tests;

/// <summary>
/// What a public profile publishes, and — more to the point — what it does not.
/// </summary>
/// <remarks>
/// Two gates are under test here rather than one. The account's <c>ProfileVisibility</c> decides
/// whether there is a page, and each review's own visibility decides what appears on it; the
/// narrower of the two always wins. See <c>docs/decisions/0027-usernames-and-public-profiles.md</c>.
/// </remarks>
public class PublicProfileServiceTests
{
    private const string UserId = "user-1";
    private const string OtherUserId = "user-2";

    /// <summary>The two accounts' public ids, which is what every read here is addressed by (ADR 0096).</summary>
    private const string AlexId = "b4kz9q2mxw7c";
    private const string SamId = "7tn3vjh8p0sd";

    private static readonly DateTimeOffset Now = new(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static ApplicationDbContext NewDb()
    {
        var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        db.Database.EnsureCreated();
        return db;
    }

    /// <summary>
    /// The real <see cref="StatsService"/>, deliberately. A substitute would let this suite agree
    /// with a set of figures nothing produces; using the same service the owner's own profile uses
    /// is what makes "the public page and the private one say the same thing" an actual claim.
    /// </summary>
    private static PublicProfileService NewService(
        ApplicationDbContext db, IGameCacheService? igdb = null) =>
        new(db,
            new StatsService(db, new FixedClock(Now)),
            igdb ?? Substitute.For<IGameCacheService>());

    private static void AddAccount(
        ApplicationDbContext db,
        string userId,
        string userName,
        string visibility = ProfileVisibility.Public,
        string? displayName = null,
        string? avatarUrl = null,
        string? bio = null,
        string? publicId = null)
    {
        db.Users.Add(new ApplicationUser
        {
            Id = userId,
            PublicId = publicId ?? (userId == UserId ? AlexId : SamId),
            UserName = userName,
            // Set as Identity would set it, so that a lookup by name, were there one, would find it.
            NormalizedUserName = userName.ToUpperInvariant(),
            Email = $"{userName}@test.local",
            ProfileVisibility = visibility,
            DisplayName = displayName,
            AvatarUrl = avatarUrl,
            Bio = bio
        });
        db.SaveChanges();
    }

    private static short StatusId(ApplicationDbContext db, string key) =>
        db.ListStatuses.Single(s => s.Key == key).Id;

    private static UserGameEntry AddEntry(
        ApplicationDbContext db,
        int gameId,
        string userId = UserId,
        string? status = null,
        short? score = null)
    {
        var entry = new UserGameEntry
        {
            UserId = userId,
            GameId = gameId,
            StatusId = status is null ? null : StatusId(db, status),
            Score = score,
            AddedAt = Now
        };

        db.UserGameEntries.Add(entry);
        db.SaveChanges();
        return entry;
    }

    private static void AddReview(
        ApplicationDbContext db,
        int gameId,
        string userId = UserId,
        string body = "Played it.",
        string visibility = ReviewVisibility.Public,
        short? score = null,
        DateTimeOffset? updatedAt = null,
        DateTimeOffset? hiddenAt = null)
    {
        var entry = AddEntry(db, gameId, userId, score: score);

        db.Reviews.Add(new Review
        {
            UserId = userId,
            Entry = entry,
            Body = body,
            HasSpoilers = false,
            Visibility = visibility,
            CreatedAt = Now,
            UpdatedAt = updatedAt ?? Now,
            HiddenAt = hiddenAt
        });

        db.SaveChanges();
    }

    private static GameDto Game(int id, string title) =>
        new(id, title, null, null, null, null, null, null, null, null, null, null, null,
            [], [], [], [], null);

    private static IGameCacheService IgdbKnowing(params GameDto[] games)
    {
        var igdb = Substitute.For<IGameCacheService>();
        igdb.GetGamesAsync(Arg.Any<IEnumerable<int>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                var wanted = callInfo.Arg<IEnumerable<int>>().ToHashSet();
                return Task.FromResult<IReadOnlyList<GameDto>>(
                    games.Where(g => wanted.Contains(g.Id)).ToList());
            });
        return igdb;
    }

    // ── The visibility gate ───────────────────────────────────────────────────────────

    [Fact]
    public async Task GetProfileAsync_PublicProfile_ReturnsTheirFigures()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddEntry(db, gameId: 11, status: ListStatusKeys.Finished, score: 8);
        AddEntry(db, gameId: 12, status: ListStatusKeys.Playing);

        var profile = await NewService(db).GetProfileAsync(AlexId, default);

        Assert.NotNull(profile);
        Assert.Equal(AlexId, profile.PublicId);
        Assert.Equal("alex", profile.UserName);
        Assert.Equal(2, profile.Library.Tracked);
        Assert.Equal(1, profile.Scores.Scored);
    }

    [Fact]
    public async Task GetProfileAsync_PrivateProfile_ReturnsNull()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex", ProfileVisibility.Private);
        AddEntry(db, gameId: 11, status: ListStatusKeys.Finished);

        Assert.Null(await NewService(db).GetProfileAsync(AlexId, default));
    }

    [Fact]
    public async Task GetProfileAsync_AnIdNobodyHolds_ReturnsNull()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");

        // Indistinguishable from the private case above, and that is the design: telling them apart
        // would answer "does this id have an account here" for somebody who declined to say.
        Assert.Null(await NewService(db).GetProfileAsync("zzzzzzzzzzzz", default));
    }

    [Theory]
    [InlineData("alex")]
    [InlineData("Alex")]
    public async Task GetProfileAsync_TheUserName_IsNeverLookedUp(string typed)
    {
        // ADR 0096: only the id is looked up. A name can change hands, so an address built on one could
        // come to mean somebody else; the page puts the name after the id and redirects a wrong one.
        using var db = NewDb();
        AddAccount(db, UserId, "Alex");

        Assert.Null(await NewService(db).GetProfileAsync(typed, default));
    }

    [Fact]
    public async Task GetProfileAsync_AUserNameThatIsSomebodysId_ChangesNothing()
    {
        // The alphabets overlap, so a username can be the same string as another account's id. No name
        // is ever looked up, so the id still answers with its own account, and the account with that
        // name is still found by its own id.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddAccount(db, OtherUserId, AlexId);
        AddEntry(db, gameId: 11, status: ListStatusKeys.Finished);

        var byAlexsId = await NewService(db).GetProfileAsync(AlexId, default);
        var bySamsId = await NewService(db).GetProfileAsync(SamId, default);

        Assert.NotNull(byAlexsId);
        Assert.Equal("alex", byAlexsId.UserName);
        Assert.Equal(1, byAlexsId.Library.Tracked);
        Assert.NotNull(bySamsId);
        Assert.Equal(AlexId, bySamsId.UserName);
        Assert.Equal(SamId, bySamsId.PublicId);
    }

    [Theory]
    [InlineData("B4KZ9Q2MXW7C")]
    [InlineData("B4kz9q2mxw7c")]
    public async Task GetProfileAsync_TheIdInCapitals_ReturnsNull(string typed)
    {
        // An id is lower case and matched exactly: a spelling in capitals is a string nobody holds, as a
        // copy of the link never has.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");

        Assert.Null(await NewService(db).GetProfileAsync(typed, default));
    }

    [Theory]
    [InlineData("")]
    [InlineData("b4kz9q2mxw7")]
    [InlineData("b4kz9q2mxw7cc")]
    [InlineData("b4kz9q2mxw7a")]
    [InlineData("b4kz9q2mxw7l")]
    public async Task GetProfileAsync_SomethingThatCannotBeAnId_ReturnsNull(string typed)
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");

        Assert.Null(await NewService(db).GetProfileAsync(typed, default));
    }

    [Fact]
    public async Task GetProfileAsync_AnotherUsersRows_AreNeverCounted()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddAccount(db, OtherUserId, "sam");

        AddEntry(db, gameId: 11, status: ListStatusKeys.Finished, score: 8);
        AddEntry(db, gameId: 21, userId: OtherUserId, status: ListStatusKeys.Finished, score: 2);
        AddEntry(db, gameId: 22, userId: OtherUserId, status: ListStatusKeys.Playing);

        var profile = await NewService(db).GetProfileAsync(AlexId, default);

        Assert.NotNull(profile);
        Assert.Equal(1, profile.Library.Tracked);
        Assert.Equal(1, profile.Scores.Scored);
    }

    // ── What crosses the gate ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetProfileAsync_PublicProfile_CarriesWhatTheOwnerWroteAboutThemselves()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex",
            displayName: "Alex Smith",
            avatarUrl: "https://i.imgur.com/removed.png",
            bio: "Mostly RPGs.\n\nSlowly.");

        var profile = await NewService(db).GetProfileAsync(AlexId, default);

        Assert.NotNull(profile);
        // The handle travels as well, and is still the name the page is addressed by.
        Assert.Equal("alex", profile.UserName);
        Assert.Equal("Alex Smith", profile.DisplayName);
        Assert.Equal("https://i.imgur.com/removed.png", profile.AvatarUrl);
        // As written, line breaks and all: the page shows it as plain text.
        Assert.Equal("Mostly RPGs.\n\nSlowly.", profile.Bio);
    }

    [Fact]
    public async Task GetProfileAsync_NothingWrittenAboutThemselves_LeavesAllThreeNull()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");

        var profile = await NewService(db).GetProfileAsync(AlexId, default);

        Assert.NotNull(profile);
        Assert.Null(profile.DisplayName);
        Assert.Null(profile.AvatarUrl);
        Assert.Null(profile.Bio);
    }

    [Fact]
    public async Task GetProfileAsync_PrivateProfileThatWroteAboutThemselves_ReturnsNull()
    {
        // Writing a bio on a private profile publishes nothing: it reaches the page only once the
        // profile is public, with everything else on it.
        using var db = NewDb();
        AddAccount(db, UserId, "alex", ProfileVisibility.Private,
            displayName: "Alex Smith",
            avatarUrl: "https://i.imgur.com/removed.png",
            bio: "Mostly RPGs.");

        Assert.Null(await NewService(db).GetProfileAsync(AlexId, default));
    }

    [Fact]
    public async Task GetProfileAsync_CountsOnlyPublicReviews()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11);
        AddReview(db, gameId: 12, visibility: ReviewVisibility.Private);

        var profile = await NewService(db).GetProfileAsync(AlexId, default);

        Assert.NotNull(profile);
        Assert.Equal(1, profile.Reviews);
    }

    [Fact]
    public async Task GetProfileAsync_MakesNoIgdbCall()
    {
        // The rule this pins is ADR 0023's, extended to the public page: a figure about what
        // somebody has done must not go dark because a third party is. The reviews are the one part
        // that needs game metadata, and they are a separate request for exactly this reason.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddEntry(db, gameId: 11, status: ListStatusKeys.Finished, score: 8);

        var igdb = Substitute.For<IGameCacheService>();
        await NewService(db, igdb).GetProfileAsync(AlexId, default);

        await igdb.DidNotReceiveWithAnyArgs()
            .GetGamesAsync(Arg.Any<IEnumerable<int>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetProfileAsync_PlaythroughFinishDates_ReachTheChartAsCountsButNotTrackingSince()
    {
        // ADR 0047 on the public page. A finish date with no status change behind it is counted on
        // the chart and in the streak — a count per month and the length of a run, the kind of
        // figure 0027 §8 already publishes — while "tracking here since" stays the first status
        // change, of which this account has none. Nothing else about the run crosses: no date, no
        // game, no duration.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        var entry = AddEntry(db, gameId: 11, status: ListStatusKeys.Finished);
        db.UserGamePlaythroughs.Add(new UserGamePlaythrough
        {
            UserId = UserId,
            Entry = entry,
            FinishedOn = new DateOnly(2026, 8, 20),
            CreatedAt = Now,
            UpdatedAt = Now
        });
        db.SaveChanges();

        var profile = await NewService(db).GetProfileAsync(AlexId, default);

        Assert.NotNull(profile);
        Assert.Equal(["2026-08", "2026-09"], profile.Activity.Months.Select(m => m.Month));
        Assert.Equal(1, profile.Activity.Months[0].Finished);
        Assert.Equal(1, profile.Activity.CurrentStreakMonths);
        Assert.Null(profile.Activity.TrackingSince);
    }

    // ── The reviews ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetReviewsAsync_PrivateReviews_AreNeverReturned()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11, body: "Public one.");
        AddReview(db, gameId: 12, body: "Private one.", visibility: ReviewVisibility.Private);

        var page = await NewService(db, IgdbKnowing(Game(11, "One"), Game(12, "Two")))
            .GetReviewsAsync(AlexId, 1, default);

        Assert.NotNull(page);
        Assert.Equal(["Public one."], page.Reviews.Select(r => r.Body));
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task GetReviewsAsync_AReviewAnAdminHid_IsNeitherListedNorCounted()
    {
        // A third gate, and the narrowest: hidden is published nowhere, whatever its author chose
        // (ADR 0076). Left in the total, "2 reviews" over one card would announce it.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11, body: "Shown.");
        AddReview(db, gameId: 12, body: "Hidden.", hiddenAt: Now);
        var service = NewService(db, IgdbKnowing(Game(11, "One"), Game(12, "Two")));

        var page = await service.GetReviewsAsync(AlexId, 1, default);
        var profile = await service.GetProfileAsync(AlexId);

        Assert.NotNull(page);
        Assert.Equal(["Shown."], page.Reviews.Select(r => r.Body));
        Assert.Equal(1, page.Total);
        Assert.Equal(1, profile!.Reviews);
    }

    [Fact]
    public async Task GetReviewsAsync_AnotherUsersReviews_AreNeverReturned()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddAccount(db, OtherUserId, "sam");
        AddReview(db, gameId: 11, body: "Mine.");
        AddReview(db, gameId: 21, userId: OtherUserId, body: "Theirs.");

        var page = await NewService(db, IgdbKnowing(Game(11, "One"), Game(21, "Two")))
            .GetReviewsAsync(AlexId, 1, default);

        Assert.NotNull(page);
        Assert.Equal(["Mine."], page.Reviews.Select(r => r.Body));
    }

    [Fact]
    public async Task GetReviewsAsync_PublicReviewOnAPrivateProfile_IsNotVisible()
    {
        // The narrower gate wins. A review marked public by somebody who has not published their
        // profile is published nowhere — which is the only reading of the two settings that does
        // not surprise whoever set them.
        using var db = NewDb();
        AddAccount(db, UserId, "alex", ProfileVisibility.Private);
        AddReview(db, gameId: 11);

        Assert.Null(await NewService(db, IgdbKnowing(Game(11, "One")))
            .GetReviewsAsync(AlexId, 1, default));
    }

    [Fact]
    public async Task GetReviewsAsync_CarriesTheAuthorsScoreFromTheEntry()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11, score: 9);
        AddReview(db, gameId: 12, updatedAt: Now.AddDays(-1));

        var page = await NewService(db, IgdbKnowing(Game(11, "One"), Game(12, "Two")))
            .GetReviewsAsync(AlexId, 1, default);

        Assert.NotNull(page);
        Assert.Equal((short)9, page.Reviews.Single(r => r.Game.Id == 11).Score);
        // Null rather than zero: writing about a game without scoring it is a real state.
        Assert.Null(page.Reviews.Single(r => r.Game.Id == 12).Score);
    }

    [Fact]
    public async Task GetReviewsAsync_MostRecentlyUpdatedFirst()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11, body: "Oldest.", updatedAt: Now.AddDays(-10));
        AddReview(db, gameId: 12, body: "Newest.", updatedAt: Now);
        AddReview(db, gameId: 13, body: "Middle.", updatedAt: Now.AddDays(-5));

        var page = await NewService(db, IgdbKnowing(Game(11, "A"), Game(12, "B"), Game(13, "C")))
            .GetReviewsAsync(AlexId, 1, default);

        Assert.NotNull(page);
        Assert.Equal(["Newest.", "Middle.", "Oldest."], page.Reviews.Select(r => r.Body));
    }

    [Fact]
    public async Task GetReviewsAsync_PageBeyondTheEnd_IsEmptyRatherThanAnError()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11);

        var page = await NewService(db, IgdbKnowing(Game(11, "One")))
            .GetReviewsAsync(AlexId, 99, default);

        Assert.NotNull(page);
        Assert.Empty(page.Reviews);
        // Still says how many there are, so a client on a stale link can show the way back.
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task GetReviewsAsync_PageAtIntMaxValue_IsEmptyRatherThanAnOverflow()
    {
        // [Range(1, int.MaxValue)] on the controller admits this, and (page - 1) * 20 overflows
        // into a negative offset that PostgreSQL refuses — a 500 for a URL anybody can type. The
        // empty page is answered before any query or IGDB call is made.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11);
        var igdb = IgdbKnowing(Game(11, "One"));

        var page = await NewService(db, igdb).GetReviewsAsync(AlexId, int.MaxValue, default);

        Assert.NotNull(page);
        Assert.Empty(page.Reviews);
        Assert.Equal(1, page.Total);
        Assert.Equal(int.MaxValue, page.Page);
        await igdb.DidNotReceiveWithAnyArgs()
            .GetGamesAsync(Arg.Any<IEnumerable<int>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetReviewsAsync_GameIgdbNoLongerReturns_IsDroppedButStillCounted()
    {
        // Rendering a review against a blank card would be worse than omitting it, and ListService
        // drops an unresolvable entry the same way. The total is about what the user wrote, not
        // about what a third party can still describe, so it keeps counting the row.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddReview(db, gameId: 11, body: "Still known.");
        AddReview(db, gameId: 12, body: "Vanished.", updatedAt: Now.AddDays(-1));

        var page = await NewService(db, IgdbKnowing(Game(11, "One")))
            .GetReviewsAsync(AlexId, 1, default);

        Assert.NotNull(page);
        Assert.Equal(["Still known."], page.Reviews.Select(r => r.Body));
        Assert.Equal(2, page.Total);
    }

    [Fact]
    public async Task GetReviewsAsync_NoReviews_MakesNoIgdbCall()
    {
        // A profile with nothing published must not spend a request asking IGDB about an empty
        // list of ids, which is a query with no answer and a rate limit behind it.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");

        var igdb = Substitute.For<IGameCacheService>();
        var page = await NewService(db, igdb).GetReviewsAsync(AlexId, 1, default);

        Assert.NotNull(page);
        Assert.Empty(page.Reviews);
        await igdb.DidNotReceiveWithAnyArgs()
            .GetGamesAsync(Arg.Any<IEnumerable<int>>(), Arg.Any<CancellationToken>());
    }

    // ── The favourites ────────────────────────────────────────────────────────────────

    private static void AddFavourite(
        ApplicationDbContext db,
        int gameId,
        string userId = UserId,
        DateTimeOffset? addedAt = null,
        int? position = null)
    {
        db.UserFavourites.Add(new UserFavourite
        {
            UserId = userId,
            GameId = gameId,
            AddedAt = addedAt ?? Now,
            Position = position
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task GetProfileAsync_CountsTheirFavourites()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddAccount(db, OtherUserId, "sam");
        AddFavourite(db, gameId: 11);
        AddFavourite(db, gameId: 12);
        AddFavourite(db, gameId: 21, userId: OtherUserId);

        var profile = await NewService(db).GetProfileAsync(AlexId, default);

        Assert.NotNull(profile);
        Assert.Equal(2, profile.Favourites);
    }

    [Fact]
    public async Task GetFavouritesAsync_PrivateProfile_ReturnsNull()
    {
        // The one gate favourites cross. There is no per-favourite visibility: a favourite is made to
        // be shown, and a private profile shows nothing to anybody.
        using var db = NewDb();
        AddAccount(db, UserId, "alex", ProfileVisibility.Private);
        AddFavourite(db, gameId: 11);

        Assert.Null(await NewService(db, IgdbKnowing(Game(11, "One")))
            .GetFavouritesAsync(AlexId, default));
    }

    [Fact]
    public async Task GetFavouritesAsync_AnotherUsersFavourites_AreNeverReturned()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddAccount(db, OtherUserId, "sam");
        AddFavourite(db, gameId: 11);
        AddFavourite(db, gameId: 21, userId: OtherUserId);

        var favourites = await NewService(db, IgdbKnowing(Game(11, "Mine"), Game(21, "Theirs")))
            .GetFavouritesAsync(AlexId, default);

        Assert.NotNull(favourites);
        Assert.Equal(["Mine"], favourites.Games.Select(g => g.Name));
    }

    [Fact]
    public async Task GetFavouritesAsync_MostRecentFirst_AsTheOwnerSeesThem()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddFavourite(db, gameId: 11, addedAt: Now.AddDays(-10));
        AddFavourite(db, gameId: 12, addedAt: Now);
        AddFavourite(db, gameId: 13, addedAt: Now.AddDays(-5));

        var favourites = await NewService(db, IgdbKnowing(Game(11, "A"), Game(12, "B"), Game(13, "C")))
            .GetFavouritesAsync(AlexId, default);

        Assert.NotNull(favourites);
        Assert.Equal([12, 13, 11], favourites.Games.Select(g => g.Id));
    }

    [Fact]
    public async Task GetFavouritesAsync_SomePlacedByHand_ReturnsThemInTheOwnersOrder()
    {
        // A showcase is made to be shown, and its order is part of what it shows (ADR 0064): the
        // favourites placed by hand lead, by position and against their dates, and the rest follow
        // newest first — the order the owner's own page draws.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddFavourite(db, gameId: 11, addedAt: Now.AddDays(-10), position: -1024);
        AddFavourite(db, gameId: 12, addedAt: Now);
        AddFavourite(db, gameId: 13, addedAt: Now.AddDays(-5), position: 2048);
        AddFavourite(db, gameId: 14, addedAt: Now.AddDays(-1));

        var favourites = await NewService(db, IgdbKnowing(Game(11, "A"), Game(12, "B"), Game(13, "C"), Game(14, "D")))
            .GetFavouritesAsync(AlexId, default);

        Assert.NotNull(favourites);
        Assert.Equal([11, 13, 12, 14], favourites.Games.Select(g => g.Id));
    }

    [Fact]
    public async Task GetFavouritesAsync_GameIgdbNoLongerReturns_IsDropped()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddFavourite(db, gameId: 11);
        AddFavourite(db, gameId: 12);

        var favourites = await NewService(db, IgdbKnowing(Game(11, "Still known")))
            .GetFavouritesAsync(AlexId, default);

        Assert.NotNull(favourites);
        Assert.Equal(["Still known"], favourites.Games.Select(g => g.Name));
    }

    [Fact]
    public async Task GetFavouritesAsync_NoFavourites_MakesNoIgdbCall()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");

        var igdb = Substitute.For<IGameCacheService>();
        var favourites = await NewService(db, igdb).GetFavouritesAsync(AlexId, default);

        Assert.NotNull(favourites);
        Assert.Empty(favourites.Games);
        await igdb.DidNotReceiveWithAnyArgs()
            .GetGamesAsync(Arg.Any<IEnumerable<int>>(), Arg.Any<CancellationToken>());
    }

    // ── Custom lists (ADR 0117) ──────────────────────────────────────────────────────────────

    private const string ListId = "q9bdkhz2mx7c";

    private static CustomList AddList(
        ApplicationDbContext db,
        string userId,
        string publicId = ListId,
        string visibility = CustomListVisibility.Public,
        DateTimeOffset? publishedAt = null,
        DateTimeOffset? hiddenAt = null,
        bool curated = false,
        params (int GameId, int? Position, string? Note)[] games)
    {
        var list = new CustomList
        {
            UserId = userId,
            PublicId = publicId,
            Name = "Co-op worth finishing",
            Description = "For two.",
            Visibility = visibility,
            IsRanked = true,
            IsCurated = curated,
            CreatedAt = Now,
            UpdatedAt = Now,
            PublishedAt = publishedAt ?? Now,
            HiddenAt = hiddenAt,
        };
        db.CustomLists.Add(list);
        db.SaveChanges();
        foreach (var (gameId, position, note) in games)
        {
            db.CustomListItems.Add(new CustomListItem
            {
                CustomListId = list.Id, UserId = userId, GameId = gameId, Position = position, Note = note, AddedAt = Now,
            });
        }
        db.SaveChanges();
        return list;
    }

    [Fact]
    public async Task GetPublishedListAsync_APublishedList_ReturnsItsGamesInItsOrderWithTheirNotesAndItsOwner()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex", displayName: "Alex");
        AddList(db, UserId, games: [(1, 2048, "Second."), (2, 1024, null), (3, null, "Unplaced."), (4, null, null)]);
        var service = NewService(db, IgdbKnowing(Game(1, "One"), Game(2, "Two"), Game(3, "Three")));

        var list = await service.GetPublishedListAsync(ListId);

        Assert.NotNull(list);
        Assert.Equal(("Co-op worth finishing", "For two.", true), (list.Name, list.Description, list.IsRanked));
        Assert.Equal((AlexId, "alex", "Alex"), (list.Owner!.PublicId, list.Owner!.UserName, list.Owner!.DisplayName));
        // Game 4 is past what the cache can describe: left out, still counted.
        Assert.Equal([(2, null), (1, "Second."), (3, "Unplaced.")], list.Games.Select(g => (g.Id, g.Note)));
        Assert.Equal(4, list.Total);
    }

    [Theory]
    [InlineData(CustomListVisibility.Private, ProfileVisibility.Public, false)]
    [InlineData(CustomListVisibility.Public, ProfileVisibility.Private, false)]
    [InlineData(CustomListVisibility.Public, ProfileVisibility.Public, true)]
    public async Task GetPublishedListAsync_ShutByAnyOfItsThreeGates_IsTheSameNull(string listVisibility, string profile, bool hidden)
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex", visibility: profile);
        AddList(db, UserId, visibility: listVisibility, hiddenAt: hidden ? Now : null);

        Assert.Null(await NewService(db).GetPublishedListAsync(ListId));
    }

    [Theory]
    [InlineData("zzzzzzzzzzzz")]
    [InlineData("Q9BDKHZ2MX7C")]
    [InlineData("q9bdkhz2mx7")]
    [InlineData("co-op")]
    public async Task GetPublishedListAsync_AnIdNobodyHoldsOrOneThatCannotBeOne_IsNull(string listId)
    {
        // Only the list's own id is looked up (ADR 0117): matched exactly, and never as a name.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddList(db, UserId);

        Assert.Null(await NewService(db).GetPublishedListAsync(listId));
    }

    [Fact]
    public async Task GetListsAsync_ThePublishedOnes_NewestPublishedFirst_WithTheirFirstCovers()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddList(db, UserId, "q9bdkhz2mx7c", publishedAt: Now.AddDays(-2),
            games: [(1, null, null), (2, null, null), (3, null, null), (4, null, null), (5, null, null), (6, null, null)]);
        AddList(db, UserId, "x7cq9bdkhz2m", publishedAt: Now.AddDays(-1));
        AddList(db, UserId, "hz2mx7cq9bdk", visibility: CustomListVisibility.Private);
        AddList(db, UserId, "bdkhz2mx7cq9", hiddenAt: Now);
        var service = NewService(db, IgdbKnowing(Game(1, "One"), Game(3, "Three"), Game(4, "Four"), Game(5, "Five"), Game(6, "Six")));

        var lists = await service.GetListsAsync(AlexId);

        Assert.NotNull(lists);
        Assert.Equal(["x7cq9bdkhz2m", "q9bdkhz2mx7c"], lists.Lists.Select(l => l.ListId));
        Assert.Equal(6, lists.Lists[1].Games);
        // Game 2 is not in the cache, so the row closes up rather than leaving a gap.
        Assert.Equal([1, 3, 4, 5], lists.Lists[1].Covers.Select(c => c.Id));
        Assert.Equal(2, (await service.GetProfileAsync(AlexId))!.Lists);
    }

    [Fact]
    public async Task GetListsAsync_APrivateProfile_IsNull()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex", visibility: ProfileVisibility.Private);
        AddList(db, UserId);

        Assert.Null(await NewService(db).GetListsAsync(AlexId));
    }

    [Fact]
    public async Task GetProfileAsync_APublishedListHoldingAGame_IsEnoughToBeListed_AndAnEmptyOneIsNot()
    {
        // A public figure counts what the page shows (#346): a profile whose only content is a list.
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        var list = AddList(db, UserId);
        Assert.False((await NewService(db).GetProfileAsync(AlexId))!.Listed);

        db.CustomListItems.Add(new CustomListItem { CustomListId = list.Id, UserId = UserId, GameId = 1, AddedAt = Now });
        db.SaveChanges();

        Assert.True((await NewService(db).GetProfileAsync(AlexId))!.Listed);
    }

    [Theory]
    [InlineData(CustomListVisibility.Public, ProfileVisibility.Private, false, true)]
    [InlineData(CustomListVisibility.Public, ProfileVisibility.Public, false, true)]
    [InlineData(CustomListVisibility.Private, ProfileVisibility.Public, false, false)]
    [InlineData(CustomListVisibility.Public, ProfileVisibility.Public, true, false)]
    public async Task GetPublishedListAsync_ACuratedList_IsAskedForEveryGateButTheProfiles_AndNamesNobody(
        string listVisibility, string profile, bool hidden, bool shown)
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex", visibility: profile);
        AddList(db, UserId, visibility: listVisibility, hiddenAt: hidden ? Now : null, curated: true);

        var list = await NewService(db).GetPublishedListAsync(ListId);

        Assert.Equal(shown, list is not null);
        Assert.Null(list?.Owner);
    }

    [Fact]
    public async Task ACuratedList_IsNotOnItsOwnersProfileNorCountedThereNorAReasonToListIt()
    {
        using var db = NewDb();
        AddAccount(db, UserId, "alex");
        AddList(db, UserId, curated: true, games: (1, null, null));
        var service = NewService(db, IgdbKnowing(Game(1, "One")));

        var profile = await service.GetProfileAsync(AlexId);

        Assert.Equal((0, false), (profile!.Lists, profile.Listed));
        Assert.Empty((await service.GetListsAsync(AlexId))!.Lists);
    }
}
