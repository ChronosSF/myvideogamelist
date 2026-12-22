using System.Net;
using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using Npgsql;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// Custom lists through the API over PostgreSQL (ADR 0117): the three gates as one query, the sitemap's
/// subquery, the composite key that keeps a game on its own owner's list, the cascades that take a list's
/// games and reports with it, and an admin's hide end to end.
/// </summary>
public class CustomListFlowTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private const int First = 2001;
    private const int Second = 2002;

    /// <summary>A public profile, signed in, with a private list holding both games, the second placed first.</summary>
    private async Task<(HttpClient Browser, UserProfileDto Account, OwnCustomListDto List)> OwnerAsync(string prefix)
    {
        await api.CacheGamesAsync(First, Second);
        var browser = api.CreateBrowser();
        var account = await browser.RegisterAsync(Browsers.NewUserName(prefix));
        await (await browser.SendAsync(HttpMethod.Put, "/api/user/privacy",
            new UpdateProfileVisibilityDto(ProfileVisibility.Public))).ExpectAsync(HttpStatusCode.OK);

        var made = await browser.SendAsync(HttpMethod.Post, "/api/custom-lists",
            new NewCustomListDto("Co-op worth finishing", "For two.", true, First));
        var list = await made.ReadAsync<OwnCustomListDto>(HttpStatusCode.Created);
        await (await browser.SendAsync(HttpMethod.Put, $"/api/custom-lists/{list.ListId}/games/{Second}")).ExpectAsync(HttpStatusCode.OK);
        await (await browser.SendAsync(HttpMethod.Patch, $"/api/custom-lists/{list.ListId}/positions",
            new SetPositionsDto([new PositionDto(Second, -1024)]))).ExpectAsync(HttpStatusCode.NoContent);
        await (await browser.SendAsync(HttpMethod.Put, $"/api/custom-lists/{list.ListId}/games/{First}/note",
            new CustomListNoteDto("The one to start with."))).ExpectAsync(HttpStatusCode.NoContent);

        return (browser, account, list);
    }

    private static Task<HttpResponseMessage> PublishAsync(HttpClient browser, OwnCustomListDto list, string visibility = CustomListVisibility.Public) =>
        browser.SendAsync(HttpMethod.Put, $"/api/custom-lists/{list.ListId}",
            new CustomListDetailsDto(list.Name, list.Description, list.IsRanked, visibility));

    [Fact]
    public async Task APublishedList_IsReadByAnybodyInItsOrder_AndMadePrivateIsTheSame404AndLeavesTheEdge()
    {
        var (owner, account, list) = await OwnerAsync("publisher");
        using var _ = owner;
        using var stranger = api.CreateBrowser();
        var address = $"/api/published-lists/{list.ListId}";

        // Private by default: nobody but its owner has a page.
        await (await stranger.GetAsync(address)).ExpectAsync(HttpStatusCode.NotFound);

        await (await PublishAsync(owner, list)).ExpectAsync(HttpStatusCode.OK);
        var published = await stranger.GetJsonAsync<PublicCustomListDto>(address);
        Assert.Equal([(Second, null), (First, "The one to start with.")], published.Games.Select(g => (g.Id, g.Note)));
        Assert.Equal((account.UserName, 2), (published.Owner!.UserName, published.Total));

        // On the profile and in the sitemap, by the queries PostgreSQL runs.
        Assert.Equal(1, (await stranger.GetJsonAsync<PublicProfileDto>($"/api/users/{account.PublicId}")).Lists);
        var onProfile = Assert.Single((await stranger.GetJsonAsync<PublicCustomListsDto>($"/api/users/{account.PublicId}/lists")).Lists);
        Assert.Equal([Second, First], onProfile.Covers.Select(c => c.Id));
        Assert.Contains(
            await stranger.GetJsonAsync<List<SitemapListDto>>("/api/sitemap/lists"),
            line => line.ListId == list.ListId && line.Name == list.Name);

        var sent = api.Edge.Sent.Count;
        await (await PublishAsync(owner, list, CustomListVisibility.Private)).ExpectAsync(HttpStatusCode.OK);

        await (await stranger.GetAsync(address)).ExpectAsync(HttpStatusCode.NotFound);
        var invalidation = Assert.Single(api.Edge.SentSince(sent));
        Assert.Equal("list made private", invalidation.Reason);
        // Its own address, which no path of the profile's reaches, and the profile's, whose lists section showed it
        // (ADR 0117).
        Assert.Equal([$"/list/{list.ListId}*", $"/u/{account.PublicId}*"], invalidation.Paths);
    }

    [Fact]
    public async Task DeleteAccount_WithAPublishedList_SendsTheListsAddressReadBeforeTheDeleteTookIt()
    {
        var (owner, account, list) = await OwnerAsync("leaving");
        using var _ = owner;
        await (await PublishAsync(owner, list)).ExpectAsync(HttpStatusCode.OK);
        var sent = api.Edge.Sent.Count;

        await (await owner.SendAsync(HttpMethod.Delete, "/api/user", new PasswordConfirmationDto(Browsers.Password)))
            .ExpectAsync(HttpStatusCode.NoContent);

        var invalidation = Assert.Single(api.Edge.SentSince(sent));
        Assert.Equal("account deleted", invalidation.Reason);
        Assert.Equal(
            [$"/u/{account.PublicId}*", $"/list/{list.ListId}*", "/sitemaps/profiles-*", "/sitemaps/lists-*"],
            invalidation.Paths);
    }

    [Fact]
    public async Task APublicListOnAPrivateProfile_IsTheSame404()
    {
        var (owner, account, list) = await OwnerAsync("private");
        using var _ = owner;
        await (await PublishAsync(owner, list)).ExpectAsync(HttpStatusCode.OK);
        await (await owner.SendAsync(HttpMethod.Put, "/api/user/privacy",
            new UpdateProfileVisibilityDto(ProfileVisibility.Private))).ExpectAsync(HttpStatusCode.OK);
        using var stranger = api.CreateBrowser();

        await (await stranger.GetAsync($"/api/published-lists/{list.ListId}")).ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AFourthList_IsRefusedBesideTheName()
    {
        var (owner, _, _) = await OwnerAsync("capped");
        using var browser = owner;
        for (var i = 2; i <= CustomListPolicy.MaxListsPerAccount; i++)
        {
            await (await owner.SendAsync(HttpMethod.Post, "/api/custom-lists", new NewCustomListDto($"List {i}", null, false, null)))
                .ExpectAsync(HttpStatusCode.Created);
        }

        await (await owner.SendAsync(HttpMethod.Post, "/api/custom-lists", new NewCustomListDto("One more", null, false, null)))
            .ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TheDatabase_RefusesAGameOnAnotherAccountsList()
    {
        // The composite key, not a service's check: an item's owner is its list's owner (ADR 0025 §3).
        var (owner, _, list) = await OwnerAsync("mine");
        using var _ = owner;
        using var other = api.CreateBrowser();
        var stranger = await other.RegisterAsync(Browsers.NewUserName("theirs"));
        await using var db = api.Database();
        var listId = await db.CustomLists.Where(l => l.PublicId == list.ListId).Select(l => l.Id).SingleAsync();

        db.CustomListItems.Add(new CustomListItem { CustomListId = listId, UserId = stranger.Id, GameId = 7, AddedAt = DateTimeOffset.UtcNow });

        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(refused.InnerException).SqlState);
    }

    [Fact]
    public async Task AReportedList_HiddenByAnAdmin_LeavesEveryPublicReadAndItsOwnerStillHasIt_AndDeletedTakesItsReports()
    {
        var (owner, account, list) = await OwnerAsync("reported");
        using var _ = owner;
        await (await PublishAsync(owner, list)).ExpectAsync(HttpStatusCode.OK);
        using var reader = api.CreateBrowser();
        await reader.RegisterAsync(Browsers.NewUserName("reader"));
        await (await reader.SendAsync(HttpMethod.Post, "/api/reports",
            new ReportInputDto(account.PublicId, null, ReportReason.Abuse, "The notes.", list.ListId))).ExpectAsync(HttpStatusCode.NoContent);
        using var admin = api.CreateBrowser();
        api.Admins.Name((await admin.RegisterAsync(Browsers.NewUserName("admin"))).Id);

        var item = Assert.Single((await admin.GetJsonAsync<ModerationQueueDto>("/api/admin/moderation")).Lists, l => l.ListId == list.ListId);
        Assert.Equal(["The one to start with."], item.Notes);

        var sent = api.Edge.Sent.Count;
        await (await admin.SendAsync(HttpMethod.Put, $"/api/admin/moderation/lists/{list.ListId}/hidden")).ExpectAsync(HttpStatusCode.NoContent);

        Assert.Equal("list hidden by an admin", Assert.Single(api.Edge.SentSince(sent)).Reason);
        await (await reader.GetAsync($"/api/published-lists/{list.ListId}")).ExpectAsync(HttpStatusCode.NotFound);
        Assert.Equal(0, (await reader.GetJsonAsync<PublicProfileDto>($"/api/users/{account.PublicId}")).Lists);
        var mine = await owner.GetJsonAsync<OwnCustomListDetailDto>($"/api/custom-lists/{list.ListId}");
        Assert.True(mine.List.Hidden);

        // Reported again once shown, then deleted by its owner: the report goes with the list.
        await (await admin.SendAsync(HttpMethod.Delete, $"/api/admin/moderation/lists/{list.ListId}/hidden")).ExpectAsync(HttpStatusCode.NoContent);
        await (await reader.SendAsync(HttpMethod.Post, "/api/reports",
            new ReportInputDto(account.PublicId, null, ReportReason.Spam, null, list.ListId))).ExpectAsync(HttpStatusCode.NoContent);
        await using var db = api.Database();
        var rowId = await db.CustomLists.Where(l => l.PublicId == list.ListId).Select(l => l.Id).SingleAsync();
        Assert.True(await db.ContentReports.AnyAsync(r => r.CustomListId == rowId));

        await (await owner.SendAsync(HttpMethod.Delete, $"/api/custom-lists/{list.ListId}")).ExpectAsync(HttpStatusCode.NoContent);

        Assert.False(await db.ContentReports.AnyAsync(r => r.CustomListId == rowId));
        Assert.False(await db.CustomListItems.AnyAsync(i => i.CustomListId == rowId));
    }

    [Fact]
    public async Task ACuratedList_MadeFromABlock_IsReadByAnybodyUnderAPrivateProfile_AndNoPublicAnswerNamesItsOwner()
    {
        await api.CacheGamesAsync(First, Second);
        using var admin = api.CreateBrowser();
        var account = await admin.RegisterAsync(Browsers.NewUserName("curator"));
        api.Admins.Name(account.Id);
        using var stranger = api.CreateBrowser();

        // The higher id first: an order that fell back to the ids would show here.
        var block = $"name: Short games\ndescription: For a weekend.\nranked: yes\n\n# Second\n{Second} | Four hours.\n# First\n{First}";
        var made = await (await admin.SendAsync(HttpMethod.Post, "/api/admin/curated-lists", new CuratedListInputDto(block)))
            .ReadAsync<OwnCustomListDto>(HttpStatusCode.Created);
        Assert.Equal((true, CustomListVisibility.Private), (made.IsCurated, made.Visibility));

        var address = $"/api/published-lists/{made.ListId}";
        await (await stranger.GetAsync(address)).ExpectAsync(HttpStatusCode.NotFound);
        await (await PublishAsync(admin, made)).ExpectAsync(HttpStatusCode.OK);

        var list = await stranger.GetJsonAsync<PublicCustomListDto>(address);
        Assert.Equal([(Second, "Four hours."), (First, null)], list.Games.Select(g => (g.Id, g.Note)));

        // The answers themselves, not their shapes: a field added later would carry the owner past a typed check.
        foreach (var path in new[] { address, "/api/sitemap/lists" })
        {
            var body = await stranger.GetStringAsync(path);
            Assert.Contains(made.ListId, body);
            Assert.DoesNotContain(account.UserName, body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(account.PublicId, body);
            Assert.DoesNotContain(account.Id, body);
        }

        // The profile, once public, says nothing of it, by the queries PostgreSQL runs.
        await (await admin.SendAsync(HttpMethod.Put, "/api/user/privacy",
            new UpdateProfileVisibilityDto(ProfileVisibility.Public))).ExpectAsync(HttpStatusCode.OK);
        var profile = await stranger.GetJsonAsync<PublicProfileDto>($"/api/users/{account.PublicId}");
        Assert.Equal((0, false), (profile.Lists, profile.Listed));
        Assert.Empty((await stranger.GetJsonAsync<PublicCustomListsDto>($"/api/users/{account.PublicId}/lists")).Lists);

        using var reader = api.CreateBrowser();
        await reader.RegisterAsync(Browsers.NewUserName("reader"));
        await (await reader.SendAsync(HttpMethod.Post, "/api/reports",
            new ReportInputDto(account.PublicId, null, ReportReason.Abuse, null, made.ListId))).ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ACuratedList_WhoseHolderIsNoLongerAnAdmin_RefusesTheirWritesWithAReason_AndTheNextAdminHidesIt()
    {
        await api.CacheGamesAsync(First, Second);
        using var former = api.CreateBrowser();
        var account = await former.RegisterAsync(Browsers.NewUserName("former"));
        api.Admins.Name(account.Id);
        var made = await (await former.SendAsync(HttpMethod.Post, "/api/admin/curated-lists",
            new CuratedListInputDto($"name: Short games\nranked: no\n{First} | Four hours."))).ReadAsync<OwnCustomListDto>(HttpStatusCode.Created);
        await (await PublishAsync(former, made)).ExpectAsync(HttpStatusCode.OK);
        api.Admins.Unname(account.Id);
        var own = $"/api/custom-lists/{made.ListId}";
        var page = $"/api/published-lists/{made.ListId}";

        // Every write there is but two, over HTTP, each with the sentence the editor shows.
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Put, own, new CustomListDetailsDto("Mine now", null, false, CustomListVisibility.Public)),
            (HttpMethod.Put, $"{own}/games/{Second}", null),
            (HttpMethod.Delete, $"{own}/games/{First}", null),
            (HttpMethod.Put, $"{own}/games/{First}/note", new CustomListNoteDto("Mine now.")),
            (HttpMethod.Patch, $"{own}/positions", new SetPositionsDto([new PositionDto(First, 5)])),
        })
        {
            using var refused = await former.SendAsync(method, path, body);
            var problem = await refused.ReadAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(HttpStatusCode.Forbidden);
            Assert.Contains("only an admin can change it", problem.Detail);
        }
        using var stranger = api.CreateBrowser();
        Assert.Equal("Short games", (await stranger.GetJsonAsync<PublicCustomListDto>(page)).Name);

        // The next admin finds it, under the account that holds it, and takes it down with no report.
        using var next = api.CreateBrowser();
        api.Admins.Name((await next.RegisterAsync(Browsers.NewUserName("next"))).Id);
        var row = Assert.Single(
            await next.GetJsonAsync<List<CuratedListDto>>("/api/admin/curated-lists"), l => l.ListId == made.ListId);
        Assert.Equal(new CuratedListDto(made.ListId, "Short games", CustomListVisibility.Public, false, 1, account.UserName), row);
        var sent = api.Edge.Sent.Count;
        await (await next.SendAsync(HttpMethod.Put, $"/api/admin/moderation/lists/{made.ListId}/hidden")).ExpectAsync(HttpStatusCode.NoContent);
        var invalidation = Assert.Single(api.Edge.SentSince(sent));
        Assert.True(invalidation.AtOnce);
        Assert.Equal([$"/list/{made.ListId}*"], invalidation.Paths);
        await (await stranger.GetAsync(page)).ExpectAsync(HttpStatusCode.NotFound);
        await (await former.GetAsync("/api/admin/curated-lists")).ExpectAsync(HttpStatusCode.Forbidden);

        // Shown again, its holder can still take it back themselves, and be rid of it.
        await (await next.SendAsync(HttpMethod.Delete, $"/api/admin/moderation/lists/{made.ListId}/hidden")).ExpectAsync(HttpStatusCode.NoContent);
        await (await stranger.GetAsync(page)).ExpectAsync(HttpStatusCode.OK);
        await (await PublishAsync(former, made, CustomListVisibility.Private)).ExpectAsync(HttpStatusCode.OK);
        await (await stranger.GetAsync(page)).ExpectAsync(HttpStatusCode.NotFound);
        await (await PublishAsync(former, made)).ExpectAsync(HttpStatusCode.Forbidden);
        await (await former.SendAsync(HttpMethod.Delete, own)).ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task ABlockWithProblems_IsAnsweredWithEveryOneAndMakesNothing()
    {
        await api.CacheGamesAsync(First);
        using var admin = api.CreateBrowser();
        var account = await admin.RegisterAsync(Browsers.NewUserName("curator"));
        api.Admins.Name(account.Id);

        // Past two hundred problems, where a ModelState would have stopped counting.
        var block = $"name: Short games\nranked: no\n{First}\n" + string.Join('\n', Enumerable.Repeat("not a game", 220));
        using var refused = await admin.SendAsync(HttpMethod.Post, "/api/admin/curated-lists", new CuratedListInputDto(block));

        var problem = await refused.ReadAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>(HttpStatusCode.BadRequest);
        Assert.Equal(220, problem.Errors["block"].Length);
        Assert.StartsWith("Line 4: ", problem.Errors["block"][0]);
        Assert.True(problem.Extensions.ContainsKey("traceId"));
        await using var db = api.Database();
        Assert.False(await db.CustomLists.AnyAsync(l => l.UserId == account.Id));
    }

    [Fact]
    public async Task TheCard_IsRefusedToAMember()
    {
        using var member = api.CreateBrowser();
        await member.RegisterAsync(Browsers.NewUserName("member"));

        await (await member.SendAsync(HttpMethod.Post, "/api/admin/curated-lists", new CuratedListInputDto("name: Mine\nranked: no\n1")))
            .ExpectAsync(HttpStatusCode.Forbidden);
    }
}
