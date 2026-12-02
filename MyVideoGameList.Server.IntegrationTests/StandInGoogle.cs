using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using MyVideoGameList.Server.Security;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// Google's two back-channel endpoints, as far as the test host has them (ADR 0113 §9): the token exchange and
/// the userinfo request, answered from people a test registers, each under the code Google would hand the
/// browser for them.
/// </summary>
/// <remarks>
/// <para>
/// Everything else is the application's own: the framework's Google handler, its state, PKCE and correlation
/// cookie, and every decision after it. The browser half of Google, the consent page, is the test itself, which
/// reads the state from the challenge's redirect and comes back to the callback with a code, as Google sends a
/// browser back.
/// </para>
/// <para>
/// The exchange is checked as Google checks it: the client's keys, the redirect address the challenge sent, and a
/// code verifier. A wrong one is refused, as Google would refuse it.
/// </para>
/// </remarks>
public sealed class StandInGoogle : HttpMessageHandler
{
    public const string ClientId = "integration-google-client";
    public const string ClientSecret = "integration-google-secret";

    /// <summary>The code that Google refuses to exchange, as it refuses one that is spent or forged.</summary>
    public const string RefusedCode = "integration-refused";

    /// <summary>The code whose exchange never arrives, as when Google cannot be reached.</summary>
    public const string UnreachableCode = "integration-unreachable";

    /// <summary>A person with a Google account, as Google's userinfo describes them.</summary>
    /// <param name="Sub">Google's id for the account, which never changes.</param>
    /// <param name="EmailVerified">The JSON value of <c>email_verified</c>: true, false, or the string "true".</param>
    /// <param name="Hd">The Google Workspace domain, for a Workspace account.</param>
    public sealed record Person(string Sub, string Email, object EmailVerified, string? Hd = null);

    private static int people;

    private readonly ConcurrentDictionary<string, Person> byCode = new();

    private readonly ConcurrentQueue<string> redirectsExchanged = new();

    /// <summary>Every redirect address a code was exchanged with, in order.</summary>
    public IReadOnlyList<string> RedirectsExchanged => redirectsExchanged.ToArray();

    /// <summary>
    /// A person nobody else in this run is, at <paramref name="email"/>, and the code Google would send their
    /// browser back with. Their <c>sub</c> is new unless given.
    /// </summary>
    public (Person Person, string Code) Register(string email, object? emailVerified = null, string? hd = null, string? sub = null)
    {
        var person = new Person(sub ?? $"google-{Interlocked.Increment(ref people)}-{Guid.NewGuid():N}", email, emailVerified ?? true, hd);
        return (person, CodeFor(person));
    }

    /// <summary>Another code for the same person, as a second sign-in would get.</summary>
    public string CodeFor(Person person)
    {
        var code = $"code-{Guid.NewGuid():N}";
        byCode[code] = person;
        return code;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!.ToString();

        if (request.Method == HttpMethod.Post && uri == "https://oauth2.googleapis.com/token")
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            var code = form["code"].ToString();

            if (code == UnreachableCode) throw new HttpRequestException("The stand-in for Google is unreachable.");

            redirectsExchanged.Enqueue(form["redirect_uri"].ToString());

            if (code == RefusedCode
                || form["client_id"] != ClientId
                || form["client_secret"] != ClientSecret
                || form["grant_type"] != "authorization_code"
                || string.IsNullOrEmpty(form["code_verifier"])
                || !byCode.ContainsKey(code))
            {
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant", error_description = "Bad Request" });
            }

            return Json(HttpStatusCode.OK, new { access_token = $"token-{code}", token_type = "Bearer", expires_in = 3599, scope = "openid email" });
        }

        if (request.Method == HttpMethod.Get && uri == SignInProviderRegistration.GoogleUserInformationEndpoint)
        {
            var token = request.Headers.Authorization?.Parameter ?? "";
            if (!token.StartsWith("token-", StringComparison.Ordinal) || !byCode.TryGetValue(token["token-".Length..], out var person))
                return Json(HttpStatusCode.Unauthorized, new { error = "invalid_token" });

            var user = new Dictionary<string, object> { ["sub"] = person.Sub, ["email"] = person.Email, ["email_verified"] = person.EmailVerified };
            if (person.Hd is not null) user["hd"] = person.Hd;
            return Json(HttpStatusCode.OK, user);
        }

        throw new InvalidOperationException($"The stand-in for Google was asked {request.Method} {uri}, which it does not answer.");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
}
