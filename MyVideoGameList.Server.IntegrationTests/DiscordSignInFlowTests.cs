using System.Net;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// Signing in with Discord (ADR 0114), end to end through the framework's generic OAuth handler and
/// <c>DiscordSignInHandler</c>, against <see cref="StandInDiscord"/>. The decisions after the answer are Google's
/// (<see cref="ExternalSignInFlowTests"/>); what is Discord's own is what its answer proves, a verified address
/// vouched for and never authoritative, the issuer it names, its endpoints and its User-Agent.
/// </summary>
public class DiscordSignInFlowTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private const string RedirectAddress = "https://localhost:58546/api/auth/signin-discord";

    private const string Lists = "/lists";

    /// <summary>The challenge: the browser sent to Discord's authorization page, with the state to come back with.</summary>
    private static async Task<string> StartAsync(HttpClient browser)
    {
        var start = await browser.GetAsync($"/api/auth/external/discord?returnUrl={Uri.EscapeDataString(Lists)}");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);

        var challenge = start.Headers.Location!;
        Assert.Equal(SignInProviderRegistration.DiscordAuthorizationEndpoint, challenge.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(challenge.Query);
        Assert.Equal(RedirectAddress, query["redirect_uri"]);
        Assert.Equal("identify email", query["scope"]);
        Assert.Equal(StandInDiscord.ClientId, query["client_id"]);
        Assert.False(query.ContainsKey("code_challenge"));
        return query["state"]!;
    }

    /// <summary>Comes back from Discord as Discord sends a browser back, and follows the API to where it sends the reader.</summary>
    private static async Task<string> BackAsync(HttpClient browser, string query)
    {
        var callback = await browser.GetAsync($"/api/auth/signin-discord?{query}");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var next = callback.Headers.Location!.OriginalString;
        if (next != ExternalSignIn.DonePath) return next;

        var done = await browser.GetAsync(next);
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        return done.Headers.Location!.OriginalString;
    }

    private static async Task<string> DiscordAsync(HttpClient browser, string code, string? issuer = DiscordAddress.Issuer)
    {
        var state = await StartAsync(browser);
        var iss = issuer is null ? "" : $"&iss={Uri.EscapeDataString(issuer)}";
        return await BackAsync(browser, $"code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}{iss}");
    }

    private static async Task<ExternalPendingDto> PendingAsync(HttpClient browser) =>
        await browser.GetJsonAsync<ExternalPendingDto>("/api/auth/external/pending");

    private async Task ConfirmedAccountAsync(string email, string userName)
    {
        using var owner = api.CreateBrowser();
        await (await owner.SignUpAsync(email, userName)).ExpectAsync(HttpStatusCode.OK);
        var link = api.Mail.LatestConfirmationTo(email);
        await (await owner.SendAsync(HttpMethod.Post, "/api/auth/confirm-email", new ConfirmEmailDto(link.UserId, link.Token)))
            .ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AVerifiedAddress_MakesAnAccountConfirmedByDiscord_KeepingItsIdAndNoToken()
    {
        using var browser = api.CreateBrowser();
        var userName = Browsers.NewUserName("d_new");
        var (person, code) = api.Discord.Register($"{userName}@example.com");

        Assert.Equal(ExternalSignInPage.Path, await DiscordAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal(("discord", "Discord", person.Email, "choose-name"), (pending.Provider, pending.ProviderName, pending.Email, pending.Step));

        var made = await (await browser.SendAsync(HttpMethod.Post, "/api/auth/external/account", new ExternalAccountDto(userName)))
            .ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);
        Assert.False(made.Profile.HasPassword);

        await using (var db = api.Database())
        {
            Assert.True((await db.Users.SingleAsync(u => u.Id == made.Profile.Id)).EmailConfirmed);
            Assert.Equal(person.Id, (await db.UserLogins.SingleAsync(login => login.UserId == made.Profile.Id)).ProviderKey);
            // Neither Discord's access token nor its refresh token is kept anywhere of Identity's.
            Assert.False(await db.UserTokens.AnyAsync(token => token.UserId == made.Profile.Id));
        }

        // Nothing was mailed to an address that came from Discord (ADR 0114 §3).
        Assert.Empty(api.Mail.SentTo(person.Email!));

        using var later = api.CreateBrowser();
        Assert.Equal(Lists, await DiscordAsync(later, api.Discord.CodeFor(person)));
    }

    [Fact]
    public async Task EveryRequestToDiscord_CarriesTheUserAgentItAsksFor()
    {
        using var browser = api.CreateBrowser();
        var (_, code) = api.Discord.Register($"{Browsers.NewUserName("d_ua")}@example.com");
        await DiscordAsync(browser, code);

        Assert.NotEmpty(api.Discord.UserAgents);
        Assert.All(api.Discord.UserAgents, agent => Assert.Equal(SignInProviderRegistration.DiscordUserAgent, agent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AnAddressDiscordHasNotVerified_OrNone_LeadsNowhere(bool? verified)
    {
        using var browser = api.CreateBrowser();
        var (_, code) = verified is { } v
            ? api.Discord.Register($"{Browsers.NewUserName("d_unver")}@example.com", verified: v)
            : api.Discord.Register(email: null);

        Assert.Equal(ExternalSignInPage.Path, await DiscordAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal("no-address", pending.Step);
        Assert.Null(pending.Email);
    }

    [Fact]
    public async Task EvenAGmailAddress_IsNotDiscordsToProve_SoAnExistingAccountsPasswordLinksIt()
    {
        var userName = Browsers.NewUserName("d_gmail");
        var email = $"{userName}@gmail.com";
        await ConfirmedAccountAsync(email, userName);

        using var browser = api.CreateBrowser();
        var (_, code) = api.Discord.Register(email);
        Assert.Equal(ExternalSignInPage.Path, await DiscordAsync(browser, code));
        Assert.Equal("password", (await PendingAsync(browser)).Step);

        await (await browser.SendAsync(HttpMethod.Post, "/api/auth/external/link", new ExternalLinkDto(Browsers.Password)))
            .ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnAccountThatSignsInWithGoogleOnly_IsSentThereByDiscord()
    {
        // Made through Google, so it has no password to link Discord with.
        using var first = api.CreateBrowser();
        var userName = Browsers.NewUserName("d_google");
        var (google, googleCode) = api.Google.Register($"{userName}@gmail.com");
        var start = await first.GetAsync("/api/auth/external/google?returnUrl=%2F");
        var state = QueryHelpers.ParseQuery(start.Headers.Location!.Query)["state"].ToString();
        var callback = await first.GetAsync($"/api/auth/signin-google?code={googleCode}&state={Uri.EscapeDataString(state)}");
        await first.GetAsync(callback.Headers.Location!.OriginalString);
        await (await first.SendAsync(HttpMethod.Post, "/api/auth/external/account", new ExternalAccountDto(userName)))
            .ExpectAsync(HttpStatusCode.OK);

        using var browser = api.CreateBrowser();
        var (_, code) = api.Discord.Register(google.Email);
        Assert.Equal(ExternalSignInPage.Path, await DiscordAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal("other-method", pending.Step);
        Assert.Equal(["Google"], pending.OtherProviders);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://accounts.google.com")]
    [InlineData("https://discord.com/")]
    public async Task ACodeWithoutDiscordAsItsIssuer_IsRefusedBeforeItIsExchanged(string? issuer)
    {
        using var browser = api.CreateBrowser();
        var (_, code) = api.Discord.Register($"{Browsers.NewUserName("d_iss")}@example.com");
        var exchangesBefore = api.Discord.UserAgents.Count;

        Assert.Equal("/continue-sign-in#error=failed", await DiscordAsync(browser, code, issuer));
        Assert.Equal(exchangesBefore, api.Discord.UserAgents.Count);
    }

    [Fact]
    public async Task CancelledAtDiscord_EndsOnThePageThatSaysSo()
    {
        using var browser = api.CreateBrowser();
        var state = await StartAsync(browser);
        Assert.Equal("/continue-sign-in#error=cancelled", await BackAsync(browser,
            $"error=access_denied&error_description=The+resource+owner+or+authorization+server+denied+the+request&state={Uri.EscapeDataString(state)}&iss={Uri.EscapeDataString(DiscordAddress.Issuer)}"));
    }

    [Fact]
    public async Task ARefusedExchange_Fails()
    {
        using var browser = api.CreateBrowser();
        Assert.Equal("/continue-sign-in#error=failed", await DiscordAsync(browser, "dc-code-nobody-was-given"));
    }
}
