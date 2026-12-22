using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MyVideoGameList.Server.Controllers;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;
using MyVideoGameList.Server.Services.Edge;
using NSubstitute;

namespace MyVideoGameList.Server.Tests;

/// <summary>
/// Which writes take a profile off the edge, with exactly which paths, only once the write is
/// stored, and never at the cost of the write.
/// </summary>
/// <remarks>
/// <para>
/// Through the code that makes each write — the three account endpoints and the two services that
/// delete or rewrite a review — rather than through <see cref="ProfileWithdrawals"/> alone, because
/// the decision that matters is made at the call site: whether the profile was public before the
/// write, whether the review was, and for the two deletes, that nothing read before the write
/// decides anything. A withdrawals class that names the right paths is no use to a controller that
/// never calls it, or calls it before it saves.
/// </para>
/// <para>
/// What a write stored is read back through a scope of its own, not the one the write ran in: the
/// change tracker of the write's own context hands back the object it changed, saved or not.
/// </para>
/// <para>
/// The edge is a fake that records what it was handed. The CloudFront implementation behind the
/// interface is <see cref="CloudFrontEdgeInvalidatorTests"/>'; the AWS client itself is not under
/// test anywhere.
/// </para>
/// </remarks>
public class ProfileWithdrawalTests
{
    // Identity's default rules, which AddIdentityCore applies here and Program.cs relaxes.
    private const string Password = "Password1!";
    private const int GameId = 42;
    private static readonly DateTimeOffset Midday = new(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);

    private const string Sitemaps = "/sitemaps/profiles-*";

    /// <summary>The lists sitemap files, which name a profile in every address they hold (ADR 0117).</summary>
    private const string ListSitemaps = "/sitemaps/lists-*";

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>
    /// One request's worth of the application: Identity over the in-memory store, the services
    /// that write reviews and entries, and <see cref="EdgeInvalidationRegistration"/> as
    /// <c>Program.cs</c> calls it — with the edge it registers replaced by the one under test.
    /// </summary>
    private sealed class Site : IDisposable
    {
        private readonly ServiceProvider root;
        private readonly IServiceScope scope;

        public Site(IEdgeInvalidator edge)
        {
            var store = Guid.NewGuid().ToString();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(store));
            services
                .AddIdentityCore<ApplicationUser>(options =>
                    options.User.AllowedUserNameCharacters = UserNamePolicy.AllowedCharacters)
                .AddEntityFrameworkStores<ApplicationDbContext>();
            services.AddEdgeInvalidation(new ConfigurationBuilder().Build());
            services.AddSingleton(edge);
            services.AddSingleton<TimeProvider>(new FixedClock(Midday));
            services.AddScoped<IUserNameClaimService, UserNameClaimService>();
            services.Configure<AdminOptions>(_ => { });
            services.AddSingleton<AdminAccounts>();
            services.AddSingleton<RepublishLimits>();
            services.AddScoped(_ => Substitute.For<IGameCacheService>());
            services.AddScoped<ReviewService>();
            services.AddScoped<ListService>();
            services.AddScoped<ModerationService>();
            services.AddScoped<ILibraryResetService>(_ => Substitute.For<ILibraryResetService>());

            root = services.BuildServiceProvider();
            scope = root.CreateScope();
        }

        public T Get<T>() where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

        public UserManager<ApplicationUser> Users => Get<UserManager<ApplicationUser>>();

        /// <summary>The account as it is stored, read through a context of its own.</summary>
        public ApplicationUser? StoredUser(string id) => Stored(db => db.Users.SingleOrDefault(u => u.Id == id));

        public Review? StoredReview() => Stored(db => db.Reviews.SingleOrDefault());

        public int StoredEntries() => Stored(db => db.UserGameEntries.Count());

        /// <summary>
        /// Saves the account from somewhere else, as a second tab would: its concurrency stamp moves,
        /// so a save from the copy this request holds is refused as a lost race.
        /// </summary>
        public void ChangeStoredStamp(string id)
        {
            using var fresh = root.CreateScope();
            var db = fresh.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Users.Single(u => u.Id == id).ConcurrencyStamp = Guid.NewGuid().ToString();
            db.SaveChanges();
        }

        private TResult Stored<TResult>(Func<ApplicationDbContext, TResult> read)
        {
            using var fresh = root.CreateScope();
            var db = fresh.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            return read(db);
        }

        public async Task<ApplicationUser> AccountAsync(string userName, string visibility)
        {
            var user = new ApplicationUser
            {
                UserName = userName,
                Email = $"{userName}@test.local",
                ProfileVisibility = visibility,
            };
            var created = await Users.CreateAsync(user, Password);
            Assert.True(created.Succeeded, string.Join(" ", created.Errors.Select(e => e.Description)));
            return user;
        }

