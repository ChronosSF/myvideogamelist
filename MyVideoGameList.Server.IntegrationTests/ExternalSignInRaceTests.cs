using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// The two writes of a sign-in through a provider that another tab can overtake between the read that decided and
/// the write (ADR 0113 §3): a new account, and a link on a password. Each runs on a variant of the host whose seam
/// lets "the other tab" write at exactly that moment, through a scope of its own, so the race is the same every run.
/// </summary>
public class ExternalSignInRaceTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    /// <summary>What "the other tab" does, once, just before the request under test writes.</summary>
    private sealed class OtherTab
    {
        private Func<IServiceProvider, Task>? pending;

        public void Arm(Func<IServiceProvider, Task> write) => pending = write;

        public async Task RunAsync(IServiceProvider services)
        {
            if (Interlocked.Exchange(ref pending, null) is not { } write) return;
            await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            await write(scope.ServiceProvider);
        }
    }

    /// <summary>The application's claim service, with the other tab let in just before an account is made.</summary>
    private sealed class RacingClaims(UserNameClaimService inner, OtherTab tab, IServiceProvider services) : IUserNameClaimService
    {
        public Task<IdentityResult> RegisterAsync(ApplicationUser user, string password) => inner.RegisterAsync(user, password);

        public async Task<IdentityResult> RegisterWithLoginAsync(ApplicationUser user, UserLoginInfo login)
        {
            await tab.RunAsync(services);
            return await inner.RegisterWithLoginAsync(user, login);
        }

        public Task<IdentityResult> RenameAsync(ApplicationUser user, string userName) => inner.RenameAsync(user, userName);
    }

    /// <summary>The application's user manager, with the other tab let in just before a provider is linked.</summary>
    private sealed class RacingUsers(
        IUserStore<ApplicationUser> store,
        IOptions<IdentityOptions> options,
        IPasswordHasher<ApplicationUser> hasher,
        IEnumerable<IUserValidator<ApplicationUser>> userValidators,
        IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
        ILookupNormalizer normalizer,
        IdentityErrorDescriber errors,
        IServiceProvider services,
        ILogger<UserManager<ApplicationUser>> logger,
        OtherTab tab)
        : UserManager<ApplicationUser>(store, options, hasher, userValidators, passwordValidators, normalizer, errors, services, logger)
    {
        private readonly IServiceProvider services = services;

        public override async Task<IdentityResult> AddLoginAsync(ApplicationUser user, UserLoginInfo login)
        {
            await tab.RunAsync(services);
            return await base.AddLoginAsync(user, login);
        }
    }

    private (WebApplicationFactory<Program> Host, OtherTab Tab) Racing()
    {
        var tab = new OtherTab();
        var host = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(tab);
            services.AddScoped<UserNameClaimService>();
            services.RemoveAll<IUserNameClaimService>();
            services.AddScoped<IUserNameClaimService>(provider => new RacingClaims(
                provider.GetRequiredService<UserNameClaimService>(), tab, provider));
            services.RemoveAll<UserManager<ApplicationUser>>();
            services.AddScoped<UserManager<ApplicationUser>, RacingUsers>();
        }));
        return (host, tab);
    }

    /// <summary>A sign-in with Google on <paramref name="browser"/>, followed to where the API sends the reader.</summary>
    private static async Task<string> GoogleAsync(HttpClient browser, string code)
    {
        var start = await browser.GetAsync("/api/auth/external/google?returnUrl=%2Flists");
        var state = QueryHelpers.ParseQuery(start.Headers.Location!.Query)["state"].ToString();
        var callback = await browser.GetAsync($"/api/auth/signin-google?code={code}&state={Uri.EscapeDataString(state)}");
        var done = await browser.GetAsync(callback.Headers.Location!.OriginalString);
        return done.Headers.Location!.OriginalString;
    }

    /// <summary>An account made with a password and confirmed, nobody signed in. Its id.</summary>
    private async Task<string> ConfirmedAccountAsync(string email, string userName)
    {
        using var owner = api.CreateBrowser();
        await (await owner.SignUpAsync(email, userName)).ExpectAsync(HttpStatusCode.OK);
        var link = api.Mail.LatestConfirmationTo(email);
        await (await owner.SendAsync(HttpMethod.Post, "/api/auth/confirm-email", new ConfirmEmailDto(link.UserId, link.Token)))
            .ExpectAsync(HttpStatusCode.NoContent);
        return link.UserId;
    }

    [Fact]
    public async Task ANewAccount_OvertakenByAnotherTabMakingIt_SignsIntoThatAccountRatherThanFailing()
    {
        var (host, tab) = Racing();
        await using var _ = host;
        using var browser = api.CreateBrowser(host);

        var mine = Browsers.NewUserName("race_mine");
        var (person, code) = api.Google.Register($"{mine}@example.com");
        await GoogleAsync(browser, code);

        // The other tab makes the account first, under a name of its own, linked to the same Google account.
        var theirs = Browsers.NewUserName("race_theirs");
        tab.Arm(async services =>
        {
            var claims = services.GetRequiredService<UserNameClaimService>();
            var made = await claims.RegisterWithLoginAsync(
                new ApplicationUser { UserName = theirs, Email = person.Email, EmailConfirmed = true },
                new UserLoginInfo("Google", person.Sub, "Google"));
            Assert.True(made.Succeeded);
        });

        var answered = await (await browser.SendAsync(HttpMethod.Post, "/api/auth/external/account", new ExternalAccountDto(mine)))
            .ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);
        Assert.Equal(theirs, answered.Profile.UserName);

        await using var db = api.Database();
        Assert.False(await db.Users.AnyAsync(u => u.UserName == mine));
        Assert.Equal(1, await db.UserLogins.CountAsync(login => login.ProviderKey == person.Sub));
    }

    [Fact]
    public async Task ALinkOnAPassword_OvertakenByALinkToAnotherAccount_SignsIntoNeither()
    {
        var (host, tab) = Racing();
        await using var _ = host;

        var userName = Browsers.NewUserName("race_pw");
        var email = $"{userName}@example.org";
        var userId = await ConfirmedAccountAsync(email, userName);
        var elsewhere = await ConfirmedAccountAsync($"{Browsers.NewUserName("race_else")}@example.org", Browsers.NewUserName("race_else"));

        using var browser = api.CreateBrowser(host);
        var (person, code) = api.Google.Register(email);
        await GoogleAsync(browser, code);

        // The same Google account is linked to another account between this request's read and its write.
        tab.Arm(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var other = await users.FindByIdAsync(elsewhere) ?? throw new InvalidOperationException("No account.");
            Assert.True((await users.AddLoginAsync(other, new UserLoginInfo("Google", person.Sub, "Google"))).Succeeded);
        });

        var refused = await browser.SendAsync(HttpMethod.Post, "/api/auth/external/link", new ExternalLinkDto(Browsers.Password));
        Assert.Equal("linked-elsewhere", (await refused.ReadAsync<ExternalRefusedDto>(HttpStatusCode.Conflict)).Step);

        var me = await browser.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.NoContent, me.StatusCode);
        await using var db = api.Database();
        Assert.False(await db.UserLogins.AnyAsync(login => login.UserId == userId));
    }

    [Fact]
    public async Task ALinkOnAPassword_OvertakenByTheSameLink_SignsIntoThatAccount()
    {
        var (host, tab) = Racing();
        await using var _ = host;

        var userName = Browsers.NewUserName("race_same");
        var email = $"{userName}@example.org";
        var userId = await ConfirmedAccountAsync(email, userName);

        using var browser = api.CreateBrowser(host);
        var (person, code) = api.Google.Register(email);
        await GoogleAsync(browser, code);

        // Another tab linked the same account, with the same password, a moment earlier.
        tab.Arm(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var same = await users.FindByIdAsync(userId) ?? throw new InvalidOperationException("No account.");
            Assert.True((await users.AddLoginAsync(same, new UserLoginInfo("Google", person.Sub, "Google"))).Succeeded);
        });

        var linked = await (await browser.SendAsync(HttpMethod.Post, "/api/auth/external/link", new ExternalLinkDto(Browsers.Password)))
            .ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);
        Assert.Equal(userId, linked.Profile.Id);
    }

    [Fact]
    public async Task ALinkByItsAddress_OvertakenByTheSameLink_SignsIntoThatAccount()
    {
        var (host, tab) = Racing();
        await using var _ = host;

        var userName = Browsers.NewUserName("race_gmail");
        var email = $"{userName}@gmail.com";
        var userId = await ConfirmedAccountAsync(email, userName);

        using var browser = api.CreateBrowser(host);
        var (person, code) = api.Google.Register(email);

        // Another tab's callback linked the same Google account to the same account a moment earlier.
        tab.Arm(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var same = await users.FindByIdAsync(userId) ?? throw new InvalidOperationException("No account.");
            Assert.True((await users.AddLoginAsync(same, new UserLoginInfo("Google", person.Sub, "Google"))).Succeeded);
        });

        Assert.Equal("/lists", await GoogleAsync(browser, code));
        Assert.Equal(userId, (await browser.GetJsonAsync<UserProfileDto>("/api/auth/me")).Id);
    }

    [Fact]
    public async Task TheChallenge_IsNeverStored()
    {
        using var browser = api.CreateBrowser();
        var start = await browser.GetAsync("/api/auth/external/google");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.True(start.Headers.CacheControl?.NoStore);
    }
}
