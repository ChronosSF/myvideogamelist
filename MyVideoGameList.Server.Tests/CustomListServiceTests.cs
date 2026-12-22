using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;
using NSubstitute;

namespace MyVideoGameList.Server.Tests;

/// <summary>
/// The owner's side of custom lists (ADR 0117): the cap, the words, the first publication's moment, the
/// games on a list and their order, and which writes take something back from the edge.
/// </summary>
public class CustomListServiceTests
{
    private const string UserId = "user-1";
    private const string OtherUserId = "user-2";

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private sealed class MovingClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ApplicationDbContext NewDb()
    {
        var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        db.Users.Add(new ApplicationUser { Id = UserId, PublicId = "b4kz9q2mxw7c", UserName = "alex", ProfileVisibility = ProfileVisibility.Public });
        db.Users.Add(new ApplicationUser { Id = OtherUserId, PublicId = "7tn3vjh8p0sd", UserName = "sam", ProfileVisibility = ProfileVisibility.Public });
        db.SaveChanges();
        return db;
    }

    private static GameDto Game(int id, string title = "Game") =>
        new(id, title, null, null, null, null, null, null, null, null, null, null, null,
            Platforms: [], Genres: [], Developers: [], Publishers: [], Details: null);

    private static IGameCacheService CacheOf(params GameDto[] games)
    {
        var cache = Substitute.For<IGameCacheService>();
        cache.GetGamesAsync(Arg.Any<IEnumerable<int>>(), Arg.Any<CancellationToken>()).Returns(games);
        return cache;
    }

    private static CustomListService NewService(
        ApplicationDbContext db,
        RecordingEdgeInvalidator? edge = null,
        IGameCacheService? cache = null,
        TimeProvider? clock = null,
        bool admin = false) =>
        new(db, cache ?? CacheOf(), EdgeFakes.Withdrawals(db, edge), Admins(admin ? [UserId] : []), clock ?? new MovingClock(Now));

    private static AdminAccounts Admins(params string[] accountIds)
    {
        var options = Substitute.For<IOptionsMonitor<AdminOptions>>();
        options.CurrentValue.Returns(new AdminOptions { AccountIds = accountIds });
        return new AdminAccounts(options);
    }

    private static NewCustomListDto New(string name = "Co-op worth finishing", int? gameId = null) =>
        new(name, null, IsRanked: false, gameId);

    private static CustomListDetailsDto Details(
        OwnCustomListDto list, string? name = null, string? description = null, string? visibility = null) =>
        new(name ?? list.Name, description ?? list.Description, list.IsRanked, visibility ?? list.Visibility);

    private static async Task<OwnCustomListDto> CreateAsync(CustomListService service, string name = "Co-op worth finishing", int? gameId = null) =>
        (await service.CreateAsync(UserId, New(name, gameId), CustomListPolicy.MaxListsPerAccount)).List!;

    // ---------------------------------------------------------------- making one

    [Fact]
    public async Task CreateAsync_ANewList_IsPrivateUnpublishedAndAddressedByAWellFormedPublicId()
    {
        using var db = NewDb();

        var list = await CreateAsync(NewService(db), "  Co-op   worth finishing  ");

        Assert.Equal("Co-op worth finishing", list.Name);
        Assert.Equal(CustomListVisibility.Private, list.Visibility);
        Assert.Null(list.PublishedAt);
        Assert.False(list.Hidden);
        Assert.Equal(Now, list.CreatedAt);
        Assert.Equal(Now, list.UpdatedAt);
        Assert.True(PublicIdPolicy.IsWellFormed(list.ListId));
        Assert.Empty(list.GameIds);
    }

    [Fact]
    public async Task CreateAsync_WithAGame_PutsItOnTheListInTheSameWrite()
    {
        using var db = NewDb();

        var list = await CreateAsync(NewService(db), gameId: 42);

        Assert.Equal([42], list.GameIds);
        var item = Assert.Single(await db.CustomListItems.ToListAsync());
        Assert.Equal((UserId, 42, (int?)null), (item.UserId, item.GameId, item.Position));
    }

