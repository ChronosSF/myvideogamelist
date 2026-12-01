using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;
using MyVideoGameList.Server.Services.Email;
using NSubstitute;

namespace MyVideoGameList.Server.Tests;

/// <summary>
/// Signing in with a provider (ADR 0113), in the parts that need no host: what an answer may do, what Google's
/// answer proves, where the reader may land, how the keys are read and refused, and where failures go. The flows
/// themselves are the integration suite's <c>ExternalSignInFlowTests</c>.
/// </summary>
public class SignInProviderTests
{
    private static AccountFacts Account(bool confirmed = true, bool password = true, bool thisProvider = false, params string[] others) =>
        new(confirmed, password, thisProvider, others);

    // ── What an answer may do ─────────────────────────────────────────────────

    [Fact]
    public void Decide_ALinkedAccount_SignsInWhateverTheAddressSays()
    {
        Assert.Equal(ExternalStep.SignIn, ExternalSignInRules.Decide(false, false, Account(), null));
        Assert.Equal(ExternalStep.SignIn, ExternalSignInRules.Decide(true, true, Account(password: false), Account(confirmed: false)));
    }

    [Fact]
    public void Decide_ALinkedAccountNeverConfirmed_GetsNoSession() =>
        Assert.Equal(ExternalStep.Unconfirmed, ExternalSignInRules.Decide(true, true, Account(confirmed: false), null));

    [Fact]
    public void Decide_AnAddressNotVouchedFor_LeadsNowhere_EvenToTheAccountThatHoldsIt()
    {
        Assert.Equal(ExternalStep.NoAddress, ExternalSignInRules.Decide(false, false, null, null));
        Assert.Equal(ExternalStep.NoAddress, ExternalSignInRules.Decide(false, false, null, Account()));
    }

