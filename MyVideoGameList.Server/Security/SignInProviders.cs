using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using MyVideoGameList.Server.Services.Email;

namespace MyVideoGameList.Server.Security;

/// <summary>
/// A provider somebody may sign in with: its id in the API's addresses and the page's buttons, the
/// authentication scheme that talks to it, and the name a person knows it by.
/// </summary>
public sealed record SignInProvider(string Id, string Scheme, string DisplayName)
{
    /// <summary>
    /// Where the provider sends the browser back, under <c>/api/</c> because only <c>/api/*</c> reaches the
    /// API through the edge: the framework's own <c>/signin-google</c> would land on the SSR server (ADR 0113).
    /// </summary>
    public PathString CallbackPath => $"/api/auth/signin-{Id}";
}

/// <summary>The providers this deployment offers: those whose keys it was given, and no others (ADR 0113).</summary>
public sealed class SignInProviders(IReadOnlyList<SignInProvider> on)
{
    public IReadOnlyList<SignInProvider> On { get; } = on;

    public SignInProvider? ById(string id) =>
        On.FirstOrDefault(provider => string.Equals(provider.Id, id, StringComparison.OrdinalIgnoreCase));

    public SignInProvider? ByScheme(string scheme) =>
        On.FirstOrDefault(provider => string.Equals(provider.Scheme, scheme, StringComparison.Ordinal));
}

/// <summary>
/// What a provider's answer says of the address it gave, in claims of our own, so that the decision about an
/// address is made once, over these, whichever provider answered (<c>ExternalSignInRules</c>).
/// </summary>
/// <remarks>
/// Each provider's registration says what its own answer proves, beside the rest of that provider's setup:
/// <see cref="Vouched"/> when it says the address was verified, <see cref="Authoritative"/> when it is also the
/// address's own mail provider, so that its sign-in proves control of the inbox now. See ADR 0113 §2.
/// </remarks>
public static class SignInClaims
{
    /// <summary>The provider says the address was verified, at some point, as its holder's.</summary>
    public const string Vouched = "mvgl:address_vouched";

    /// <summary>
    /// The provider is the address's own mail provider, so a sign-in with it proves control of the address now,
    /// which is what a confirmation link and a reset link prove.
    /// </summary>
    public const string Authoritative = "mvgl:address_authoritative";

    /// <summary>The value both claims carry when present. Absent means no.</summary>
    public const string Yes = "true";

    public static bool Says(ClaimsPrincipal principal, string claim) => principal.FindFirstValue(claim) == Yes;
}

/// <summary>
/// The providers' registration, Google's and Facebook's: the keys, the callback under <c>/api/</c>, the redirect address built from
/// configuration, what each answer proves, and where a failure sends the reader. See ADR 0113.
/// </summary>
public static class SignInProviderRegistration
{
    /// <summary>The configuration section the keys are read from, as the framework's samples name it.</summary>
    public const string SectionName = "Authentication";

    /// <summary>
    /// What a key reads when it is deliberately unset: the word a parameter can hold before the provider's app
    /// exists, as the admin parameter does (ADR 0102).
    /// </summary>
    public const string Unset = "none";

    /// <summary>
    /// How long the provider's answer is kept between its callback and the reader's last step, which for a new
    /// account is choosing a name. Identity's own default is five minutes, which somebody thinking of a name can
    /// outlast; the cookie holds the provider's id for the account and the address, sealed, and nothing else.
    /// </summary>
    internal static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long each call to a provider may take. The framework's default is a minute, which is the edge's
    /// own read timeout: a provider that hung would end as CloudFront's 504, not as our sentence.
    /// </summary>
    internal static readonly TimeSpan BackchannelTimeout = TimeSpan.FromSeconds(10);

    public static readonly SignInProvider Google = new("google", GoogleDefaults.AuthenticationScheme, GoogleDefaults.DisplayName);

    public static readonly SignInProvider Facebook = new("facebook", FacebookDefaults.AuthenticationScheme, FacebookDefaults.DisplayName);

    /// <summary>Google's OpenID Connect userinfo endpoint, as its discovery document names it.</summary>
    internal const string GoogleUserInformationEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";