    [Fact]
    public async Task CreateAsync_AtTheCap_IsRefusedBesideTheNameAndMakesNothing()
    {
        using var db = NewDb();
        var service = NewService(db);
        for (var i = 0; i < CustomListPolicy.MaxListsPerAccount; i++) await CreateAsync(service, $"List {i}");

        var refused = await service.CreateAsync(UserId, New("One more"), CustomListPolicy.MaxListsPerAccount);

        Assert.Equal(nameof(NewCustomListDto.Name), refused.Field);
        Assert.Contains("as many as an account can hold", refused.Problem);
        Assert.Equal(CustomListPolicy.MaxListsPerAccount, await db.CustomLists.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_WithNoCap_MakesAListPastThree()
    {
        // An admin's account, whose curated lists are the feature's first (spec §13).
        using var db = NewDb();
        var service = NewService(db);
        for (var i = 0; i < CustomListPolicy.MaxListsPerAccount; i++) await CreateAsync(service, $"List {i}");

        var made = await service.CreateAsync(UserId, New("A fourth"), CustomListPolicy.CapFor(isAdmin: true));

        Assert.NotNull(made.List);
        Assert.Null(CustomListPolicy.CapFor(isAdmin: true));
        Assert.Equal(CustomListPolicy.MaxListsPerAccount, CustomListPolicy.CapFor(isAdmin: false));
    }

    [Fact]
    public async Task CreateAsync_AnotherAccountsLists_DoNotCountTowardsTheCap()
    {
        using var db = NewDb();
        var service = NewService(db);
        for (var i = 0; i < CustomListPolicy.MaxListsPerAccount; i++)
            await service.CreateAsync(OtherUserId, New($"Theirs {i}"), CustomListPolicy.MaxListsPerAccount);

        Assert.NotNull((await service.CreateAsync(UserId, New("Mine"), CustomListPolicy.MaxListsPerAccount)).List);
    }

    // ---------------------------------------------------------------- its words and its visibility

    [Fact]
    public async Task UpdateAsync_PublishedTwice_KeepsTheFirstMomentItWasPublished()
    {
        // "Newest" is built on it, so making a list private and public again does not move it to the front.
        using var db = NewDb();
        var clock = new MovingClock(Now);
        var service = NewService(db, clock: clock);
        var list = await CreateAsync(service);

        clock.Now = Now.AddHours(1);
        var published = (await service.UpdateAsync(UserId, list.ListId, Details(list, visibility: CustomListVisibility.Public))).List!;
        clock.Now = Now.AddHours(2);
        var withdrawn = (await service.UpdateAsync(UserId, list.ListId, Details(published, visibility: CustomListVisibility.Private))).List!;
        clock.Now = Now.AddHours(3);
        var again = (await service.UpdateAsync(UserId, list.ListId, Details(withdrawn, visibility: CustomListVisibility.Public))).List!;

        Assert.Equal(Now.AddHours(1), published.PublishedAt);
        Assert.Equal(Now.AddHours(1), withdrawn.PublishedAt);
        Assert.Equal(Now.AddHours(1), again.PublishedAt);
        // A change of visibility is not a change of what the list says.
        Assert.Equal(Now, again.UpdatedAt);
    }

    [Fact]
    public async Task UpdateAsync_PublicMadePrivate_TakesTheListsOwnAddressOffTheEdge()
    {
        using var db = NewDb();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);
        var list = await CreateAsync(service);
        var published = (await service.UpdateAsync(UserId, list.ListId, Details(list, visibility: CustomListVisibility.Public))).List!;
        Assert.Empty(edge.Sent);

        await service.UpdateAsync(UserId, list.ListId, Details(published, visibility: CustomListVisibility.Private));

        var sent = Assert.Single(edge.Sent);
        Assert.Equal("list made private", sent.Reason);
        // Its own address and its owner's profile, whose lists section shows it, and no sitemap: a crawler pays one
        // 404 for that (spec §11).
        Assert.Equal([$"/list/{list.ListId}*", "/u/b4kz9q2mxw7c*"], sent.Paths);
        Assert.False(sent.AtOnce);
    }

    [Fact]
    public async Task UpdateAsync_PublicRenamed_IsWithdrawnAtItsAddress_WhichShowsTheName()
    {
        using var db = NewDb();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);
        var list = await CreateAsync(service);
        var published = (await service.UpdateAsync(UserId, list.ListId, Details(list, visibility: CustomListVisibility.Public))).List!;

        await service.UpdateAsync(UserId, list.ListId, Details(published, name: "Co-op, finished"));

        var sent = Assert.Single(edge.Sent);
        Assert.Equal("list renamed", sent.Reason);
        Assert.Equal([$"/list/{list.ListId}*", "/u/b4kz9q2mxw7c*"], sent.Paths);
    }