    [Fact]
    public void Decide_AVouchedAddressNobodyHolds_MakesANewAccount()
    {
        Assert.Equal(ExternalStep.ChooseName, ExternalSignInRules.Decide(true, false, null, null));
        Assert.Equal(ExternalStep.ChooseName, ExternalSignInRules.Decide(true, true, null, null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Decide_AnUnconfirmedAccountAtTheAddress_IsNeverLinked(bool authoritative) =>
        Assert.Equal(ExternalStep.Unconfirmed, ExternalSignInRules.Decide(true, authoritative, null, Account(confirmed: false)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Decide_AnAccountLinkedToAnotherOfTheSameProvider_IsNotLinkedAgain(bool authoritative) =>
        Assert.Equal(ExternalStep.LinkedElsewhere, ExternalSignInRules.Decide(true, authoritative, null, Account(thisProvider: true)));

    [Fact]
    public void Decide_TheAddressesOwnProvider_LinksAConfirmedAccount() =>
        Assert.Equal(ExternalStep.Link, ExternalSignInRules.Decide(true, true, null, Account()));

    [Fact]
    public void Decide_AProviderThatVerifiedTheAddressOnce_AsksForThePassword_OrSendsToTheOtherWayIn()
    {
        Assert.Equal(ExternalStep.Password, ExternalSignInRules.Decide(true, false, null, Account()));
        Assert.Equal(ExternalStep.OtherMethod, ExternalSignInRules.Decide(true, false, null, Account(password: false, others: "Another provider")));
    }

    [Theory]
    [InlineData(ExternalStep.ChooseName, "choose-name")]
    [InlineData(ExternalStep.LinkedElsewhere, "linked-elsewhere")]
    [InlineData(ExternalStep.NoAddress, "no-address")]
    [InlineData(ExternalStep.OtherMethod, "other-method")]
    public void Name_IsKebabCase(ExternalStep step, string name) => Assert.Equal(name, ExternalSignInRules.Name(step));

    // ── What Google's answer proves ───────────────────────────────────────────

    private static ClaimsIdentity Described(string json, string? email)
    {
        var identity = new ClaimsIdentity();
        if (email is not null) identity.AddClaim(new Claim(ClaimTypes.Email, email));
        using var user = JsonDocument.Parse(json);
        GoogleAddress.Describe(user.RootElement, identity);
        return identity;
    }

    [Theory]
    [InlineData("""{"email_verified":true}""", "someone@gmail.com", true, true)]
    [InlineData("""{"email_verified":"true"}""", "Someone@GMAIL.com", true, true)]
    [InlineData("""{"email_verified":true,"hd":"company.example"}""", "someone@company.example", true, true)]
    [InlineData("""{"email_verified":true}""", "someone@company.example", true, false)]
    [InlineData("""{"email_verified":true,"hd":""}""", "someone@company.example", true, false)]
    [InlineData("""{"email_verified":false}""", "someone@gmail.com", false, false)]
    [InlineData("""{"email_verified":"false"}""", "someone@gmail.com", false, false)]
    [InlineData("""{}""", "someone@gmail.com", false, false)]
    [InlineData("""{"email_verified":true}""", "someone@notgmail.com.example", true, false)]
    [InlineData("""{"email_verified":true}""", null, false, false)]
    public void Describe_SaysWhatGooglesAnswerProves(string json, string? email, bool vouched, bool authoritative)
    {
        var principal = new ClaimsPrincipal(Described(json, email));
        Assert.Equal(vouched, SignInClaims.Says(principal, SignInClaims.Vouched));
        Assert.Equal(authoritative, SignInClaims.Says(principal, SignInClaims.Authoritative));
    }

    [Theory]
    [InlineData("""{"verified":true}""", "someone@example.com", true)]
    [InlineData("""{"verified":true}""", "someone@gmail.com", true)]
    [InlineData("""{"verified":false}""", "someone@example.com", false)]
    [InlineData("""{"verified":"true"}""", "someone@example.com", false)]
    [InlineData("""{}""", "someone@example.com", false)]
    [InlineData("""{"verified":true}""", null, false)]
    public void Describe_DiscordsVerifiedAddressIsVouchedFor_AndNeverAuthoritative(string json, string? email, bool vouched)
    {
        var identity = new ClaimsIdentity();
        if (email is not null) identity.AddClaim(new Claim(ClaimTypes.Email, email));
        using var user = JsonDocument.Parse(json);
        DiscordAddress.Describe(user.RootElement, identity);

        var principal = new ClaimsPrincipal(identity);
        Assert.Equal(vouched, SignInClaims.Says(principal, SignInClaims.Vouched));
        Assert.False(SignInClaims.Says(principal, SignInClaims.Authoritative));
    }

    // ── Where the reader may land ─────────────────────────────────────────────

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/lists?list=finished", "/lists?list=finished")]
    [InlineData("/games/12#reviews", "/games/12#reviews")]
    [InlineData("/apiary", "/apiary")]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("lists", "/")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("//evil.example/", "/")]
    [InlineData("/\\evil.example/", "/")]
    [InlineData("/lists\\..\\x", "/")]
    [InlineData("/lists\r\nSet-Cookie: x", "/")]
    [InlineData("/api", "/")]
    [InlineData("/api/user/export", "/")]
    [InlineData("/API/auth/external/done", "/")]
    [InlineData("/continue-sign-in", "/")]
    [InlineData("/continue-sign-in.data", "/")]
    [InlineData("/continue-sign-in#error=failed", "/")]
    public void LocalReturn_IsAPathOnThisSiteOrTheHomePage(string? wanted, string landed) =>
        Assert.Equal(landed, LocalReturn.Of(wanted));

    [Fact]
    public void LocalReturn_RefusesAnAddressLongerThanAnyPageNeeds() =>
        Assert.Equal("/", LocalReturn.Of("/" + new string('a', 2048)));

    // ── Where a failure goes ──────────────────────────────────────────────────

    [Fact]
    public void Failed_PutsTheWordAfterTheFragment()
    {
        Assert.Equal("/continue-sign-in#error=cancelled", ExternalSignInPage.Failed(ExternalSignInFailure.Cancelled));
        Assert.Equal("/continue-sign-in#error=not-offered", ExternalSignInPage.Failed(ExternalSignInFailure.NotOffered));
    }

    [Fact]
    public void FailureOf_AProviderThatDidNotAnswer_IsUnavailable_AnythingElseFailed()
    {
        Assert.Equal(ExternalSignInFailure.Unavailable,
            ExternalSignInPage.FailureOf(new AuthenticationFailureException("wrapped", new HttpRequestException("down"))));
        Assert.Equal(ExternalSignInFailure.Unavailable, ExternalSignInPage.FailureOf(new TaskCanceledException()));
        Assert.Equal(ExternalSignInFailure.Failed, ExternalSignInPage.FailureOf(new AuthenticationFailureException("Correlation failed.")));
        Assert.Equal(ExternalSignInFailure.Failed, ExternalSignInPage.FailureOf(null));
    }

    // ── The redirect address ──────────────────────────────────────────────────

    [Fact]
    public void TheRedirectAddress_IsTheConfiguredOriginsCallback() =>
        Assert.Equal(
            "https://dev.myvideogamelist.net/api/auth/signin-google",
            SignInRedirect.For(new EmailLinks(new Uri("https://dev.myvideogamelist.net/")), SignInProviderRegistration.Google.CallbackPath));

    // ── The keys ──────────────────────────────────────────────────────────────

    private static ServiceProvider Register(string environment = "Production", params (string Key, string? Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create(setting.Key, setting.Value)))
            .Build();
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(environment);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new EmailLinks(new Uri("https://localhost:58546")));
        services.AddSignInProviders(configuration, host);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void NoKeys_StartsAndOffersNoProvider()
    {
        using var services = Register();
        Assert.Empty(services.GetRequiredService<SignInProviders>().On);
    }

    [Fact]
    public void KeysThatSayNone_AreNoKeys()
    {
        using var services = Register(settings: [("Authentication:Google:ClientId", "none"), ("Authentication:Google:ClientSecret", " NONE ")]);
        Assert.Empty(services.GetRequiredService<SignInProviders>().On);
    }

    [Fact]
    public void BothKeys_OfferGoogle_WithItsCallbackUnderTheApi_AndNoProfileScope()
    {
        using var services = Register(settings: [("Authentication:Google:ClientId", "id"), ("Authentication:Google:ClientSecret", "secret")]);

        Assert.Equal(new[] { SignInProviderRegistration.Google }, services.GetRequiredService<SignInProviders>().On);
        var google = services.GetRequiredService<IOptionsMonitor<GoogleOptions>>().Get(GoogleDefaults.AuthenticationScheme);
        Assert.Equal("/api/auth/signin-google", google.CallbackPath);
        Assert.Equal(new[] { "email", "openid" }, google.Scope.Order());
        Assert.Equal(SignInProviderRegistration.GoogleUserInformationEndpoint, google.UserInformationEndpoint);
        Assert.Equal(TimeSpan.FromSeconds(10), google.BackchannelTimeout);
        Assert.False(google.SaveTokens);
    }

    [Fact]
    public void DiscordsPair_OffersDiscord_AtApiV10_WithTheUserAgentItAsksFor()
    {
        using var services = Register(settings: [("Authentication:Discord:ClientId", "id"), ("Authentication:Discord:ClientSecret", "secret")]);

        Assert.Equal(new[] { SignInProviderRegistration.Discord }, services.GetRequiredService<SignInProviders>().On);
        var discord = services.GetRequiredService<IOptionsMonitor<OAuthOptions>>().Get(SignInProviderRegistration.Discord.Scheme);
        Assert.Equal("/api/auth/signin-discord", discord.CallbackPath);
        Assert.Equal("https://discord.com/oauth2/authorize", discord.AuthorizationEndpoint);
        Assert.Equal("https://discord.com/api/v10/oauth2/token", discord.TokenEndpoint);
        Assert.Equal("https://discord.com/api/v10/users/@me", discord.UserInformationEndpoint);
        Assert.Equal(new[] { "email", "identify" }, discord.Scope.Order());
        Assert.False(discord.UsePkce);
        Assert.False(discord.SaveTokens);
        Assert.Equal("DiscordBot (https://myvideogamelist.net, 1.0)", discord.Backchannel.DefaultRequestHeaders.UserAgent.ToString());
    }

    [Theory]
    [InlineData("Authentication:Google:ClientId")]
    [InlineData("Authentication:Google:ClientSecret")]
    [InlineData("Authentication:Discord:ClientId")]
    [InlineData("Authentication:Discord:ClientSecret")]
    public void HalfAPair_DoesNotStart(string key)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Register(settings: [(key, "set")]));
        Assert.Contains("only one is set", failure.Message);
    }

    [Theory]
    [InlineData("Development", "https://accounts.example/auth")]
    [InlineData("Production", "http://localhost:5183/auth")]
    public void StandInEndpoints_AreForALoopbackAddressInDevelopmentOnly(string environment, string authorization)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Register(environment,
            ("Authentication:Google:ClientId", "id"),
            ("Authentication:Google:ClientSecret", "secret"),
            ("Authentication:Google:AuthorizationEndpoint", authorization),
            ("Authentication:Google:TokenEndpoint", "http://localhost:5183/token"),
            ("Authentication:Google:UserInformationEndpoint", "http://localhost:5183/userinfo")));
        Assert.Contains("stand-in", failure.Message);
    }

    [Fact]
    public void StandInEndpoints_MoveGoogleToTheStandIn_InDevelopment()
    {
        using var services = Register("Development",
            ("Authentication:Google:ClientId", "id"),
            ("Authentication:Google:ClientSecret", "secret"),
            ("Authentication:Google:AuthorizationEndpoint", "http://localhost:5183/auth"),
            ("Authentication:Google:TokenEndpoint", "http://localhost:5183/token"),
            ("Authentication:Google:UserInformationEndpoint", "http://127.0.0.1:5183/userinfo"));

        var google = services.GetRequiredService<IOptionsMonitor<GoogleOptions>>().Get(GoogleDefaults.AuthenticationScheme);
        Assert.Equal("http://localhost:5183/auth", google.AuthorizationEndpoint);
        Assert.Equal("http://127.0.0.1:5183/userinfo", google.UserInformationEndpoint);
    }

    // ── The parameters ────────────────────────────────────────────────────────

    [Fact]
    public void Map_ReadsEachParameterIntoItsKey()
    {
        var settings = SignInParameters.Map("/mvgl/dev/sign-in", [
            ("/mvgl/dev/sign-in/google/client-id", "id"),
            ("/mvgl/dev/sign-in/google/client-secret", "secret"),
            ("/mvgl/dev/sign-in/discord/client-id", "discord-id"),
            ("/mvgl/dev/sign-in/discord/client-secret", "discord-secret"),
        ]);

        Assert.Equal("id", settings["Authentication:Google:ClientId"]);
        Assert.Equal("secret", settings["Authentication:Google:ClientSecret"]);
        Assert.Equal("discord-id", settings["Authentication:Discord:ClientId"]);
        Assert.Equal("discord-secret", settings["Authentication:Discord:ClientSecret"]);
    }

    [Fact]
    public void Map_NothingUnderThePath_IsNoKeys() => Assert.Empty(SignInParameters.Map("/mvgl/dev/sign-in/", []));

    [Fact]
    public void Map_AMistypedName_DoesNotStart()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            SignInParameters.Map("/mvgl/dev/sign-in", [("/mvgl/dev/sign-in/google/clientid", "id")]));
        Assert.Contains("/mvgl/dev/sign-in/google/clientid", failure.Message);
    }
}
