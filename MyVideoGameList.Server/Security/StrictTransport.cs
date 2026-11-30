namespace MyVideoGameList.Server.Security;

/// <summary>
/// The site's one HSTS policy: what the API sends on its answers, and what the edge sends on every other
/// response, the documents' included (ADR 0033, ADR 0112).
/// </summary>
/// <remarks>
/// <para>
/// One host, one policy: a page and the API it calls answer under the same name, so the two halves
/// send the same header, whichever of them a browser reads it from. <c>Program.cs</c> hands these to
/// <c>AddHsts</c>; the CDK app compiles this file too (<c>infra/src/Infra/Infra.csproj</c>) and hands them
/// to the distribution's response headers policy and the holding page's. Like <c>SessionLimits.cs</c>, it
/// may use nothing past the base class library.
/// </para>
/// <para>
/// A browser remembers the policy, so a change here outlives the deploy that makes it; ADR 0112 says
/// what each value commits the domain to, and ADR 0066 §6 what the apex's <c>includeSubDomains</c> binds.
/// </para>
/// </remarks>
public static class StrictTransport
{
    /// <summary>A year, which the holding page at the apex has sent since it was deployed.</summary>
    public const int MaxAgeDays = 365;

    /// <summary>
    /// Every name under the host as well. At production's apex that is <c>www.</c>, <c>dev.</c> and any
    /// name added later, as it already is from the holding page.
    /// </summary>
    public const bool IncludeSubDomains = true;

    /// <summary>
    /// Off. Asking to be on the browsers' preload list is slow and awkward to undo, and is the domain
    /// owner's decision rather than a default in a source file (ADR 0033).
    /// </summary>
    public const bool Preload = false;

    /// <summary><see cref="MaxAgeDays"/> as a span, as <c>HstsOptions</c> takes it.</summary>
    public static TimeSpan MaxAge => TimeSpan.FromDays(MaxAgeDays);
}
