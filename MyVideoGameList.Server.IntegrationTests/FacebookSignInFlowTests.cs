using System.Net;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// Signing in with Facebook (ADR 0113), end to end through the framework's own Facebook handler, against
/// <see cref="StandInFacebook"/>. The decisions are the ones Google's flows test (<see cref="ExternalSignInFlowTests"/>);
/// what is Facebook's own is what its answer proves: an address it gives is vouched for and never
/// authoritative, since Facebook is nobody's mail provider.
/// </summary>
public class FacebookSignInFlowTests(ApiFactory api) : IClassFixture<ApiFactory>
{
    private const string RedirectAddress = "https://localhost:58546/api/auth/signin-facebook";

    private const string Lists = "/lists";

    private static async Task<string> FacebookAsync(HttpClient browser, string code)
    {
        var start = await browser.GetAsync($"/api/auth/external/facebook?returnUrl={Uri.EscapeDataString(Lists)}");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);

        var challenge = start.Headers.Location!;
        Assert.Equal("www.facebook.com", challenge.Host);
        var query = QueryHelpers.ParseQuery(challenge.Query);
        Assert.Equal(RedirectAddress, query["redirect_uri"]);
        Assert.Equal("email", query["scope"]);
        Assert.Equal(StandInFacebook.AppId, query["client_id"]);

        var callback = await browser.GetAsync(
            $"/api/auth/signin-facebook?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(query["state"]!)}");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var next = callback.Headers.Location!.OriginalString;
        if (next != ExternalSignIn.DonePath) return next;

        var done = await browser.GetAsync(next);
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        return done.Headers.Location!.OriginalString;
    }

    private static async Task<ExternalPendingDto> PendingAsync(HttpClient browser) =>
        await browser.GetJsonAsync<ExternalPendingDto>("/api/auth/external/pending");

    [Fact]
    public async Task ANewAddress_MakesAnAccountConfirmedByFacebook_AskingItForTheAddressAlone()
    {
        using var browser = api.CreateBrowser();
        var userName = Browsers.NewUserName("f_new");
        var (person, code) = api.Facebook.Register($"{userName}@example.com");

        Assert.Equal(ExternalSignInPage.Path, await FacebookAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal(("facebook", "Facebook", person.Email, "choose-name"), (pending.Provider, pending.ProviderName, pending.Email, pending.Step));

        var made = await (await browser.SendAsync(HttpMethod.Post, "/api/auth/external/account", new ExternalAccountDto(userName)))
            .ReadAsync<ExternalSignedInDto>(HttpStatusCode.OK);
        Assert.False(made.Profile.HasPassword);

        await using (var db = api.Database())
        {
            Assert.True((await db.Users.SingleAsync(u => u.Id == made.Profile.Id)).EmailConfirmed);
            Assert.Equal(person.Id, (await db.UserLogins.SingleAsync(login => login.UserId == made.Profile.Id)).ProviderKey);
        }

        // Nothing about the person but the address was asked for.
        Assert.All(api.Facebook.FieldsAsked, fields => Assert.Equal("email", fields));

        using var later = api.CreateBrowser();
        Assert.Equal(Lists, await FacebookAsync(later, api.Facebook.CodeFor(person)));
    }

    [Fact]
    public async Task EvenAGmailAddress_IsNotFacebooksToProve_SoAnExistingAccountsPasswordLinksIt()
    {
        var userName = Browsers.NewUserName("f_gmail");
        var email = $"{userName}@gmail.com";
        using (var owner = api.CreateBrowser())
        {
            await (await owner.SignUpAsync(email, userName)).ExpectAsync(HttpStatusCode.OK);
            var link = api.Mail.LatestConfirmationTo(email);
            await (await owner.SendAsync(HttpMethod.Post, "/api/auth/confirm-email", new ConfirmEmailDto(link.UserId, link.Token)))
                .ExpectAsync(HttpStatusCode.NoContent);
        }

        using var browser = api.CreateBrowser();
        var (_, code) = api.Facebook.Register(email);
        Assert.Equal(ExternalSignInPage.Path, await FacebookAsync(browser, code));
        Assert.Equal("password", (await PendingAsync(browser)).Step);

        await (await browser.SendAsync(HttpMethod.Post, "/api/auth/external/link", new ExternalLinkDto(Browsers.Password)))
            .ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task NoAddressFromFacebook_LeadsNowhere()
    {
        using var browser = api.CreateBrowser();
        var (_, code) = api.Facebook.Register(email: null);

        Assert.Equal(ExternalSignInPage.Path, await FacebookAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal("no-address", pending.Step);
        Assert.Null(pending.Email);
    }

    [Fact]
    public async Task AnAccountThatSignsInWithGoogleOnly_IsSentThereByFacebook()
    {
        // Made through Google, so it has no password to link Facebook with.
        using var first = api.CreateBrowser();
        var userName = Browsers.NewUserName("f_other");
        var (google, googleCode) = api.Google.Register($"{userName}@gmail.com");
        await GoogleSignUpAsync(first, googleCode, userName);

        using var browser = api.CreateBrowser();
        var (_, code) = api.Facebook.Register(google.Email);
        Assert.Equal(ExternalSignInPage.Path, await FacebookAsync(browser, code));
        var pending = await PendingAsync(browser);
        Assert.Equal("other-method", pending.Step);
        Assert.Equal(["Google"], pending.OtherProviders);
    }

    /// <summary>A Google sign-up on <paramref name="browser"/>, through the same steps <see cref="ExternalSignInFlowTests"/> takes.</summary>
    private static async Task GoogleSignUpAsync(HttpClient browser, string code, string userName)
    {
        var start = await browser.GetAsync("/api/auth/external/google?returnUrl=%2F");
        var state = QueryHelpers.ParseQuery(start.Headers.Location!.Query)["state"].ToString();
        var callback = await browser.GetAsync($"/api/auth/signin-google?code={code}&state={Uri.EscapeDataString(state)}");
        await browser.GetAsync(callback.Headers.Location!.OriginalString);
        await (await browser.SendAsync(HttpMethod.Post, "/api/auth/external/account", new ExternalAccountDto(userName)))
            .ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheCodeIsExchangedForTheConfiguredRedirectAddress_AndARefusedOneFails()
    {
        using var browser = api.CreateBrowser();
        Assert.Equal("/continue-sign-in#error=failed", await FacebookAsync(browser, "fb-code-nobody-was-given"));
    }
}