    [Fact]
    public async Task UpdateAsync_ADescriptionRewrittenWhilePublic_IsWithdrawnAndOneWrittenWhereThereWasNoneIsNot()
    {
        using var db = NewDb();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);
        var list = await CreateAsync(service);
        var published = (await service.UpdateAsync(UserId, list.ListId, Details(list, visibility: CustomListVisibility.Public))).List!;

        // Nothing was on the page to take back.
        var described = (await service.UpdateAsync(UserId, list.ListId, Details(published, description: "For two."))).List!;
        Assert.Empty(edge.Sent);

        await service.UpdateAsync(UserId, list.ListId, Details(described, description: "For three."));

        Assert.Equal("list edited", Assert.Single(edge.Sent).Reason);
    }

    [Fact]
    public async Task UpdateAsync_APrivateListRenamed_TakesNothingBack()
    {
        using var db = NewDb();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);
        var list = await CreateAsync(service);

        await service.UpdateAsync(UserId, list.ListId, Details(list, name: "Something else"));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpdateAsync_AnotherAccountsList_IsNotFoundAndUnchanged()
    {
        using var db = NewDb();
        var service = NewService(db);
        var theirs = (await service.CreateAsync(OtherUserId, New("Theirs"), CustomListPolicy.MaxListsPerAccount)).List!;

        var result = await service.UpdateAsync(UserId, theirs.ListId, Details(theirs, name: "Mine now", visibility: CustomListVisibility.Public));

        Assert.True(result.Missing);
        var row = await db.CustomLists.SingleAsync();
        Assert.Equal(("Theirs", CustomListVisibility.Private), (row.Name, row.Visibility));
    }

    [Fact]
    public async Task DeleteAsync_TakesItsGamesAndIsWithdrawnWhateverItWas()
    {
        using var db = NewDb();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);
        var list = await CreateAsync(service, gameId: 7);

        Assert.True(await service.DeleteAsync(UserId, list.ListId));

        Assert.Empty(await db.CustomLists.ToListAsync());
        Assert.Equal("list deleted", Assert.Single(edge.Sent).Reason);
        Assert.False(await service.DeleteAsync(UserId, list.ListId));
    }

    // ---------------------------------------------------------------- its games

    [Fact]
    public async Task AddGameAsync_Twice_KeepsTheFirstMomentAndAddsOneRow()
    {
        using var db = NewDb();
        var clock = new MovingClock(Now);
        var service = NewService(db, clock: clock);
        var list = await CreateAsync(service);

        var first = await service.AddGameAsync(UserId, list.ListId, 5);
        clock.Now = Now.AddMinutes(5);
        var second = await service.AddGameAsync(UserId, list.ListId, 5);

        Assert.Equal(Now, first.Item!.AddedAt);
        Assert.Equal(Now, second.Item!.AddedAt);
        Assert.Single(await db.CustomListItems.ToListAsync());
    }

    [Fact]
    public async Task AddGameAsync_WhenTheListIsFull_IsRefused()
    {
        using var db = NewDb();
        var service = NewService(db);
        var list = await CreateAsync(service);
        var id = (await db.CustomLists.SingleAsync()).Id;
        db.CustomListItems.AddRange(Enumerable.Range(1, CustomListPolicy.MaxGames)
            .Select(gameId => new CustomListItem { CustomListId = id, UserId = UserId, GameId = gameId, AddedAt = Now }));
        await db.SaveChangesAsync();

        var refused = await service.AddGameAsync(UserId, list.ListId, 9999);

        Assert.Null(refused.Item);
        Assert.Contains($"{CustomListPolicy.MaxGames} games", refused.Problem);
        // Already on it is still the answer, full or not.
        Assert.NotNull((await service.AddGameAsync(UserId, list.ListId, 1)).Item);
    }

    [Fact]
    public async Task AddGameAsync_ToAnotherAccountsList_IsNotFound()
    {
        using var db = NewDb();
        var service = NewService(db);
        var theirs = (await service.CreateAsync(OtherUserId, New("Theirs"), CustomListPolicy.MaxListsPerAccount)).List!;

        Assert.True((await service.AddGameAsync(UserId, theirs.ListId, 5)).Missing);
        Assert.Empty(await db.CustomListItems.ToListAsync());
    }

    [Fact]
    public async Task AddGameAsync_ToAPublicList_TakesNothingBackAndRemoveGameAsyncDoes()
    {
        using var db = NewDb();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);
        var list = await CreateAsync(service);
        await service.UpdateAsync(UserId, list.ListId, Details(list, visibility: CustomListVisibility.Public));

        await service.AddGameAsync(UserId, list.ListId, 5);
        Assert.Empty(edge.Sent);

        Assert.Equal(CustomListItemWrite.Done, await service.RemoveGameAsync(UserId, list.ListId, 5));
        Assert.Equal("list edited", Assert.Single(edge.Sent).Reason);
        Assert.Equal(CustomListItemWrite.NotFound, await service.RemoveGameAsync(UserId, list.ListId, 5));
    }

    [Fact]
    public async Task SetNoteAsync_WritesOnOneLineAndWithdrawsOnlyANoteThePageShowed()
    {
        using var db = NewDb();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);
        var list = await CreateAsync(service, gameId: 5);
        await service.UpdateAsync(UserId, list.ListId, Details(list, visibility: CustomListVisibility.Public));

        Assert.Equal(CustomListItemWrite.Done, await service.SetNoteAsync(UserId, list.ListId, 5, "  Best   with\ttwo "));
        Assert.Equal("Best with two", (await db.CustomListItems.SingleAsync()).Note);
        Assert.Empty(edge.Sent);

        Assert.Equal(CustomListItemWrite.Done, await service.SetNoteAsync(UserId, list.ListId, 5, ""));
        Assert.Null((await db.CustomListItems.AsNoTracking().SingleAsync()).Note);
        Assert.Equal("list edited", Assert.Single(edge.Sent).Reason);

        Assert.Equal(CustomListItemWrite.NotFound, await service.SetNoteAsync(UserId, list.ListId, 6, "Not on it"));
    }

    [Fact]
    public async Task GetListAsync_ReadsThePlacedByPositionThenTheRestOldestFirst_AndSkipsAGameTheCacheCannotDescribe()
    {
        using var db = NewDb();
        var clock = new MovingClock(Now);
        var cache = CacheOf(Game(1, "One"), Game(2, "Two"), Game(3, "Three"));
        var service = NewService(db, cache: cache, clock: clock);
        var list = await CreateAsync(service);
        foreach (var gameId in new[] { 1, 2, 3, 4 })
        {
            clock.Now = clock.Now.AddMinutes(1);
            await service.AddGameAsync(UserId, list.ListId, gameId);
        }

        await service.SetPositionsAsync(UserId, list.ListId, [new PositionDto(3, 1024)]);
        var read = (await service.GetListAsync(UserId, list.ListId))!;

        Assert.Equal([3, 1, 2, 4], read.List.GameIds);
        // Game 4 is not in the cache: kept in the ids, left out of what is drawn.
        Assert.Equal([3, 1, 2], read.Games.Select(g => g.Game.Id));
        Assert.Equal(1024, read.Games[0].Position);
        Assert.Null(await service.GetListAsync(OtherUserId, list.ListId));
        Assert.Null(await service.GetListAsync(UserId, "not-an-id"));
    }

    [Fact]
    public async Task SetPositionsAsync_MovesTheListsMomentOnlyForAnOrderNamingAGameOnIt()
    {
        using var db = NewDb();
        var clock = new MovingClock(Now);
        var service = NewService(db, clock: clock);
        var list = await CreateAsync(service, gameId: 1);

        // A stale tab's order, for a game taken off since: nothing moves, so nothing was updated.
        clock.Now = Now.AddDays(1);
        Assert.Equal(CustomListItemWrite.Done, await service.SetPositionsAsync(UserId, list.ListId, [new PositionDto(2, 1024)]));
        Assert.Equal(Now, (await db.CustomLists.AsNoTracking().SingleAsync()).UpdatedAt);

        Assert.Equal(CustomListItemWrite.Done, await service.SetPositionsAsync(UserId, list.ListId, [new PositionDto(1, 1024)]));
        Assert.Equal(Now.AddDays(1), (await db.CustomLists.AsNoTracking().SingleAsync()).UpdatedAt);
    }

    [Fact]
    public async Task GetListsAsync_IsTheOwnersOwnOldestFirst_WithTheCap()
    {
        using var db = NewDb();
        var clock = new MovingClock(Now);
        var service = NewService(db, clock: clock);
        await CreateAsync(service, "First");
        clock.Now = Now.AddDays(1);
        await CreateAsync(service, "Second", gameId: 9);
        await service.CreateAsync(OtherUserId, New("Theirs"), CustomListPolicy.MaxListsPerAccount);

        var mine = await service.GetListsAsync(UserId, CustomListPolicy.MaxListsPerAccount);

        Assert.Equal(["First", "Second"], mine.Lists.Select(l => l.Name));
        Assert.Equal([9], mine.Lists[1].GameIds);
        Assert.Equal(CustomListPolicy.MaxListsPerAccount, mine.Cap);
    }

    [Fact]
    public async Task NothingHere_WritesAnEventOrAnEntry()
    {
        // A list is not a status (ADR 0018): making one, filling it and emptying it touch neither table.
        using var db = NewDb();
        var service = NewService(db);
        var list = await CreateAsync(service, gameId: 1);
        await service.AddGameAsync(UserId, list.ListId, 2);
        await service.RemoveGameAsync(UserId, list.ListId, 1);

        Assert.Empty(await db.UserGameEvents.ToListAsync());
        Assert.Empty(await db.UserGameEntries.ToListAsync());
    }

    // ---------------------------------------------------------------- a curated one, from a block

    private const string Block = "name: Short games\ndescription: For a weekend.\nranked: yes\n# Nine\n9 | Four hours.\n# Two\n2";

    [Fact]
    public async Task CreateCuratedAsync_AGoodBlock_MakesAPrivateCuratedListInTheLinesOrder()
    {
        using var db = NewDb();
        var service = NewService(db, cache: CacheOf(Game(9), Game(2)));

        var result = await service.CreateCuratedAsync(UserId, Block, cap: null);

        Assert.Empty(result.Problems);
        Assert.Equal([9, 2], result.List!.GameIds);
        var list = Assert.Single(await db.CustomLists.ToListAsync());
        Assert.Equal(
            ("Short games", "For a weekend.", true, true, CustomListVisibility.Private, (DateTimeOffset?)null),
            (list.Name, list.Description, list.IsRanked, list.IsCurated, list.Visibility, list.PublishedAt));
        // As the page reads it, by the positions: the ids alone would put 2 first.
        var items = await CustomListService.InListOrder(db.CustomListItems).ToListAsync();
        Assert.Equal([(9, 1024, "Four hours."), (2, 2048, null)], items.Select(i => (i.GameId, i.Position!.Value, i.Note)));
    }

    [Fact]
    public async Task CreateCuratedAsync_AnyProblem_NamesThemAllByLineAndMakesNothing()
    {
        using var db = NewDb();
        // IGDB said it has no game 9, which leaves a tombstone, and did not answer about 2, which leaves nothing.
        db.CachedGames.Add(new CachedGame { GameId = 9, Payload = null, RefreshedAt = Now });
        db.SaveChanges();
        var service = NewService(db, cache: CacheOf(Game(5)));

        var result = await service.CreateCuratedAsync(UserId, "name: Short games\n9\n2\nwhat\n5\n5", cap: null);

        Assert.Null(result.List);
        Assert.Collection(result.Problems,
            p => Assert.Contains("no “ranked:” line", p),
            p => Assert.Equal("Line 2: IGDB has no game with the id 9.", p),
            p => Assert.StartsWith("Line 3: The id 2 could not be checked", p),
            p => Assert.StartsWith("Line 4: This is not", p),
            p => Assert.Equal("Line 6: The game 5 is already on line 5.", p));
        Assert.Empty(db.CustomLists);
        Assert.Empty(db.CustomListItems);
    }

    [Fact]
    public async Task CreateCuratedAsync_HoldsAnAccountToItsCap_WhichAnAdminHasNoneOf()
    {
        using var db = NewDb();
        var service = NewService(db, cache: CacheOf(Game(9), Game(2)));
        for (var i = 0; i < CustomListPolicy.MaxListsPerAccount; i++) await CreateAsync(service, $"List {i}");

        Assert.Contains("as many as an account can hold",
            Assert.Single((await service.CreateCuratedAsync(UserId, Block, CustomListPolicy.CapFor(isAdmin: false))).Problems));
        Assert.NotNull((await service.CreateCuratedAsync(UserId, Block, CustomListPolicy.CapFor(isAdmin: true))).List);
    }

    // ---------------------------------------------------------------- who may write one (spec §13.1)

    /// <summary>A curated list of the owner's, published, with game 1 on it and a note beside it.</summary>
    private static async Task<OwnCustomListDto> PublishedCuratedAsync(ApplicationDbContext db)
    {
        var admin = NewService(db, cache: CacheOf(Game(1)), admin: true);
        var made = (await admin.CreateCuratedAsync(UserId, "name: Short games\ndescription: For two.\nranked: no\n1 | Four hours.", cap: null)).List!;
        return (await admin.UpdateAsync(UserId, made.ListId, Details(made, visibility: CustomListVisibility.Public))).List!;
    }

    [Fact]
    public async Task ACuratedList_HeldByAnAccountNoLongerAnAdmin_TakesNoneOfItsWrites()
    {
        using var db = NewDb();
        var list = await PublishedCuratedAsync(db);
        var before = await db.CustomLists.AsNoTracking().SingleAsync();
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);

        foreach (var details in new[]
        {
            Details(list, name: "Mine now"),
            Details(list, description: "Mine now."),
            Details(list) with { IsRanked = true },
        })
        {
            Assert.True((await service.UpdateAsync(UserId, list.ListId, details)).AdminsOnly);
        }

        Assert.True((await service.AddGameAsync(UserId, list.ListId, 2)).AdminsOnly);
        Assert.Equal(CustomListItemWrite.AdminsOnly, await service.RemoveGameAsync(UserId, list.ListId, 1));
        Assert.Equal(CustomListItemWrite.AdminsOnly, await service.SetNoteAsync(UserId, list.ListId, 1, "Mine now."));
        Assert.Equal(CustomListItemWrite.AdminsOnly, await service.SetPositionsAsync(UserId, list.ListId, [new PositionDto(1, 7)]));

        db.ChangeTracker.Clear();
        var after = await db.CustomLists.SingleAsync();
        Assert.Equal(
            (before.Name, before.Description, before.IsRanked, before.Visibility, before.UpdatedAt),
            (after.Name, after.Description, after.IsRanked, after.Visibility, after.UpdatedAt));
        var item = Assert.Single(await db.CustomListItems.ToListAsync());
        Assert.Equal((1, "Four hours.", 1024), (item.GameId, item.Note, item.Position!.Value));
        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task ACuratedList_HeldByAnAccountNoLongerAnAdmin_IsStillMadePrivateAndThenNotPublic()
    {
        using var db = NewDb();
        var list = await PublishedCuratedAsync(db);
        var edge = new RecordingEdgeInvalidator();
        var service = NewService(db, edge);

        // With other words beside it, as a tab holding an old name would send: the withdrawal is taken, and only it.
        var hidden = await service.UpdateAsync(
            UserId, list.ListId, Details(list, name: "Mine now", visibility: CustomListVisibility.Private));

        Assert.Equal((CustomListVisibility.Private, "Short games"), (hidden.List!.Visibility, hidden.List.Name));
        Assert.Equal("list made private", Assert.Single(edge.Sent).Reason);
        // Asked again, there is nothing left to take back and nothing to refuse.
        Assert.NotNull((await service.UpdateAsync(UserId, list.ListId, Details(hidden.List))).List);
        // Words on a private one are still a write, and so is publishing it.
        Assert.True((await service.UpdateAsync(UserId, list.ListId, Details(hidden.List, name: "Mine now"))).AdminsOnly);
        Assert.True((await service.UpdateAsync(
            UserId, list.ListId, Details(hidden.List, visibility: CustomListVisibility.Public))).AdminsOnly);
        Assert.Equal(CustomListVisibility.Private, (await db.CustomLists.AsNoTracking().SingleAsync()).Visibility);
    }

    [Fact]
    public async Task ACuratedList_HeldByAnAccountNoLongerAnAdmin_IsStillDeleted()
    {
        using var db = NewDb();
        var list = await PublishedCuratedAsync(db);
        var edge = new RecordingEdgeInvalidator();

        Assert.True(await NewService(db, edge).DeleteAsync(UserId, list.ListId));

        Assert.Empty(db.CustomLists);
        Assert.Equal([$"/list/{list.ListId}*"], Assert.Single(edge.Sent).Paths);
    }

    [Fact]
    public async Task ACuratedList_HeldByAnAdmin_TakesEveryWrite()
    {
        using var db = NewDb();
        var list = await PublishedCuratedAsync(db);
        var service = NewService(db, admin: true);

        Assert.Equal("Shorter games", (await service.UpdateAsync(UserId, list.ListId, Details(list, name: "Shorter games"))).List!.Name);
        Assert.NotNull((await service.AddGameAsync(UserId, list.ListId, 2)).Item);
        Assert.Equal(CustomListItemWrite.Done, await service.SetNoteAsync(UserId, list.ListId, 2, "Two."));
        Assert.Equal(CustomListItemWrite.Done, await service.SetPositionsAsync(UserId, list.ListId, [new PositionDto(2, 1)]));
        Assert.Equal(CustomListItemWrite.Done, await service.RemoveGameAsync(UserId, list.ListId, 1));
    }

    [Fact]
    public async Task GetCuratedAsync_NamesEveryCuratedListWhoeverHoldsIt_AndNoMembersList()
    {
        using var db = NewDb();
        var clock = new MovingClock(Now);
        var service = NewService(db, cache: CacheOf(Game(9), Game(2)), clock: clock);
        await CreateAsync(service, "A member's own");
        var first = (await service.CreateCuratedAsync(OtherUserId, Block, cap: null)).List!;
        clock.Now = Now.AddDays(1);
        var second = (await service.CreateCuratedAsync(UserId, Block.Replace("Short", "Long"), cap: null)).List!;

        Assert.Equal(
            [
                new CuratedListDto(second.ListId, "Long games", CustomListVisibility.Private, false, 2, "alex"),
                new CuratedListDto(first.ListId, "Short games", CustomListVisibility.Private, false, 2, "sam"),
            ],
            await service.GetCuratedAsync());
    }

    [Fact]
    public async Task AMembersList_IsNeverCurated()
    {
        using var db = NewDb();

        Assert.False((await CreateAsync(NewService(db))).IsCurated);
    }
}

