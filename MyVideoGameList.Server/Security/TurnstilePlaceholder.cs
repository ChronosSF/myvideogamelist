namespace MyVideoGameList.Server.Security;

/// <summary>
/// What an environment's Turnstile pair holds before its owner has set the widget's, stated once
/// for the API and the CDK app together (ADR 0092).
/// </summary>
/// <remarks>
/// The Data stack made the secret <c>mvgl/&lt;env&gt;/turnstile</c> before anybody had a pair to put in it, with
/// <see cref="SiteKey"/> beside a generated secret key. The App stack now hands the API two parameters set by
/// hand (ADR 0121), and an environment that copied its secret to them unset copied this too. The API
/// reads that as no keys at all (<c>TurnstileRegistration</c>): otherwise it would hand the page
/// a site key Cloudflare has never heard of and ask Cloudflare with a secret nobody was given. The CDK
/// app compiles this file too (<c>infra/src/Infra/Infra.csproj</c>), so what the stack writes and what
/// the API recognises cannot drift apart. Like <c>SessionLimits.cs</c>, it may use nothing past the base
/// class library.
/// </remarks>
public static class TurnstilePlaceholder
{
    /// <summary>The site key of a pair nobody has set.</summary>
    public const string SiteKey = "set-me";
}
