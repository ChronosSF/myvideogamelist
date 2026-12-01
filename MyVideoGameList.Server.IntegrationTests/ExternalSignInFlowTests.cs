using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MyVideoGameList.Server.Controllers;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// Signing in with Google (ADR 0113), end to end through the framework's own Google handler, against
/// <see cref="StandInGoogle"/>: every decision about an address, the steps that need the reader, the failures,
/// the return address, and what an account with no password can and cannot do.
/// </summary>
public class ExternalSignInFlowTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    /// <summary>The redirect address registered at Google: the configured origin's, never the request's.</summary>
    private const string RedirectAddress = "https://localhost:58546/api/auth/signin-google";

    private const string Lists = "/lists";

    /// <summary>
    /// Begins a sign-in with Google on <paramref name="browser"/>, comes back from Google with
    /// <paramref name="code"/> as Google sends a browser back, and follows the API to where it sends the reader.
    /// </summary>
    /// <returns>The address the reader ends on: the return address, or the page that finishes the sign-in.</returns>
    private static async Task<string> GoogleAsync(HttpClient browser, string code, string returnUrl = Lists, bool remember = false)
    {
        var state = await StartAsync(browser, returnUrl, remember);
        return await FollowAsync(browser, await browser.GetAsync(
            $"/api/auth/signin-google?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}"));
    }

    /// <summary>The challenge: the browser sent to Google, with the configured redirect address and a state.</summary>
    private static async Task<string> StartAsync(HttpClient browser, string returnUrl = Lists, bool remember = false)
    {
        var start = await browser.GetAsync(
            $"/api/auth/external/google?returnUrl={Uri.EscapeDataString(returnUrl)}&remember={remember}");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);

        var challenge = start.Headers.Location!;
        Assert.Equal("accounts.google.com", challenge.Host);
        var query = QueryHelpers.ParseQuery(challenge.Query);
        Assert.Equal(RedirectAddress, query["redirect_uri"]);
        Assert.Equal("openid email", query["scope"]);
        Assert.Equal(StandInGoogle.ClientId, query["client_id"]);
        return query["state"]!;
    }

    /// <summary>The callback's answer, and the completion it sends the browser to when there is one.</summary>
    private static async Task<string> FollowAsync(HttpClient browser, HttpResponseMessage callback)
    {
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var next = callback.Headers.Location!.OriginalString;
        if (next != ExternalSignIn.DonePath) return next;

        var done = await browser.GetAsync(next);
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        return done.Headers.Location!.OriginalString;
    }

    private static async Task<ExternalPendingDto> PendingAsync(HttpClient browser) =>
        await browser.GetJsonAsync<ExternalPendingDto>("/api/auth/external/pending");

    private static async Task<UserProfileDto?> SignedInAsAsync(HttpClient browser)
    {
        var me = await browser.GetAsync("/api/auth/me");
        return me.StatusCode == HttpStatusCode.NoContent ? null : await me.ReadAsync<UserProfileDto>(HttpStatusCode.OK);
    }

    private static Task<HttpResponseMessage> ChooseNameAsync(HttpClient browser, string userName) =>
        browser.SendAsync(HttpMethod.Post, "/api/auth/external/account", new ExternalAccountDto(userName));

    private static Task<HttpResponseMessage> LinkAsync(HttpClient browser, string password) =>
        browser.SendAsync(HttpMethod.Post, "/api/auth/external/link", new ExternalLinkDto(password));

    /// <summary>An account made with a password and confirmed by its link, at <paramref name="email"/>, nobody signed in.</summary>
    private async Task<string> ConfirmedAccountAsync(string email, string userName)
    {
        using var browser = api.CreateBrowser();
        await (await browser.SignUpAsync(email, userName)).ExpectAsync(HttpStatusCode.OK);
        var link = api.Mail.LatestConfirmationTo(email);
        await (await browser.SendAsync(HttpMethod.Post, "/api/auth/confirm-email", new ConfirmEmailDto(link.UserId, link.Token)))
            .ExpectAsync(HttpStatusCode.NoContent);
        return link.UserId;
    }

    /// <summary>A new account made through Google, at a new address, signed in on <paramref name="browser"/>.</summary>
    private async Task<(StandInGoogle.Person Person, ExternalSignedInDto Account)> GoogleAccountAsync(HttpClient browser, string prefix)
    {
        var userName = Browsers.NewUserName(prefix);
        var (person, code) = api.Google.Register($"{userName}@gmail.com");
        Assert.Equal(ExternalSignInPage.Path, await GoogleAsync(browser, code));
        var made = await (await ChooseNameAsync(browser, userName)).ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);
        return (person, made);
    }

    /// <summary>Whether the account is confirmed and has a password, and Google's ids linked to it, comma separated.</summary>
    private async Task<(bool Confirmed, bool HasPassword, string Linked)> AccountAsync(string userId)
    {
        await using var db = api.Database();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        var linked = await db.UserLogins.Where(login => login.UserId == userId).Select(login => login.ProviderKey).ToArrayAsync();
        return (user.EmailConfirmed, user.PasswordHash is not null, string.Join(",", linked));
    }

    /// <summary>Sets a password through the reset link, as an account made through Google has to.</summary>
    private async Task SetPasswordAsync(string email)
    {
        using var browser = api.CreateBrowser();
        await (await browser.SendAsync(HttpMethod.Post, "/api/auth/forgot-password", new ForgotPasswordDto(email)))
            .ExpectAsync(HttpStatusCode.Accepted);
        var link = api.Mail.LatestResetTo(email);
        await (await browser.SendAsync(HttpMethod.Post, "/api/auth/reset-password", new ResetPasswordDto(link.UserId, link.Token, Browsers.Password)))
            .ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Providers_ListEachWhoseKeysAreSet()
    {
        using var browser = api.CreateBrowser();
        var providers = await browser.GetJsonAsync<List<SignInProviderDto>>("/api/auth/providers");
        Assert.Equal([new SignInProviderDto("google", "Google"), new SignInProviderDto("facebook", "Facebook")], providers);
    }

    [Fact]
    public async Task ANewAddress_ChoosesAName_AndTheAccountIsConfirmedLinkedAndSignedIn_WithNoTurnstile()
    {
        using var browser = api.CreateBrowser();
        var asked = api.Turnstile.Asked.Count;
        var userName = Browsers.NewUserName("g_new");
        var (person, code) = api.Google.Register($"{userName}@example.com");

        Assert.Equal(ExternalSignInPage.Path, await GoogleAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal(("google", "Google", person.Email, "choose-name"), (pending.Provider, pending.ProviderName, pending.Email, pending.Step));
        Assert.Empty(pending.OtherProviders);
        Assert.Null(await SignedInAsAsync(browser));

        var made = await (await ChooseNameAsync(browser, userName)).ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);
        Assert.Equal(Lists, made.ReturnUrl);
        Assert.Equal(userName, made.Profile.UserName);
        Assert.Equal(person.Email, made.Profile.Email);
        Assert.False(made.Profile.HasPassword);
        Assert.Equal(made.Profile.Id, (await SignedInAsAsync(browser))?.Id);

        Assert.Equal((true, false, person.Sub), await AccountAsync(made.Profile.Id));
        // Nothing was mailed, so nothing asked Cloudflare (ADR 0092 §1).
        Assert.Equal(asked, api.Turnstile.Asked.Count);
        Assert.Empty(api.Mail.SentTo(person.Email));
        // The answer has done its work, and is forgotten.
        await (await browser.GetAsync("/api/auth/external/pending")).ExpectAsync(HttpStatusCode.NoContent);

        // The next sign-in goes straight in, on any browser.
        using var another = api.CreateBrowser();
        Assert.Equal(Lists, await GoogleAsync(another, api.Google.CodeFor(person)));
        Assert.Equal(made.Profile.Id, (await SignedInAsAsync(another))?.Id);
    }

    [Fact]
    public async Task ANameAlreadyTaken_IsRefusedAsRegistrationRefusesIt_AndTheAnswerWaitsForAnother()
    {
        var taken = Browsers.NewUserName("g_taken");
        await ConfirmedAccountAsync($"{taken}@test.local", taken);

        using var browser = api.CreateBrowser();
        var (_, code) = api.Google.Register($"{Browsers.NewUserName("g_wants")}@example.com");
        await GoogleAsync(browser, code);

        var refused = await ChooseNameAsync(browser, taken.ToUpperInvariant());
        await refused.ExpectAsync(HttpStatusCode.BadRequest);
        Assert.Contains("taken", await refused.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("choose-name", (await PendingAsync(browser)).Step);

        await (await ChooseNameAsync(browser, Browsers.NewUserName("g_other"))).ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AGmailAddress_OfAConfirmedAccount_IsLinkedAndSignedIn_AndItsPasswordStillWorks()
    {
        var userName = Browsers.NewUserName("g_gmail");
        var email = $"{userName}@gmail.com";
        var userId = await ConfirmedAccountAsync(email, userName);

        using var browser = api.CreateBrowser();
        // Google's address in another case is the same address (Identity normalises it).
        var (person, code) = api.Google.Register(email.ToUpperInvariant());
        Assert.Equal(Lists, await GoogleAsync(browser, code));

        Assert.Equal(userId, (await SignedInAsAsync(browser))?.Id);
        Assert.Equal((true, true, person.Sub), await AccountAsync(userId));

        using var other = api.CreateBrowser();
        await (await other.LoginAsync(email, Browsers.Password)).ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AWorkspaceAddress_IsLinkedAndSignedIn()
    {
        var userName = Browsers.NewUserName("g_work");
        var email = $"{userName}@company.example";
        var userId = await ConfirmedAccountAsync(email, userName);

        using var browser = api.CreateBrowser();
        var (_, code) = api.Google.Register(email, hd: "company.example");
        Assert.Equal(Lists, await GoogleAsync(browser, code));
        Assert.Equal(userId, (await SignedInAsAsync(browser))?.Id);
    }

    [Fact]
    public async Task AnyOtherVerifiedAddress_AsksForTheAccountsPassword_AndAWrongOneCountsTowardsTheLockout()
    {
        var userName = Browsers.NewUserName("g_other");
        var email = $"{userName}@example.org";
        var userId = await ConfirmedAccountAsync(email, userName);

        using var browser = api.CreateBrowser();
        var (person, code) = api.Google.Register(email);
        Assert.Equal(ExternalSignInPage.Path, await GoogleAsync(browser, code));
        Assert.Equal("password", (await PendingAsync(browser)).Step);
        Assert.Equal((true, true, ""), await AccountAsync(userId));

        // Not by making an account of its own: the address is taken.
        var named = await ChooseNameAsync(browser, Browsers.NewUserName("g_sneak"));
        Assert.Equal("password", (await named.ReadAsync<ExternalRefusedDto>(HttpStatusCode.Conflict)).Step);

        await (await LinkAsync(browser, "not-the-password-1")).ExpectAsync(HttpStatusCode.Unauthorized);
        await using (var db = api.Database())
            Assert.Equal(1, (await db.Users.SingleAsync(u => u.Id == userId)).AccessFailedCount);
        Assert.Null(await SignedInAsAsync(browser));

        var linked = await (await LinkAsync(browser, Browsers.Password)).ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);
        Assert.Equal(userId, linked.Profile.Id);
        Assert.Equal(userId, (await SignedInAsAsync(browser))?.Id);
        Assert.Equal((true, true, person.Sub), await AccountAsync(userId));
        await using (var db = api.Database())
            Assert.Equal(0, (await db.Users.SingleAsync(u => u.Id == userId)).AccessFailedCount);

        using var later = api.CreateBrowser();
        Assert.Equal(Lists, await GoogleAsync(later, api.Google.CodeFor(person)));
    }

    [Fact]
    public async Task AnUnconfirmedAccountAtTheAddress_IsNeitherLinkedNorConfirmed_UntilItsInboxResetsIt()
    {
        // Somebody signed up with an address that is not theirs, and chose its password.
        var userName = Browsers.NewUserName("g_squat");
        var email = $"{userName}@gmail.com";
        using (var squatter = api.CreateBrowser())
            await (await squatter.SignUpAsync(email, userName)).ExpectAsync(HttpStatusCode.OK);
        string userId;
        await using (var db = api.Database())
            userId = (await db.Users.SingleAsync(u => u.UserName == userName)).Id;

        using var browser = api.CreateBrowser();
        var (person, code) = api.Google.Register(email);
        Assert.Equal(ExternalSignInPage.Path, await GoogleAsync(browser, code));
        Assert.Equal("unconfirmed", (await PendingAsync(browser)).Step);

        Assert.Equal("unconfirmed",
            (await (await ChooseNameAsync(browser, Browsers.NewUserName("g_owner"))).ReadAsync<ExternalRefusedDto>(HttpStatusCode.Conflict)).Step);
        Assert.Equal("unconfirmed",
            (await (await LinkAsync(browser, Browsers.Password)).ReadAsync<ExternalRefusedDto>(HttpStatusCode.Conflict)).Step);
        Assert.Null(await SignedInAsAsync(browser));
        Assert.Equal((false, true, ""), await AccountAsync(userId));

        // The owner of the inbox resets it, which confirms it and replaces the squatter's password; Google, the
        // address's own provider, then links it.
        await SetPasswordAsync(email);
        using var after = api.CreateBrowser();
        Assert.Equal(Lists, await GoogleAsync(after, api.Google.CodeFor(person)));
        Assert.Equal(userId, (await SignedInAsAsync(after))?.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData("false")]
    public async Task AnAddressGoogleDoesNotVouchFor_LeadsNowhere(object verified)
    {
        using var browser = api.CreateBrowser();
        var (_, code) = api.Google.Register($"{Browsers.NewUserName("g_unver")}@example.com", emailVerified: verified);

        Assert.Equal(ExternalSignInPage.Path, await GoogleAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal("no-address", pending.Step);
        Assert.Null(pending.Email);

        var refused = await ChooseNameAsync(browser, Browsers.NewUserName("g_unver"));
        Assert.Equal("no-address", (await refused.ReadAsync<ExternalRefusedDto>(HttpStatusCode.Conflict)).Step);
    }

    [Fact]
    public async Task VerifiedWrittenAsAString_IsVerified()
    {
        using var browser = api.CreateBrowser();
        var (_, code) = api.Google.Register($"{Browsers.NewUserName("g_str")}@example.com", emailVerified: "true");
        await GoogleAsync(browser, code);
        Assert.Equal("choose-name", (await PendingAsync(browser)).Step);
    }

    [Fact]
    public async Task AnAccountLinkedToAnotherGoogleAccount_IsNotLinkedAgain()
    {
        using var first = api.CreateBrowser();
        var (person, made) = await GoogleAccountAsync(first, "g_one");

        // A second Google account claiming the same address: Google's ids differ.
        using var browser = api.CreateBrowser();
        var (_, code) = api.Google.Register(person.Email);
        Assert.Equal(ExternalSignInPage.Path, await GoogleAsync(browser, code));
        Assert.Equal("linked-elsewhere", (await PendingAsync(browser)).Step);
        Assert.Equal((true, false, person.Sub), await AccountAsync(made.Profile.Id));
    }

    [Fact]
    public async Task ALockedOutAccount_StillSignsInWithGoogle_AndItsPasswordStaysLocked()
    {
        var userName = Browsers.NewUserName("g_locked");
        var email = $"{userName}@gmail.com";
        var userId = await ConfirmedAccountAsync(email, userName);
        var (person, code) = api.Google.Register(email);
        using (var linking = api.CreateBrowser())
            Assert.Equal(Lists, await GoogleAsync(linking, code));

        using var guesser = api.CreateBrowser();
        for (var attempt = 0; attempt < 5; attempt++)
            await (await guesser.LoginAsync(email, "a-wrong-guess-1")).ExpectAsync(HttpStatusCode.Unauthorized);
        await (await guesser.LoginAsync(email, Browsers.Password)).ExpectAsync(HttpStatusCode.Unauthorized);

        using var browser = api.CreateBrowser();
        Assert.Equal(Lists, await GoogleAsync(browser, api.Google.CodeFor(person)));
        Assert.Equal(userId, (await SignedInAsAsync(browser))?.Id);
        await (await guesser.LoginAsync(email, Browsers.Password)).ExpectAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CancelledAtGoogle_EndsOnThePageThatSaysSo()
    {
        using var browser = api.CreateBrowser();
        var state = await StartAsync(browser);
        var callback = await browser.GetAsync($"/api/auth/signin-google?error=access_denied&state={Uri.EscapeDataString(state)}");
        Assert.Equal("/continue-sign-in#error=cancelled", await FollowAsync(browser, callback));
    }

    [Fact]
    public async Task ACallbackThisBrowserDidNotBegin_Fails()
    {
        using var victim = api.CreateBrowser();
        var (_, code) = api.Google.Register($"{Browsers.NewUserName("g_forged")}@gmail.com");

        // Somebody else's state, with their code, brought to this browser: it holds no correlation cookie for it.
        using var attacker = api.CreateBrowser();
        var state = await StartAsync(attacker);
        var callback = await victim.GetAsync($"/api/auth/signin-google?code={code}&state={Uri.EscapeDataString(state)}");
        Assert.Equal("/continue-sign-in#error=failed", await FollowAsync(victim, callback));

        var garbled = await victim.GetAsync($"/api/auth/signin-google?code={code}&state=not-a-state");
        Assert.Equal("/continue-sign-in#error=failed", await FollowAsync(victim, garbled));
        Assert.Null(await SignedInAsAsync(victim));
    }

    [Theory]
    [InlineData(StandInGoogle.UnreachableCode, "unavailable")]
    [InlineData(StandInGoogle.RefusedCode, "failed")]
    public async Task GoogleUnreachableOrRefusingTheExchange_EndsOnThePageThatSaysWhich(string code, string error)
    {
        using var browser = api.CreateBrowser();
        Assert.Equal($"/continue-sign-in#error={error}", await GoogleAsync(browser, code));
        Assert.Null(await SignedInAsAsync(browser));
    }

    [Fact]
    public async Task TheCodeIsExchangedWithTheConfiguredRedirectAddress()
    {
        using var browser = api.CreateBrowser();
        var (_, code) = api.Google.Register($"{Browsers.NewUserName("g_redir")}@example.com");
        await GoogleAsync(browser, code);
        Assert.All(api.Google.RedirectsExchanged, redirect => Assert.Equal(RedirectAddress, redirect));
        Assert.NotEmpty(api.Google.RedirectsExchanged);
    }

    [Theory]
    [InlineData("/lists?list=finished", "/lists?list=finished")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("//evil.example/", "/")]
    [InlineData("/\\evil.example/", "/")]
    [InlineData("/api/user/export", "/")]
    [InlineData("/continue-sign-in", "/")]
    public async Task TheReaderLandsOnALocalAddressOnly(string asked, string landed)
    {
        using var browser = api.CreateBrowser();
        var (person, _) = await GoogleAccountAsync(browser, "g_ret");

        using var later = api.CreateBrowser();
        Assert.Equal(landed, await GoogleAsync(later, api.Google.CodeFor(person), returnUrl: asked));
    }

    [Fact]
    public async Task AProviderNotOffered_EndsOnThePageThatSaysSo()
    {
        using var browser = api.CreateBrowser();
        var start = await browser.GetAsync("/api/auth/external/apple");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal("/continue-sign-in#error=not-offered", start.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task WithNoAnswer_ThereIsNothingPending_AndEachStepSaysItExpired()
    {
        using var browser = api.CreateBrowser();
        await (await browser.GetAsync("/api/auth/external/pending")).ExpectAsync(HttpStatusCode.NoContent);
        Assert.Equal(ExternalSignInController.ExpiredStep,
            (await (await ChooseNameAsync(browser, Browsers.NewUserName("g_late"))).ReadAsync<ExternalRefusedDto>(HttpStatusCode.Conflict)).Step);
        Assert.Equal(ExternalSignInController.ExpiredStep,
            (await (await LinkAsync(browser, Browsers.Password)).ReadAsync<ExternalRefusedDto>(HttpStatusCode.Conflict)).Step);

        // And Done with nothing to finish says the same, on the page.
        var done = await browser.GetAsync(ExternalSignIn.DonePath);
        Assert.Equal("/continue-sign-in#error=expired", done.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Forgetting_ForgetsTheAnswer()
    {
        using var browser = api.CreateBrowser();
        var (_, code) = api.Google.Register($"{Browsers.NewUserName("g_forget")}@example.com");
        await GoogleAsync(browser, code);
        await (await browser.SendAsync(HttpMethod.Delete, "/api/auth/external/pending")).ExpectAsync(HttpStatusCode.NoContent);
        await (await browser.GetAsync("/api/auth/external/pending")).ExpectAsync(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSession_IsRememberedAsTheDialogAsked_AndRaisesTheSignedInFlag(bool remember)
    {
        using var browser = api.CreateBrowser();
        var (person, _) = await GoogleAccountAsync(browser, "g_rem");

        using var later = api.CreateBrowser();
        var state = await StartAsync(later, remember: remember);
        var callback = await later.GetAsync($"/api/auth/signin-google?code={api.Google.CodeFor(person)}&state={Uri.EscapeDataString(state)}");
        var done = await later.GetAsync(callback.Headers.Location!.OriginalString);

        var cookies = done.Headers.GetValues("Set-Cookie").ToList();
        var session = Assert.Single(cookies, cookie => cookie.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal));
        Assert.Equal(remember, session.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(cookies, cookie => cookie.StartsWith($"{SignedInFlag.CookieName}=1", StringComparison.Ordinal));
        // The provider's answer is forgotten with the same response.
        Assert.Contains(cookies, cookie => cookie.StartsWith("Identity.External=;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAccountWithNoPassword_CannotBeDeletedOrEmptied_UntilItSetsOneThroughItsInbox()
    {
        using var browser = api.CreateBrowser();
        var (person, made) = await GoogleAccountAsync(browser, "g_nopw");

        var deleted = await browser.SendAsync(HttpMethod.Delete, "/api/user", new PasswordConfirmationDto("anything-1"));
        await deleted.ExpectAsync(HttpStatusCode.Conflict);
        Assert.Contains("\"noPassword\":true", await deleted.Content.ReadAsStringAsync());
        await (await browser.SendAsync(HttpMethod.Delete, "/api/user/library", new PasswordConfirmationDto("anything-1")))
            .ExpectAsync(HttpStatusCode.Conflict);
        await using (var db = api.Database())
            Assert.Equal(0, (await db.Users.SingleAsync(u => u.Id == made.Profile.Id)).AccessFailedCount);

        // The link says "set", not "reset", and setting it ends the session as a reset does.
        await SetPasswordAsync(person.Email);
        Assert.Equal("Set a password for MyVideoGameList", api.Mail.SentTo(person.Email)[^1].Subject);
        Assert.Null(await SignedInAsAsync(browser));

        await (await browser.LoginAsync(person.Email, Browsers.Password)).ExpectAsync(HttpStatusCode.OK);
        await (await browser.SendAsync(HttpMethod.Delete, "/api/user", new PasswordConfirmationDto(Browsers.Password)))
            .ExpectAsync(HttpStatusCode.NoContent);
        await using (var db = api.Database())
            Assert.False(await db.UserLogins.AnyAsync(login => login.ProviderKey == person.Sub));
    }

    [Fact]
    public async Task Unlinking_IsRefusedWhileItIsTheOnlyWayIn_AndKeepsTheSessionOnceItIsNot()
    {
        using var browser = api.CreateBrowser();
        var (person, made) = await GoogleAccountAsync(browser, "g_unlink");

        var before = await browser.GetJsonAsync<SignInMethodsDto>("/api/user/sign-in");
        Assert.False(before.HasPassword);
        Assert.Equal([new LinkedProviderDto("google", "Google", true), new LinkedProviderDto("facebook", "Facebook", false)], before.Providers);
        await (await browser.SendAsync(HttpMethod.Delete, "/api/user/sign-in/google")).ExpectAsync(HttpStatusCode.Conflict);

        // Setting a password takes Google off (a reset proves the inbox, and ends every other way in), and
        // Google, the address's own provider, links it again at its next sign-in.
        await SetPasswordAsync(person.Email);
        Assert.Equal((true, true, ""), await AccountAsync(made.Profile.Id));
        Assert.Equal(Lists, await GoogleAsync(browser, api.Google.CodeFor(person)));
        Assert.Equal((true, true, person.Sub), await AccountAsync(made.Profile.Id));

        var methods = await (await browser.SendAsync(HttpMethod.Delete, "/api/user/sign-in/google"))
            .ReadAsync<SignInMethodsDto>(HttpStatusCode.OK);
        Assert.True(methods.HasPassword);
        Assert.Equal([new LinkedProviderDto("google", "Google", false), new LinkedProviderDto("facebook", "Facebook", false)], methods.Providers);
        Assert.Equal(made.Profile.Id, (await SignedInAsAsync(browser))?.Id);
        Assert.Equal((true, true, ""), await AccountAsync(made.Profile.Id));
    }

    [Fact]
    public async Task APasswordReset_TakesOffALinkThatOnlyVouchedForTheAddress_SoItsOldHolderIsShutOut()
    {
        // Somebody whose Google account still says an address they no longer hold makes an account with it.
        using var holder = api.CreateBrowser();
        var userName = Browsers.NewUserName("g_stale");
        var (person, code) = api.Google.Register($"{userName}@example.com");
        await GoogleAsync(holder, code);
        var made = await (await ChooseNameAsync(holder, userName)).ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);

        // The address's owner today asks for a reset, which reaches them, and sets a password.
        await SetPasswordAsync(person.Email);
        Assert.Equal((true, true, ""), await AccountAsync(made.Profile.Id));
        Assert.Null(await SignedInAsAsync(holder));

        // The Google account no longer signs in: it is asked for a password it does not have.
        using var again = api.CreateBrowser();
        Assert.Equal(ExternalSignInPage.Path, await GoogleAsync(again, api.Google.CodeFor(person)));
        Assert.Equal("password", (await PendingAsync(again)).Step);
        await (await LinkAsync(again, "a-guess-at-it-1")).ExpectAsync(HttpStatusCode.Unauthorized);
        Assert.Null(await SignedInAsAsync(again));
    }

    [Fact]
    public async Task TheExport_HoldsTheLinkedSignIn()
    {
        using var browser = api.CreateBrowser();
        var (person, _) = await GoogleAccountAsync(browser, "g_export");

        var export = await browser.GetJsonAsync<UserDataExportDto>("/api/user/export");
        Assert.Equal([new LinkedSignInExportDto("Google", person.Sub)], export.Account.LinkedSignIns);
    }

    [Fact]
    public async Task NoLogLine_HoldsTheAddress()
    {
        using var browser = api.CreateBrowser();
        var (person, _) = await GoogleAccountAsync(browser, "g_logs");

        var userName = Browsers.NewUserName("g_logpw");
        var email = $"{userName}@example.net";
        await ConfirmedAccountAsync(email, userName);
        using var linking = api.CreateBrowser();
        var (_, code) = api.Google.Register(email);
        await GoogleAsync(linking, code);
        await (await LinkAsync(linking, "a-wrong-one-1")).ExpectAsync(HttpStatusCode.Unauthorized);
        await (await LinkAsync(linking, Browsers.Password)).ExpectAsync(HttpStatusCode.OK);

        Assert.Contains(api.Logs.Lines, line => line.Contains("A Google sign-in", StringComparison.Ordinal));
        Assert.DoesNotContain(api.Logs.Lines, line => line.Contains(person.Email, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(api.Logs.Lines, line => line.Contains(email, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(api.Logs.Lines, line => line.Contains(person.Sub, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheAccountAndItsLink_AreWrittenTogether_OrNotAtAll()
    {
        // A Google account already linked elsewhere cannot be the link of a new account: the claim fails as a
        // whole, and leaves no account holding the name.
        using var first = api.CreateBrowser();
        var (person, _) = await GoogleAccountAsync(first, "g_tx");

        await using var scope = api.Services.CreateAsyncScope();
        var claims = scope.ServiceProvider.GetRequiredService<IUserNameClaimService>();
        var userName = Browsers.NewUserName("g_tx2");
        var user = new ApplicationUser { UserName = userName, Email = $"{userName}@example.com", EmailConfirmed = true };

        var result = await claims.RegisterWithLoginAsync(user, new UserLoginInfo("Google", person.Sub, "Google"));
        Assert.False(result.Succeeded);
        await using var db = api.Database();
        Assert.False(await db.Users.AnyAsync(u => u.UserName == userName));
    }
}