/// <summary>What a list's words may be (spec §4), on the policy and through the DTOs' attributes.</summary>
public class CustomListPolicyTests
{
    /// <summary>
    /// The attribute as MVC runs it on a record's parameter, which `Validator.TryValidateObject` does not
    /// reach: the attributes are on the constructor's parameters, not the properties.
    /// </summary>
    private static ValidationResult? Check(ListText text, string? value) =>
        new ValidListTextAttribute(text).GetValidationResult(value, new ValidationContext(new object()) { MemberName = "Field" });

    [Theory]
    [InlineData("A")]
    [InlineData("Games everyone should play 🎮")]
    [InlineData("Café crawl")]
    public void NameProblem_AnOrdinaryName_IsFine(string name) => Assert.Null(CustomListPolicy.NameProblem(name));

    [Theory]
    [InlineData("Zero​width", "invisible")]
    [InlineData("Bell\u0007", "control")]
    [InlineData("‍‍", "needs a name")]
    public void NameProblem_WhatNobodyMeansToPublish_IsRefused(string name, string words) =>
        Assert.Contains(words, CustomListPolicy.NameProblem(name));

    [Fact]
    public void NameProblem_PastTheLimit_IsRefusedAndAtItIsNot()
    {
        Assert.Null(CustomListPolicy.NameProblem(new string('a', CustomListPolicy.NameMaxLength)));
        Assert.NotNull(CustomListPolicy.NameProblem(new string('a', CustomListPolicy.NameMaxLength + 1)));
    }