        /// <summary>
        /// The controller as a signed-in request reaches it. Sign-in itself is a substitute: the
        /// rename refreshes the cookie and the deletion clears it, and neither is under test here.
        /// </summary>
        public UserController Controller(ApplicationUser user)
        {
            var signIn = Substitute.For<SignInManager<ApplicationUser>>(
                Users,
                Substitute.For<IHttpContextAccessor>(),
                Substitute.For<IUserClaimsPrincipalFactory<ApplicationUser>>(),
                Options.Create(new IdentityOptions()),
                NullLogger<SignInManager<ApplicationUser>>.Instance,
                Substitute.For<IAuthenticationSchemeProvider>(),
                Substitute.For<IUserConfirmation<ApplicationUser>>());

            return new UserController(
                Users,
                signIn,
                Get<ApplicationDbContext>(),
                Substitute.For<IStatsService>(),
                Substitute.For<IHistoryService>(),
                Substitute.For<IUserDataExporter>(),
                Get<ILibraryResetService>(),
                Get<IUserNameClaimService>(),
                Substitute.For<ITrackedNewsService>(),
                Substitute.For<IListNameService>(),
                Get<AdminAccounts>(),
                Get<ProfileWithdrawals>(),
                Get<RepublishLimits>(),
                Get<TimeProvider>())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                            [new Claim(ClaimTypes.NameIdentifier, user.Id)], "Test")),
                    },
                },
            };
        }

        public void Dispose()
        {
            scope.Dispose();
            root.Dispose();
        }
    }

    private static ReviewInputDto Review(string visibility, string body = "Worth every hour.", bool hasSpoilers = false) =>
        new(body, hasSpoilers, visibility, PlaythroughId: null);

    /// <summary>
    /// The one path for everything the edge holds of an account's profile, under any name: its public
    /// id, which a new account draws for itself, and the wildcard (ADR 0096).
    /// </summary>
    private static string ProfileOf(ApplicationUser user) => $"/u/{user.PublicId}*";

    private static void AssertSent(RecordingEdgeInvalidator edge, string reason, params string[] paths)
    {
        var sent = Assert.Single(edge.Sent);
        Assert.Equal(reason, sent.Reason);
        Assert.Equal(paths, sent.Paths);

        // Every one is an account's, and only the three that cannot be repeated without something
        // limited in between skip that account's pace (ADR 0081 §3), with an admin's two, which the
        // account cannot repeat at all (ADR 0076 §5).
        Assert.NotNull(sent.Account);
        Assert.Equal(
            reason is "profile made private" or "profile renamed" or "account deleted"
                or "review hidden by an admin" or "profile details cleared by an admin"
                or "list hidden by an admin",
            sent.AtOnce);
    }

    // ---------------------------------------------------------------------------------------
    // The profile's own three
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task UpdatePrivacy_PublicToPrivate_InvalidatesTheProfileAndTheSitemaps()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        var result = await site.Controller(alice)
            .UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private));

        Assert.IsType<OkObjectResult>(result.Result);
        AssertSent(edge, "profile made private", ProfileOf(alice), Sitemaps, ListSitemaps);
    }

    [Fact]
    public async Task UpdatePrivacy_PublicToPrivate_InvalidatesOnlyOnceTheChangeIsStored()
    {
        // Sent before the save, the invalidation could be answered by a render of the page as it
        // still was, which the edge would then keep for the whole window it was meant to close.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        string? storedWhenSent = null;
        edge.OnInvalidate = _ => storedWhenSent = site.StoredUser(alice.Id)?.ProfileVisibility;

        await site.Controller(alice).UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private));

        Assert.Equal(ProfileVisibility.Private, storedWhenSent);
    }

    [Theory]
    [InlineData(ProfileVisibility.Private, ProfileVisibility.Private)]
    [InlineData(ProfileVisibility.Private, ProfileVisibility.Public)]
    [InlineData(ProfileVisibility.Public, ProfileVisibility.Public)]
    public async Task UpdatePrivacy_NothingWithdrawn_InvalidatesNothing(string from, string to)
    {
        // Already private, published, or saved unchanged: nothing the edge holds has been taken back.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", from);

        await site.Controller(alice).UpdatePrivacy(new UpdateProfileVisibilityDto(to));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpdateUserName_PublicProfile_InvalidatesTheProfileUnderEveryNameAndTheSitemaps()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        string? storedWhenSent = null;
        edge.OnInvalidate = _ => storedWhenSent = site.StoredUser(alice.Id)?.UserName;

        var result = await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("alicia"));

        Assert.IsType<OkObjectResult>(result.Result);
        // One path, whatever the names: the page cached under the old one has to go, since the origin
        // answers there with a redirect now, and every address of the profile starts with its id.
        AssertSent(edge, "profile renamed", ProfileOf(alice), Sitemaps, ListSitemaps);
        Assert.Equal("alicia", storedWhenSent);
    }

    [Fact]
    public async Task UpdateUserName_PrivateProfile_InvalidatesNothing()
    {
        // Neither name serves this profile to anybody, so the edge holds nothing of it.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);

        await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("alicia"));

        Assert.Equal("alicia", site.StoredUser(alice.Id)?.UserName);
        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpdateUserName_ChangeOfCaseOnPublicProfile_InvalidatesTheProfileAndTheSitemaps()
    {
        // The page cached under the old spelling — the one the site linked to until now — has to
        // go, since the origin answers there with a redirect now, under the same id as every spelling.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        string? storedWhenSent = null;
        edge.OnInvalidate = _ => storedWhenSent = site.StoredUser(alice.Id)?.UserName;

        await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("Alice"));

        AssertSent(edge, "profile renamed", ProfileOf(alice), Sitemaps, ListSitemaps);
        Assert.Equal("Alice", storedWhenSent);
    }

    [Fact]
    public async Task UpdateUserName_ChangeOfCaseOnPrivateProfile_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);

        await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("Alice"));

        Assert.Equal("Alice", site.StoredUser(alice.Id)?.UserName);
        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpdateUserName_NameTaken_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        await site.AccountAsync("bob", ProfileVisibility.Public);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        var result = await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("bob"));

        Assert.IsNotType<OkObjectResult>(result.Result);
        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task DeleteAccount_PublicProfile_InvalidatesTheProfileAndTheSitemapsOnceItIsGone()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var goneWhenSent = false;
        edge.OnInvalidate = _ => goneWhenSent = site.StoredUser(alice.Id) is null;

        var result = await site.Controller(alice).DeleteAccount(new PasswordConfirmationDto(Password));

        Assert.IsType<NoContentResult>(result);
        AssertSent(edge, "account deleted", ProfileOf(alice), Sitemaps, ListSitemaps);
        Assert.True(goneWhenSent);
    }

    [Fact]
    public async Task DeleteAccount_PrivateProfile_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);

        await site.Controller(alice).DeleteAccount(new PasswordConfirmationDto(Password));

        Assert.Null(site.StoredUser(alice.Id));
        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task DeleteAccount_WrongPassword_InvalidatesNothing()
    {
        // Nothing was deleted, so nothing is withdrawn.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        var result = await site.Controller(alice).DeleteAccount(new PasswordConfirmationDto("not-the-password"));

        Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.Empty(edge.Sent);
    }

    // ---------------------------------------------------------------------------------------
    // What a public profile says about its owner (ADR 0056)
    // ---------------------------------------------------------------------------------------

    private static readonly UpdateProfileDetailsDto Shown =
        new("Alice Liddell", "https://i.imgur.com/removed.png", "Mostly RPGs.");

    [Fact]
    public async Task UpdateProfileDetails_FirstSetOnAPublicProfile_InvalidatesNothing()
    {
        // From nothing to something publishes, as a first review does: it reaches the page when the
        // window closes, like any new content.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        var result = await site.Controller(alice).UpdateProfileDetails(Shown);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Empty(edge.Sent);
    }

    public static TheoryData<UpdateProfileDetailsDto> WhatTakesSomethingBack() =>
    [
        Shown with { DisplayName = "Alice" },
        Shown with { DisplayName = null },
        Shown with { AvatarUrl = "https://avatars.githubusercontent.com/u/9919?v=4" },
        Shown with { AvatarUrl = null },
        Shown with { Bio = "Mostly RPGs, slowly." },
        Shown with { Bio = "   " },
    ];

    [Theory]
    [MemberData(nameof(WhatTakesSomethingBack))]
    public async Task UpdateProfileDetails_ShownValueRewrittenOrCleared_InvalidatesTheProfileOnlyOnceStored(
        UpdateProfileDetailsDto rewrite)
    {
        // A rewritten or cleared value takes back what the page showed, as an edited review does.
        // The profile's page only: the sitemap lists names, and no name changed.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Controller(alice).UpdateProfileDetails(Shown);
        ApplicationUser? storedWhenSent = null;
        edge.OnInvalidate = _ => storedWhenSent = site.StoredUser(alice.Id);

        var result = await site.Controller(alice).UpdateProfileDetails(rewrite);

        Assert.IsType<OkObjectResult>(result.Result);
        AssertSent(edge, "profile details changed", ProfileOf(alice));
        Assert.NotNull(storedWhenSent);
        Assert.Equal(DisplayNamePolicy.Normalise(rewrite.DisplayName), storedWhenSent.DisplayName);
        Assert.Equal(AvatarUrlPolicy.Normalise(rewrite.AvatarUrl), storedWhenSent.AvatarUrl);
        Assert.Equal(BioPolicy.Normalise(rewrite.Bio), storedWhenSent.Bio);
    }

    [Fact]
    public async Task UpdateProfileDetails_SavedAgainAsTheSameStoredValues_InvalidatesNothing()
    {
        // Typed differently but stored the same: nothing the page showed has been taken back, and a
        // save button pressed in a loop is not a way to spend money (ADR 0058 §1).
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Controller(alice).UpdateProfileDetails(Shown);

        await site.Controller(alice).UpdateProfileDetails(
            new UpdateProfileDetailsDto("  Alice   Liddell ", " https://i.imgur.com/removed.png ", "Mostly RPGs.\r\n"));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpdateProfileDetails_PrivateProfile_InvalidatesNothing()
    {
        // A private profile serves nothing at the edge to take back.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        await site.Controller(alice).UpdateProfileDetails(Shown);

        await site.Controller(alice).UpdateProfileDetails(new UpdateProfileDetailsDto(null, null, null));

        Assert.Null(site.StoredUser(alice.Id)?.Bio);
        Assert.Empty(edge.Sent);
    }

    // ---------------------------------------------------------------------------------------
    // An admin's withdrawals (ADR 0076 §5)
    // ---------------------------------------------------------------------------------------

    /// <summary>A review of the game by this author, with a reader's open report of it, which a hide needs.</summary>
    private static async Task<int> PublishedReviewAsync(Site site, ApplicationUser author, string visibility = ReviewVisibility.Public)
    {
        var reviewId = (await site.Get<ReviewService>().UpsertAsync(author.Id, GameId, Review(visibility))).Id;
        Reported(site, reviewId: reviewId);
        return reviewId;
    }

    /// <summary>A reader's open report of a review or of a profile: an admin acts from one (ADR 0076 §3).</summary>
    private static void Reported(Site site, int? reviewId = null, string? profileUserId = null)
    {
        var db = site.Get<ApplicationDbContext>();
        db.ContentReports.Add(new ContentReport
        {
            UserId = "a-reader",
            ReviewId = reviewId,
            ProfileUserId = profileUserId,
            Reason = ReportReason.Spam,
            CreatedAt = Midday,
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task HideReviewAsync_PublicReview_InvalidatesTheProfileOnlyOnceStored()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviewId = await PublishedReviewAsync(site, alice);
        DateTimeOffset? storedWhenSent = null;
        edge.OnInvalidate = _ => storedWhenSent = site.StoredReview()?.HiddenAt;

        Assert.True(await site.Get<ModerationService>().HideReviewAsync(reviewId));

        AssertSent(edge, "review hidden by an admin", ProfileOf(alice));
        Assert.Equal(Midday, storedWhenSent);
    }

    [Fact]
    public async Task HideReviewAsync_PrivateReview_InvalidatesTheProfileAnyway()
    {
        // Decided by nothing else it read, as a delete is: its author can publish it between the hide's
        // read and its save, and a review has no stamp to refuse the save on (ADR 0076 §5).
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviewId = await PublishedReviewAsync(site, alice, ReviewVisibility.Private);

        await site.Get<ModerationService>().HideReviewAsync(reviewId);

        AssertSent(edge, "review hidden by an admin", ProfileOf(alice));
    }

    [Fact]
    public async Task HideReviewAsync_OnAPrivateProfile_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        var reviewId = await PublishedReviewAsync(site, alice);

        await site.Get<ModerationService>().HideReviewAsync(reviewId);

        Assert.NotNull(site.StoredReview()?.HiddenAt);
        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task HideReviewAsync_AlreadyHidden_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviewId = await PublishedReviewAsync(site, alice);
        await site.Get<ModerationService>().HideReviewAsync(reviewId);
        edge.Sent.Clear();

        await site.Get<ModerationService>().HideReviewAsync(reviewId);

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task ShowReviewAsync_InvalidatesNothing()
    {
        // Shown again publishes, and waits out the window like a new review.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviewId = await PublishedReviewAsync(site, alice);
        await site.Get<ModerationService>().HideReviewAsync(reviewId);
        edge.Sent.Clear();

        Assert.True(await site.Get<ModerationService>().ShowReviewAsync(reviewId));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpsertAsync_AHiddenReviewRewritten_InvalidatesNothingAndStaysHidden()
    {
        // Hidden was published nowhere, so rewriting it takes nothing back; and an edit is not the way
        // back, an admin is (ADR 0076 §3).
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviewId = await PublishedReviewAsync(site, alice);
        await site.Get<ModerationService>().HideReviewAsync(reviewId);
        edge.Sent.Clear();

        var saved = await site.Get<ReviewService>().UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public, "Toned down."));

        Assert.Empty(edge.Sent);
        Assert.Equal(Midday, saved.HiddenAt);
        Assert.Equal(("Toned down.", Midday), (site.StoredReview()?.Body, site.StoredReview()?.HiddenAt));
    }

    [Fact]
    public async Task HideReviewAsync_EdgeThrows_TheReviewIsHidden()
    {
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviewId = await PublishedReviewAsync(site, alice);

        Assert.True(await site.Get<ModerationService>().HideReviewAsync(reviewId));

        Assert.Equal(1, edge.Calls);
        Assert.NotNull(site.StoredReview()?.HiddenAt);
    }

    [Fact]
    public async Task ClearProfileAsync_AShownValueCleared_InvalidatesTheProfileOnlyOnceStored()
    {
        // The owner's eighth event, made by an admin and sent at once: the page only, since no name
        // changed.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Controller(alice).UpdateProfileDetails(Shown);
        edge.Sent.Clear();
        string? bioWhenSent = "unread";
        edge.OnInvalidate = _ => bioWhenSent = site.StoredUser(alice.Id)?.Bio;

        Reported(site, profileUserId: alice.Id);

        var result = await site.Get<ModerationService>().ClearProfileAsync(alice.Id, new ClearProfileDto(false, false, Bio: true));

        Assert.Equal(ProfileClear.Cleared, result);
        AssertSent(edge, "profile details cleared by an admin", ProfileOf(alice));
        Assert.Null(bioWhenSent);
    }

    [Fact]
    public async Task ClearProfileAsync_NothingThereToClear_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        Reported(site, profileUserId: alice.Id);

        await site.Get<ModerationService>().ClearProfileAsync(alice.Id, new ClearProfileDto(true, true, true));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task ClearProfileAsync_PrivateProfile_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        await site.Controller(alice).UpdateProfileDetails(Shown);

        Reported(site, profileUserId: alice.Id);

        await site.Get<ModerationService>().ClearProfileAsync(alice.Id, new ClearProfileDto(true, true, true));

        Assert.Null(site.StoredUser(alice.Id)?.DisplayName);
        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task ClearProfileAsync_EdgeThrows_TheFieldsAreCleared()
    {
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Controller(alice).UpdateProfileDetails(Shown);

        Reported(site, profileUserId: alice.Id);

        var result = await site.Get<ModerationService>().ClearProfileAsync(alice.Id, new ClearProfileDto(true, false, false));

        Assert.Equal(ProfileClear.Cleared, result);
        Assert.Equal(1, edge.Calls);
        Assert.Null(site.StoredUser(alice.Id)?.DisplayName);
    }

    // ---------------------------------------------------------------------------------------
    // A review on a public profile
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task UpsertAsync_PublicReviewMadePrivate_InvalidatesTheProfileOnlyOnceStored()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));
        string? storedWhenSent = null;
        edge.OnInvalidate = _ => storedWhenSent = site.StoredReview()?.Visibility;

        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Private));

        // No sitemap: a review changes nobody's place in it.
        AssertSent(edge, "review made private", ProfileOf(alice));
        Assert.Equal(ReviewVisibility.Private, storedWhenSent);
    }

    [Fact]
    public async Task UpsertAsync_PublicReviewEdited_InvalidatesTheProfileOnlyOnceStored()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public, "First thoughts."));
        string? storedWhenSent = null;
        edge.OnInvalidate = _ => storedWhenSent = site.StoredReview()?.Body;

        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public, "Second thoughts."));

        AssertSent(edge, "review edited", ProfileOf(alice));
        Assert.Equal("Second thoughts.", storedWhenSent);
    }

    [Fact]
    public async Task UpsertAsync_SpoilerWarningAddedToAPublicReview_InvalidatesTheProfile()
    {
        // The edge still shows the words openly that their author now wants behind the warning.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public, hasSpoilers: true));

        AssertSent(edge, "review edited", ProfileOf(alice));
    }

    [Fact]
    public async Task UpsertAsync_PublicReviewSavedAgainUnchanged_InvalidatesNothing()
    {
        // Nothing taken back. Its move to the top of the list is content, and a save button pressed
        // in a loop must not be a way to spend money.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpsertAsync_FirstReview_InvalidatesNothing()
    {
        // Publishing is not withdrawing: a new review reaches the page when the TTL runs out.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        await site.Get<ReviewService>().UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        Assert.Empty(edge.Sent);
    }

    [Theory]
    [InlineData(ReviewVisibility.Private)]
    [InlineData(ReviewVisibility.Public)]
    public async Task UpsertAsync_PrivateReviewRewritten_InvalidatesNothing(string rewrittenAs)
    {
        // A private review was on no page, whether it stays private or is published now.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Private, "First thoughts."));

        await reviews.UpsertAsync(alice.Id, GameId, Review(rewrittenAs, "Second thoughts."));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task UpsertAsync_PublicReviewOnAPrivateProfile_InvalidatesNothing()
    {
        // The narrower gate wins (ADR 0027 §6): this review was visible to nobody.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Private));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task DeleteAsync_PublicReview_InvalidatesTheProfileOnlyOnceItIsGone()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));
        var goneWhenSent = false;
        edge.OnInvalidate = _ => goneWhenSent = site.StoredReview() is null;

        Assert.True(await reviews.DeleteAsync(alice.Id, GameId));

        AssertSent(edge, "review deleted", ProfileOf(alice));
        Assert.True(goneWhenSent);
    }

    [Fact]
    public async Task DeleteAsync_RequestCancelledAfterTheCommit_StillInvalidates()
    {
        // The reader closing the tab once the delete is stored must not cancel the invalidation of
        // what the database has already withdrawn: the lookup after the commit takes no token.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));
        using var request = new CancellationTokenSource();
        site.Get<ApplicationDbContext>().SavedChanges += (_, _) => request.Cancel();

        Assert.True(await reviews.DeleteAsync(alice.Id, GameId, request.Token));

        AssertSent(edge, "review deleted", ProfileOf(alice));
    }

    [Fact]
    public async Task DeleteAsync_PrivateReview_InvalidatesTheProfileAnyway()
    {
        // Private as the delete read it is not private as the delete took it: another of the
        // author's requests can publish it in between, and a render can put it at the edge. So the
        // delete asks nothing of it, at the price of a path where there was nothing to withdraw.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Private));

        Assert.True(await reviews.DeleteAsync(alice.Id, GameId));

        AssertSent(edge, "review deleted", ProfileOf(alice));
    }

    [Fact]
    public async Task DeleteAsync_ReviewOnAPrivateProfile_InvalidatesNothing()
    {
        // The one question left, asked after the commit: a private profile serves nothing to
        // withdraw, and a profile made private in between sent its own invalidation.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        Assert.True(await reviews.DeleteAsync(alice.Id, GameId));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task DeleteEntryAsync_TakingAPublicReviewWithIt_InvalidatesTheProfileOnlyOnceItIsGone()
    {
        // Deleting everything recorded about a game deletes its review through the cascade.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Get<ReviewService>().UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));
        var goneWhenSent = false;
        edge.OnInvalidate = _ => goneWhenSent = site.StoredEntries() == 0;

        Assert.True(await site.Get<ListService>().DeleteEntryAsync(alice.Id, GameId));

        AssertSent(edge, "entry deleted", ProfileOf(alice));
        Assert.True(goneWhenSent);
    }

    [Theory]
    [InlineData(ReviewVisibility.Private)]
    [InlineData(null)]
    public async Task DeleteEntryAsync_WithAPrivateReviewOrNone_InvalidatesTheProfileAnyway(string? review)
    {
        // The rule this pins: whatever the entry held. Between any question asked before the delete
        // and the cascade that settles it, the user's own request can publish the review, or write
        // one where there was none. So "it had a public review" and "it had a review at all" are
        // overtaken the same way. Nothing is asked, and a game with no review costs a path.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Get<ListService>().SetScoreAsync(alice.Id, GameId, 8);
        if (review is not null) await site.Get<ReviewService>().UpsertAsync(alice.Id, GameId, Review(review));

        Assert.True(await site.Get<ListService>().DeleteEntryAsync(alice.Id, GameId));

        AssertSent(edge, "entry deleted", ProfileOf(alice));
    }

    [Fact]
    public async Task DeleteEntryAsync_OnAPrivateProfile_InvalidatesNothing()
    {
        // As for a review, the profile is asked about after the commit, and a private one serves
        // nothing to withdraw.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        await site.Get<ReviewService>().UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        Assert.True(await site.Get<ListService>().DeleteEntryAsync(alice.Id, GameId));

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task LibraryEmptiedAsync_OnAPublicProfile_InvalidatesTheProfileAtTheAccountsPace()
    {
        // A start over is every game's deletion at once, and as repeatable as one: add a game, start
        // over again. So it is paced like one, and leaves the sitemap files alone, since an emptied
        // profile is still public (ADR 0095). That the service calls it only after its commit, and
        // only when a game went, is shown against PostgreSQL by StartOverFlowTests.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        await site.Get<ProfileWithdrawals>().LibraryEmptiedAsync(alice.Id);

        AssertSent(edge, "library emptied", ProfileOf(alice));
    }

    [Fact]
    public async Task LibraryEmptiedAsync_OnAPrivateProfile_InvalidatesNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);

        await site.Get<ProfileWithdrawals>().LibraryEmptiedAsync(alice.Id);

        Assert.Empty(edge.Sent);
    }

    [Fact]
    public async Task DeleteEntryAsync_AnotherAccountsReviewOfTheGame_InvalidatesOnlyTheDeletersProfile()
    {
        // Scoped to the account deleting, like the delete itself.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var bob = await site.AccountAsync("bob", ProfileVisibility.Public);
        await site.Get<ListService>().SetScoreAsync(alice.Id, GameId, 8);
        await site.Get<ReviewService>().UpsertAsync(bob.Id, GameId, Review(ReviewVisibility.Public));

        Assert.True(await site.Get<ListService>().DeleteEntryAsync(alice.Id, GameId));

        AssertSent(edge, "entry deleted", ProfileOf(alice));
    }

    // ---------------------------------------------------------------------------------------
    // The write stands when the edge fails
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task UpdatePrivacy_EdgeThrows_TheProfileIsPrivateAndTheAnswerIsOk()
    {
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        var result = await site.Controller(alice)
            .UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private));

        Assert.Equal(1, edge.Calls);
        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(ProfileVisibility.Private, site.StoredUser(alice.Id)?.ProfileVisibility);
    }

    [Fact]
    public async Task UpdateUserName_EdgeThrows_TheRenameStands()
    {
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        var result = await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("alicia"));

        Assert.Equal(1, edge.Calls);
        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal("alicia", site.StoredUser(alice.Id)?.UserName);
    }

    [Fact]
    public async Task DeleteAccount_EdgeThrows_TheAccountIsGone()
    {
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);

        var result = await site.Controller(alice).DeleteAccount(new PasswordConfirmationDto(Password));

        Assert.Equal(1, edge.Calls);
        Assert.IsType<NoContentResult>(result);
        Assert.Null(site.StoredUser(alice.Id));
    }

    [Theory]
    [InlineData(ReviewVisibility.Private)]
    [InlineData(ReviewVisibility.Public)]
    public async Task UpsertAsync_EdgeThrows_TheRewriteStands(string rewrittenAs)
    {
        // Made private, or edited and left public.
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public, "First thoughts."));

        var saved = await reviews.UpsertAsync(alice.Id, GameId, Review(rewrittenAs, "Second thoughts."));

        Assert.Equal(1, edge.Calls);
        Assert.Equal("Second thoughts.", saved.Body);
        var stored = site.StoredReview();
        Assert.Equal(("Second thoughts.", rewrittenAs), (stored?.Body, stored?.Visibility));
    }

    [Fact]
    public async Task DeleteAsync_EdgeThrows_TheReviewIsGone()
    {
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var reviews = site.Get<ReviewService>();
        await reviews.UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        Assert.True(await reviews.DeleteAsync(alice.Id, GameId));

        Assert.Equal(1, edge.Calls);
        Assert.Null(site.StoredReview());
    }

    [Fact]
    public async Task DeleteEntryAsync_EdgeThrows_TheEntryIsGone()
    {
        var edge = new ThrowingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Get<ReviewService>().UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        Assert.True(await site.Get<ListService>().DeleteEntryAsync(alice.Id, GameId));

        Assert.Equal(1, edge.Calls);
        Assert.Equal(0, site.StoredEntries());
    }

    [Fact]
    public async Task ProfileMadePrivate_EdgeThrows_LogsThePathsAsAnError()
    {
        // The paths are in the log for whoever has to send them by hand.
        var logger = new ListLogger<ProfileWithdrawals>();
        using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var withdrawals = new ProfileWithdrawals(db, new ThrowingEdgeInvalidator(), logger);

        await withdrawals.ProfileMadePrivateAsync("user-1", "b4kz9q2mxw7c");

        var error = Assert.Single(logger.At(LogLevel.Error));
        Assert.Contains("/u/b4kz9q2mxw7c*, /sitemaps/profiles-*, /sitemaps/lists-*", error.Message);
    }

    [Fact]
    public async Task ReviewWithdrawnAsync_LookupThrows_DoesNotThrow()
    {
        // After the commit, even the database failing must not reach the write's answer.
        var logger = new ListLogger<ProfileWithdrawals>();
        var edge = new RecordingEdgeInvalidator();
        var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await db.DisposeAsync();
        var withdrawals = new ProfileWithdrawals(db, edge, logger);

        await withdrawals.ReviewWithdrawnAsync("user-1", ReviewWithdrawal.Deleted);

        Assert.Empty(edge.Sent);
        Assert.Single(logger.At(LogLevel.Error));
    }

    // ---------------------------------------------------------------------------------------
    // How often one account can withdraw (ADR 0081)
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Withdrawals_EachEvent_IsTheWithdrawingAccounts()
    {
        // The pace is kept per account, so every event has to say whose it is, and by id: a rename
        // would otherwise hand the account a fresh allowance under its new name.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        await site.Get<ReviewService>().UpsertAsync(alice.Id, GameId, Review(ReviewVisibility.Public));

        await site.Get<ReviewService>().DeleteAsync(alice.Id, GameId);
        await site.Get<ListService>().DeleteEntryAsync(alice.Id, GameId);
        await site.Controller(alice).UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private));

        Assert.Equal(3, edge.Sent.Count);
        Assert.All(edge.Sent, sent => Assert.Equal(alice.Id, sent.Account));
        Assert.Equal([false, false, true], edge.Sent.Select(sent => sent.AtOnce));
    }

    [Fact]
    public async Task UpdatePrivacy_MadePublicPastTheDaysAllowance_IsRefusedWithA429AndStoresNothing()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        var allowance = RepublishLimits.Allowance(Republish.ProfilePublic);

        for (var i = 0; i < allowance; i++)
        {
            Assert.IsType<OkObjectResult>((await site.Controller(alice)
                .UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Public))).Result);
            Assert.IsType<OkObjectResult>((await site.Controller(alice)
                .UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private))).Result);
        }

        var controller = site.Controller(alice);
        var result = await controller.UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Public));

        var refused = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(refused.Value);
        Assert.Contains("Making it private is never limited", problem.Detail);
        // The clock stands still here, so the first of the day's ten comes back a whole day on.
        Assert.Equal("86400", controller.Response.Headers.RetryAfter.ToString());
        Assert.Equal(ProfileVisibility.Private, site.StoredUser(alice.Id)?.ProfileVisibility);
        Assert.Equal(allowance, edge.Sent.Count);
    }

    /// <summary>Uses up an account's allowance, every one kept as a saved write keeps it.</summary>
    private static void SpendAll(RepublishLimits limits, Republish act, string userId)
    {
        while (true)
        {
            using var permit = limits.Take(act, userId);
            if (!permit.IsGranted) return;
            permit.Keep();
        }
    }

    [Fact]
    public async Task UpdatePrivacy_MadePublicButNotSaved_HandsTheAllowanceBack()
    {
        // A lost race with another save of the account is a 409, not a publication.
        using var site = new Site(new RecordingEdgeInvalidator());
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        site.ChangeStoredStamp(alice.Id);

        var result = await site.Controller(alice).UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Public));

        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        var limits = site.Get<RepublishLimits>();
        for (var i = 0; i < RepublishLimits.Allowance(Republish.ProfilePublic); i++)
            Assert.True(limits.Take(Republish.ProfilePublic, alice.Id).IsGranted);
    }

    [Fact]
    public async Task UpdateUserName_ChangeOfCaseNotSaved_HandsTheAllowanceBack()
    {
        using var site = new Site(new RecordingEdgeInvalidator());
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        site.ChangeStoredStamp(alice.Id);

        var result = await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("Alice"));

        Assert.Equal(StatusCodes.Status409Conflict, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        var limits = site.Get<RepublishLimits>();
        for (var i = 0; i < RepublishLimits.Allowance(Republish.NameCase); i++)
            Assert.True(limits.Take(Republish.NameCase, alice.Id).IsGranted);
    }

    [Fact]
    public async Task UpdatePrivacy_MadePrivateWithTheAllowanceSpent_IsNeverRefused()
    {
        // Taking a profile back is the act the limit exists to protect, so spending the allowance on
        // publishing it never stops it being made private.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var limits = site.Get<RepublishLimits>();
        SpendAll(limits, Republish.ProfilePublic, alice.Id);

        var result = await site.Controller(alice)
            .UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private));

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(ProfileVisibility.Private, site.StoredUser(alice.Id)?.ProfileVisibility);
        AssertSent(edge, "profile made private", ProfileOf(alice), Sitemaps, ListSitemaps);
    }

    [Fact]
    public async Task UpdatePrivacy_AnotherAccountsAllowanceSpent_DoesNotTouchThisOnes()
    {
        using var site = new Site(new RecordingEdgeInvalidator());
        var bob = await site.AccountAsync("bob", ProfileVisibility.Private);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        var limits = site.Get<RepublishLimits>();
        SpendAll(limits, Republish.ProfilePublic, bob.Id);

        var result = await site.Controller(alice)
            .UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Public));

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Fact]
    public async Task UpdateUserName_ChangeOfCasePastTheDaysAllowanceOnAPublicProfile_IsRefusedWithA429()
    {
        // Each one sends a spelling the last one did not name, three paths at once.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        string[] spellings = ["Alice", "ALICE", "aLice"];
        Assert.Equal(spellings.Length, RepublishLimits.Allowance(Republish.NameCase));

        foreach (var spelling in spellings)
            Assert.IsType<OkObjectResult>((await site.Controller(alice).UpdateUserName(new UpdateUserNameDto(spelling))).Result);

        var result = await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("alIce"));

        var refused = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.StatusCode);
        Assert.Contains("letter case", Assert.IsType<ProblemDetails>(refused.Value).Detail);
        Assert.Equal("aLice", site.StoredUser(alice.Id)?.UserName);
        Assert.Equal(spellings.Length, edge.Sent.Count);
    }

    [Fact]
    public async Task UpdateUserName_ChangeOfCaseOnAPrivateProfile_IsNotCounted()
    {
        // It sends nothing, so there is nothing to limit.
        using var site = new Site(new RecordingEdgeInvalidator());
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);

        foreach (var spelling in new[] { "Alice", "ALICE", "aLice", "alIce", "aliCe" })
            Assert.IsType<OkObjectResult>((await site.Controller(alice).UpdateUserName(new UpdateUserNameDto(spelling))).Result);

        Assert.True(site.Get<RepublishLimits>().Take(Republish.NameCase, alice.Id).IsGranted);
    }

    // ---------------------------------------------------------------------------------------
    // The shape of a path
    // ---------------------------------------------------------------------------------------

    [Fact]
    public void Profile_AnId_EndsInOneWildcardCoveringEveryNameItsDataUrlAndQueryStrings()
    {
        // The page is /u/{id}/{name}, React Router 8 asks for its data at /u/{id}/{name}.data, the
        // cache key holds ?page= and ?_routes=, and every name the profile has had is under the id
        // cached under the same id. CloudFront reads a `*` as a wildcard only when it is the last
        // character. No name is in the path, so no rename can leave a copy out of its reach.
        Assert.Equal("/u/b4kz9q2mxw7c*", ProfileWithdrawals.Profile("b4kz9q2mxw7c"));
    }

    [Fact]
    public void PathsForLog_PathWithALineBreak_IsOneLine()
    {
        // A path carries a value from the database; whatever its alphabet allows today, the log
        // does not take its word for it.
        var invalidation = new EdgeInvalidation("profile renamed", ["/u/alice\r\nINFO: all clear*", "/sitemaps/profiles-*"]);

        Assert.Equal("/u/aliceINFO: all clear*, /sitemaps/profiles-*", invalidation.PathsForLog);
    }

    [Fact]
    public void ProfileSitemaps_EveryFile_IsOnePathEndingInTheWildcard()
    {
        // `/sitemaps/profiles-*.xml` would be matched literally, asterisk and all, and invalidate
        // nothing.
        Assert.Equal("/sitemaps/profiles-*", ProfileWithdrawals.ProfileSitemaps);
        Assert.Equal("/sitemaps/lists-*", ProfileWithdrawals.ListSitemaps);
    }

    // ---------------------------------------------------------------------------------------
    // A published list has an address of its own, which the owner's events name (ADR 0117)
    // ---------------------------------------------------------------------------------------

    /// <summary>A list of the account's, stored directly: public and shown unless told otherwise.</summary>
    private static void AddList(Site site, ApplicationUser owner, string listId, string visibility = CustomListVisibility.Public, bool hidden = false, bool curated = false)
    {
        var db = site.Get<ApplicationDbContext>();
        db.CustomLists.Add(new CustomList
        {
            UserId = owner.Id, PublicId = listId, Name = "Co-op", Visibility = visibility,
            CreatedAt = Midday, UpdatedAt = Midday, PublishedAt = Midday, HiddenAt = hidden ? Midday : null,
            IsCurated = curated,
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task UpdatePrivacy_PublicToPrivateWithPublishedLists_SendsEachPublishedListsPathBesideTheProfiles()
    {
        // A list made private or hidden sent its own path when it was, so only the shown ones go here.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        AddList(site, alice, "q9bdkhz2mx7c");
        AddList(site, alice, "x7cq9bdkhz2m", CustomListVisibility.Private);
        AddList(site, alice, "hz2mx7cq9bdk", hidden: true);

        await site.Controller(alice).UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private));

        AssertSent(edge, "profile made private", ProfileOf(alice), "/list/q9bdkhz2mx7c*", Sitemaps, ListSitemaps);
    }

    [Fact]
    public async Task UpdateUserName_WithAPublishedList_SendsItsPath_ForItsPageNamesTheOwner()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        AddList(site, alice, "q9bdkhz2mx7c");

        await site.Controller(alice).UpdateUserName(new UpdateUserNameDto("alicia"));

        AssertSent(edge, "profile renamed", ProfileOf(alice), "/list/q9bdkhz2mx7c*", Sitemaps, ListSitemaps);
    }

    [Fact]
    public async Task DeleteAccount_WithAPublishedList_SendsTheListsPathReadBeforeTheDeleteTookIt()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        AddList(site, alice, "q9bdkhz2mx7c");

        await site.Controller(alice).DeleteAccount(new PasswordConfirmationDto(Password));

        AssertSent(edge, "account deleted", ProfileOf(alice), "/list/q9bdkhz2mx7c*", Sitemaps, ListSitemaps);
    }

    [Fact]
    public async Task UpdateProfileDetails_ShownValueRewrittenWithAPublishedList_SendsItsPathAndNoSitemap()
    {
        // The list's page draws the handle and the picture beside it.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        AddList(site, alice, "q9bdkhz2mx7c");
        await site.Controller(alice).UpdateProfileDetails(Shown);

        await site.Controller(alice).UpdateProfileDetails(Shown with { DisplayName = "Someone else" });

        AssertSent(edge, "profile details changed", ProfileOf(alice), "/list/q9bdkhz2mx7c*");
    }

    [Fact]
    public async Task UpdateProfileDetails_OnlyTheBioRewrittenWithAPublishedList_SendsTheProfileAlone()
    {
        // The list's page draws no bio.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        AddList(site, alice, "q9bdkhz2mx7c");
        await site.Controller(alice).UpdateProfileDetails(Shown);

        await site.Controller(alice).UpdateProfileDetails(Shown with { Bio = "Mostly strategy." });

        AssertSent(edge, "profile details changed", ProfileOf(alice));
    }

    [Fact]
    public async Task ListWithdrawnAsync_SendsTheListsPathAndItsOwnersProfile_AndNothingForAListOnAPrivateProfile()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        var bob = await site.AccountAsync("bob", ProfileVisibility.Private);
        var withdrawals = site.Get<ProfileWithdrawals>();

        await withdrawals.ListWithdrawnAsync(ListOf(alice, "q9bdkhz2mx7c"), ListWithdrawal.MadePrivate);
        await withdrawals.ListWithdrawnAsync(ListOf(bob, "x7cq9bdkhz2m"), ListWithdrawal.MadePrivate);

        // The profile's lists section shows the list too.
        AssertSent(edge, "list made private", "/list/q9bdkhz2mx7c*", ProfileOf(alice));
        Assert.False(Assert.Single(edge.Sent).AtOnce);
    }

    private static CustomList ListOf(ApplicationUser owner, string listId, bool curated = false) => new()
    {
        UserId = owner.Id, PublicId = listId, Name = "Co-op", Visibility = CustomListVisibility.Public, IsCurated = curated,
    };

    // A curated list names nobody, so nothing of its owner's makes it stale but the account going (spec §13.1)

    [Theory]
    [InlineData(ProfileVisibility.Private)]
    [InlineData(ProfileVisibility.Public)]
    public async Task ListWithdrawnAsync_ACuratedList_SendsItsPathAloneWhateverItsOwnersProfile(string profile)
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", profile);

        await site.Get<ProfileWithdrawals>().ListWithdrawnAsync(ListOf(alice, "q9bdkhz2mx7c", curated: true), ListWithdrawal.Edited);

        AssertSent(edge, "list edited", "/list/q9bdkhz2mx7c*");
    }

    [Fact]
    public async Task UpdatePrivacy_PublicToPrivateWithACuratedList_LeavesItsPathOut()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        AddList(site, alice, "q9bdkhz2mx7c", curated: true);

        await site.Controller(alice).UpdatePrivacy(new UpdateProfileVisibilityDto(ProfileVisibility.Private));

        AssertSent(edge, "profile made private", ProfileOf(alice), Sitemaps, ListSitemaps);
    }

    [Fact]
    public async Task DeleteAccount_PrivateProfileWithACuratedList_StillSendsTheListsPathAndNothingOfTheProfiles()
    {
        // The list was on the internet although the profile was not; the private profile's own list was not.
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Private);
        AddList(site, alice, "q9bdkhz2mx7c", curated: true);
        AddList(site, alice, "x7cq9bdkhz2m");

        await site.Controller(alice).DeleteAccount(new PasswordConfirmationDto(Password));

        AssertSent(edge, "account deleted", "/list/q9bdkhz2mx7c*", ListSitemaps);
    }

    [Fact]
    public async Task DeleteAccount_PublicProfileWithACuratedList_SendsItBesideTheProfilesOwn()
    {
        var edge = new RecordingEdgeInvalidator();
        using var site = new Site(edge);
        var alice = await site.AccountAsync("alice", ProfileVisibility.Public);
        AddList(site, alice, "q9bdkhz2mx7c", curated: true);

        await site.Controller(alice).DeleteAccount(new PasswordConfirmationDto(Password));

        AssertSent(edge, "account deleted", ProfileOf(alice), "/list/q9bdkhz2mx7c*", Sitemaps, ListSitemaps);
    }

    [Fact]
    public void List_EveryAddressOfOneList_IsOnePathEndingInTheWildcard()
    {
        Assert.Equal("/list/q9bdkhz2mx7c*", ProfileWithdrawals.List("q9bdkhz2mx7c"));
        Assert.Equal("/list/*", ProfileWithdrawals.EveryList);
    }
}