    /// <summary>
    /// Registers every provider whose pair of keys is configured, and the list of them the page asks for.
    /// A deployment with none starts and offers none; half a pair does not start.
    /// </summary>
    public static IServiceCollection AddSignInProviders(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection(SectionName);
        var on = new List<SignInProvider>();
        var authentication = services.AddAuthentication();

        if (Pair(section, "Google", "ClientId", "ClientSecret") is var (clientId, clientSecret))
        {
            var endpoints = StandInEndpoints(section.GetSection("Google"), environment);
            authentication.AddOAuth<GoogleOptions, GoogleSignInHandler>(
                Google.Scheme, Google.DisplayName, options =>
                {
                    options.ClientId = clientId;
                    options.ClientSecret = clientSecret;
                    // The userinfo endpoint Google documents, in its OpenID Connect reference and its discovery
                    // document, with `email_verified` among its fields. The handler's default, the older
                    // www.googleapis.com/oauth2/v3/userinfo, is named on no Google page (ADR 0113 §2).
                    options.UserInformationEndpoint = GoogleUserInformationEndpoint;
                    endpoints?.ApplyTo(options);
                    ConfigureCommon(options, Google);

                    // The address and the account's id, and nothing about the person: their name and picture
                    // would be `profile`, which the handler asks for by default and the site has no use for.
                    // A username is chosen, never derived (ADR 0027), and an avatar is an address its owner
                    // gives (ADR 0056). `openid` and `email` stay (ADR 0113 §6).
                    options.Scope.Remove("profile");

                    options.Events.OnCreatingTicket = context =>
                    {
                        GoogleAddress.Describe(context.User, context.Identity!);
                        return Task.CompletedTask;
                    };
                });
            on.Add(Google);
        }

        if (Pair(section, "Facebook", "AppId", "AppSecret") is var (appId, appSecret))
        {
            var endpoints = StandInEndpoints(section.GetSection("Facebook"), environment);
            authentication.AddOAuth<FacebookOptions, FacebookSignInHandler>(
                Facebook.Scheme, Facebook.DisplayName, options =>
                {
                    options.AppId = appId;
                    options.AppSecret = appSecret;
                    endpoints?.ApplyTo(options);
                    ConfigureCommon(options, Facebook);

                    // The address, and nothing about the person. `email` is the only permission asked for;
                    // `public_profile` Meta grants whatever is asked. The handler's default fields add the
                    // person's names, which the site has no use for (ADR 0113 §6). The account's id comes back
                    // whatever is asked.
                    options.Fields.Clear();
                    options.Fields.Add("email");

                    options.Events.OnCreatingTicket = context =>
                    {
                        FacebookAddress.Describe(context.Identity!);
                        return Task.CompletedTask;
                    };
                });
            on.Add(Facebook);
        }

        services.AddSingleton(new SignInProviders(on));

        // The cookie that holds a provider's answer until the reader's last step: AddIdentity's, with a longer
        // life, and the flags the session's own cookie has, so that the one carrying somebody's address is no
        // weaker than the one carrying their session.
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.ExternalScheme, options =>
        {
            options.ExpireTimeSpan = PendingLifetime;
            options.SlidingExpiration = false;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });

        return services;
    }

    /// <summary>What every provider shares: the callback, the timeout, and where a failure sends the reader.</summary>
    private static void ConfigureCommon(OAuthOptions options, SignInProvider provider)
    {
        options.CallbackPath = provider.CallbackPath;
        options.BackchannelTimeout = BackchannelTimeout;
        options.SignInScheme = IdentityConstants.ExternalScheme;

        // Nothing is kept of the provider's tokens: the site asks the provider one question, as the reader
        // signs in, and never calls it on their behalf afterwards.
        options.SaveTokens = false;

        // A refusal at the provider, a reader who pressed Cancel there, and a callback that cannot be trusted
        // each end on the page that says so, rather than as the exception the framework throws by default,
        // which would be a 500. Nothing about the reader is in the address: a word for which it was.
        options.Events.OnAccessDenied = context =>
        {
            context.Response.Redirect(ExternalSignInPage.Failed(ExternalSignInFailure.Cancelled));
            context.HandleResponse();
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            context.Response.Redirect(ExternalSignInPage.Failed(ExternalSignInPage.FailureOf(context.Failure)));
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// A provider's two keys, or null for none. A key that is empty, or holds <see cref="Unset"/>, is none; one
    /// half without the other stops the host, as Turnstile's does (ADR 0092): a deployment meant to offer the
    /// provider would otherwise start without it, with a clean log.
    /// </summary>
    private static (string Id, string Secret)? Pair(IConfigurationSection section, string provider, string idKey, string secretKey)
    {
        var id = Value(section, $"{provider}:{idKey}");
        var secret = Value(section, $"{provider}:{secretKey}");
        return (id, secret) switch
        {
            (null, null) => null,
            ({ } both, { } and) => (both, and),
            _ => throw new InvalidOperationException(
                $"{SectionName}:{provider}:{idKey} and {SectionName}:{provider}:{secretKey} are both needed to offer "
                + $"{provider}, and only one is set. Set both, or neither to offer it nobody (ADR 0113)."),
        };
    }

    private static string? Value(IConfigurationSection section, string key) =>
        section[key]?.Trim() is { Length: > 0 } value && !string.Equals(value, Unset, StringComparison.OrdinalIgnoreCase)
            ? value
            : null;

    /// <summary>
    /// The provider's three addresses, moved to a stand-in on this machine, for the browser smoke test: in
    /// Development only, and only to a loopback address, as Turnstile's siteverify is (ADR 0092 §5). Anywhere
    /// else a configured address stops the host, because it would send the reader's sign-in somewhere that is
    /// not the provider.
    /// </summary>
    private static StandIn? StandInEndpoints(IConfigurationSection section, IHostEnvironment environment)
    {
        string?[] configured = [section["AuthorizationEndpoint"], section["TokenEndpoint"], section["UserInformationEndpoint"]];
        if (configured.All(string.IsNullOrWhiteSpace)) return null;

        var addresses = configured
            .Select(value => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsLoopback ? uri : null)
            .ToList();

        if (!environment.IsDevelopment() || addresses.Any(address => address is null))
        {
            throw new InvalidOperationException(
                $"{section.Path}'s AuthorizationEndpoint, TokenEndpoint and UserInformationEndpoint exist for the "
                + "browser smoke test's stand-in: all three, on a loopback address, in Development only (ADR 0113).");
        }

        return new StandIn(addresses[0]!, addresses[1]!, addresses[2]!);
    }

    private sealed record StandIn(Uri Authorization, Uri Token, Uri UserInformation)
    {
        public void ApplyTo(OAuthOptions options)
        {
            options.AuthorizationEndpoint = Authorization.ToString();
            options.TokenEndpoint = Token.ToString();
            options.UserInformationEndpoint = UserInformation.ToString();
        }
    }
}

/// <summary>
/// What Google's answer proves of its address (ADR 0113 §2), from the fields of its userinfo endpoint.
/// </summary>
/// <remarks>
/// <para>
/// <c>email_verified</c> says Google verified the address once, when the account was made or the address
/// added. Google's own guide to its ID tokens says when it is more than that: for a <c>@gmail.com</c> address,
/// and for a Google Workspace account, which carries <c>hd</c>, Google is the address's mail provider and
/// "the user is known to be the legitimate account owner". For any other address it says ownership "may have
/// since changed". So the first is <see cref="SignInClaims.Vouched"/>, the second
/// <see cref="SignInClaims.Authoritative"/> as well.
/// </para>
/// <para>
/// Read from the JSON, not mapped through the handler's claim actions, which carry a value by its text and say
/// nothing of a field that was absent or false.
/// </para>
/// </remarks>
internal static class GoogleAddress
{
    private const string GmailSuffix = "@gmail.com";

    public static void Describe(JsonElement user, ClaimsIdentity identity)
    {
        var address = identity.FindFirst(ClaimTypes.Email)?.Value;
        if (address is null || !IsTrue(user, "email_verified")) return;

        identity.AddClaim(new Claim(SignInClaims.Vouched, SignInClaims.Yes));

        var workspace = user.TryGetProperty("hd", out var hd) && hd.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(hd.GetString());
        if (workspace || address.EndsWith(GmailSuffix, StringComparison.OrdinalIgnoreCase))
            identity.AddClaim(new Claim(SignInClaims.Authoritative, SignInClaims.Yes));
    }

    /// <summary>A JSON <c>true</c>, or the string <c>"true"</c>, which is how Google's older endpoints wrote it.</summary>
    private static bool IsTrue(JsonElement user, string field) =>
        user.TryGetProperty(field, out var value)
        && (value.ValueKind == JsonValueKind.True
            || (value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// What Facebook's answer proves of its address (ADR 0113 §2): that Meta holds it as the person's primary
/// address, and no more.
/// </summary>
/// <remarks>
/// Meta's Graph API reference says the <c>email</c> field "will not be returned if no valid email address is
/// available", and promises nothing about its having been confirmed; the field that said so, <c>verified</c>, is
/// deprecated. So an address Facebook gives is <see cref="SignInClaims.Vouched"/>, which makes a new account or
/// asks an existing one's password, and never <see cref="SignInClaims.Authoritative"/>: Facebook is nobody's mail
/// provider. What stops an address that is not its holder's from keeping an account is the reset, which takes
/// every provider off (§5).
/// </remarks>
internal static class FacebookAddress
{
    public static void Describe(ClaimsIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(identity.FindFirst(ClaimTypes.Email)?.Value))
            identity.AddClaim(new Claim(SignInClaims.Vouched, SignInClaims.Yes));
    }
}

/// <summary>
/// The redirect address a provider is given and sent back to, built from the site's configured origin rather
/// than from the request.
/// </summary>
/// <remarks>
/// <para>
/// The framework builds it from the request's scheme and host (<c>AuthenticationHandler.BuildRedirectUri</c>,
/// not virtual). Behind the edge that happens to be right, since CloudFront forwards the viewer's <c>Host</c> to
/// <c>/api/*</c> and the balancer's <c>X-Forwarded-Proto</c> is honoured. On a developer machine it is not:
/// the dev server forwards <c>/api</c> to the API over plain HTTP, so the address would start
/// <c>http://localhost:58546</c>, which is neither what the browser is on nor what anybody registered.
/// </para>
/// <para>
/// So it is the origin an email's links lead to, <c>Email:SiteUrl</c> (<see cref="EmailLinks"/>), which every
/// deployment already states, which is never taken from a request's host (ADR 0089 §2), and which the browser
/// harnesses set to the origin they open. The two overrides below put it in place of the request's in the two
/// places the framework uses one: the address the reader is sent to, and the code's exchange, which the
/// provider refuses unless the two are the same.
/// </para>
/// </remarks>
internal static class SignInRedirect
{
    public static string For(EmailLinks site, PathString callbackPath) =>
        site.Site.GetLeftPart(UriPartial.Authority) + callbackPath;
}

/// <summary>Google's handler, sending Google the site's own redirect address (<see cref="SignInRedirect"/>).</summary>
internal sealed class GoogleSignInHandler(
    IOptionsMonitor<GoogleOptions> options, ILoggerFactory logger, UrlEncoder encoder, EmailLinks site)
    : GoogleHandler(options, logger, encoder)
{
    protected override string BuildChallengeUrl(AuthenticationProperties properties, string redirectUri) =>
        base.BuildChallengeUrl(properties, SignInRedirect.For(site, Options.CallbackPath));

    protected override Task<OAuthTokenResponse> ExchangeCodeAsync(OAuthCodeExchangeContext context) =>
        base.ExchangeCodeAsync(new OAuthCodeExchangeContext(
            context.Properties, context.Code, SignInRedirect.For(site, Options.CallbackPath)));
}

/// <summary>Facebook's handler, sending Meta the site's own redirect address (<see cref="SignInRedirect"/>).</summary>
internal sealed class FacebookSignInHandler(
    IOptionsMonitor<FacebookOptions> options, ILoggerFactory logger, UrlEncoder encoder, EmailLinks site)
    : FacebookHandler(options, logger, encoder)
{
    protected override string BuildChallengeUrl(AuthenticationProperties properties, string redirectUri) =>
        base.BuildChallengeUrl(properties, SignInRedirect.For(site, Options.CallbackPath));

    protected override Task<OAuthTokenResponse> ExchangeCodeAsync(OAuthCodeExchangeContext context) =>
        base.ExchangeCodeAsync(new OAuthCodeExchangeContext(
            context.Properties, context.Code, SignInRedirect.For(site, Options.CallbackPath)));
}

/// <summary>Why a sign-in through a provider ended without one, as the page names it.</summary>
public enum ExternalSignInFailure
{
    /// <summary>The reader said no at the provider, or closed its page.</summary>
    Cancelled,

    /// <summary>The provider could not be reached, or did not answer in time.</summary>
    Unavailable,

    /// <summary>
    /// The callback could not be trusted or finished: its state was not this browser's, it came too late, or
    /// the provider refused the exchange. Starting again is the answer to every one.
    /// </summary>
    Failed,

    /// <summary>The provider's answer was kept too long, or this browser holds none.</summary>
    Expired,

    /// <summary>The provider is not offered here.</summary>
    NotOffered,
}

/// <summary>
/// The page that finishes a sign-in through a provider, <c>/continue-sign-in</c>, and the address of each of its
/// failures. The word goes after the <c>#</c>, as a confirmation's token does (ADR 0089 §2): the edge and every
/// log see the bare path, and the page reads it once it has hydrated.
/// </summary>
public static class ExternalSignInPage
{
    public const string Path = "/continue-sign-in";

    public static string Failed(ExternalSignInFailure failure) =>
        $"{Path}#error={JsonNamingPolicy.KebabCaseLower.ConvertName(failure.ToString())}";

    /// <summary>
    /// Which failure a remote failure was. A provider that did not answer is an <see cref="HttpRequestException"/>
    /// or a timeout, somewhere in the chain the framework wrapped it in; the reader can try again later. Anything
    /// else is the protocol refusing, and the reader starts again.
    /// </summary>
    internal static ExternalSignInFailure FailureOf(Exception? failure)
    {
        for (var cause = failure; cause is not null; cause = cause.InnerException)
        {
            if (cause is HttpRequestException or TaskCanceledException or TimeoutException)
                return ExternalSignInFailure.Unavailable;
        }

        return ExternalSignInFailure.Failed;
    }
}