    [Fact]
    public void Description_KeepsItsLineBreaksAndRefusesInvisibleCharacters()
    {
        Assert.Equal("For two.\n\nOr three.", CustomListPolicy.NormaliseDescription("For two.\r\n\r\n\r\n\r\nOr three.  "));
        Assert.Null(CustomListPolicy.DescriptionProblem("For two.\nOr three."));
        Assert.NotNull(CustomListPolicy.DescriptionProblem("For‮two"));
        Assert.NotNull(CustomListPolicy.DescriptionProblem(new string('a', CustomListPolicy.DescriptionMaxLength + 1)));
    }

    [Fact]
    public void Note_IsOneLineAndBlankClearsIt()
    {
        Assert.Equal("Best with two", CustomListPolicy.NormaliseNote("Best\nwith  two"));
        Assert.Null(CustomListPolicy.NormaliseNote("   "));
        Assert.Null(CustomListPolicy.NoteProblem(null));
        Assert.NotNull(CustomListPolicy.NoteProblem(new string('a', CustomListPolicy.NoteMaxLength + 1)));
    }

    [Fact]
    public void ValidListText_RefusesBesideTheFieldAndLeavesABlankNameToRequired()
    {
        Assert.Equal(["Field"], Check(ListText.Name, "Bad​")!.MemberNames);
        // [Required] answers a blank name, so one empty field has one message.
        Assert.Null(Check(ListText.Name, "  "));
        Assert.Null(Check(ListText.Note, null));
        Assert.Null(Check(ListText.Description, "Two\nlines."));
        Assert.NotNull(Check(ListText.Note, new string('a', CustomListPolicy.NoteMaxLength + 1)));
    }
}
