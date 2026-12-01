using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using MyVideoGameList.Server.Security;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// Discord's two back-channel endpoints, as far as the test host has them (ADR 0114): the token exchange and
/// <c>/users/@me</c>, at API v10, answered from people a test registers, each under the code Discord would hand the
/// browser for them. The rest is the framework's own OAuth handler, as <see cref="StandInGoogle"/> leaves Google's.
/// </summary>
/// <remarks>
/// Checked as Discord checks them: the client's keys and the redirect address at the exchange, form-encoded, and a
/// bearer token at <c>/users/@me</c>. Each request's User-Agent is kept, since Discord asks for one of its own
/// format and may block a client without it.
/// </remarks>
public sealed class StandInDiscord : HttpMessageHandler
{
    public const string ClientId = "integration-discord-client";
    public const string ClientSecret = "integration-discord-secret";

    /// <summary>A person with a Discord account, as <c>/users/@me</c> describes them.</summary>
    /// <param name="Id">Discord's snowflake for the account.</param>
    /// <param name="Email">The address, or null for an account with none.</param>
    /// <param name="Verified">Whether Discord verified the address.</param>
    public sealed record Person(string Id, string? Email, bool Verified);

    private static long people = 1_100_000_000_000_000_000;

    private readonly ConcurrentDictionary<string, Person> byCode = new();

    private readonly ConcurrentQueue<string> userAgents = new();

    /// <summary>The User-Agent of every request that reached Discord, in order.</summary>
    public IReadOnlyList<string> UserAgents => userAgents.ToArray();

    public (Person Person, string Code) Register(string? email, bool verified = true)
    {
        var person = new Person(Interlocked.Increment(ref people).ToString(System.Globalization.CultureInfo.InvariantCulture), email, verified);
        return (person, CodeFor(person));
    }

    public string CodeFor(Person person)
    {
        var code = $"dc-code-{Guid.NewGuid():N}";
        byCode[code] = person;
        return code;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        userAgents.Enqueue(request.Headers.UserAgent.ToString());
        var uri = request.RequestUri!.ToString();

        if (request.Method == HttpMethod.Post && uri == SignInProviderRegistration.DiscordTokenEndpoint)
        {
            if (request.Content?.Headers.ContentType?.MediaType != "application/x-www-form-urlencoded")
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_request" });

            var form = QueryHelpers.ParseQuery(await request.Content.ReadAsStringAsync(cancellationToken));
            if (form["client_id"] != ClientId
                || form["client_secret"] != ClientSecret
                || form["grant_type"] != "authorization_code"
                || form["redirect_uri"] != "https://localhost:58546/api/auth/signin-discord"
                || !byCode.ContainsKey(form["code"].ToString()))
            {
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant", error_description = "Invalid \"code\" in request." });
            }

            return Json(HttpStatusCode.OK, new
            {
                access_token = $"dc-token-{form["code"]}",
                token_type = "Bearer",
                expires_in = 604800,
                refresh_token = "dc-refresh-never-kept",
                scope = "identify email",
            });
        }

        if (request.Method == HttpMethod.Get && uri == SignInProviderRegistration.DiscordUserInformationEndpoint)
        {
            var token = request.Headers.Authorization?.Parameter ?? "";
            if (!token.StartsWith("dc-token-", StringComparison.Ordinal) || !byCode.TryGetValue(token["dc-token-".Length..], out var person))
                return Json(HttpStatusCode.Unauthorized, new { message = "401: Unauthorized", code = 0 });

            var me = new Dictionary<string, object?>
            {
                ["id"] = person.Id,
                ["username"] = "somebody",
                ["global_name"] = "Somebody",
                ["avatar"] = null,
            };
            if (person.Email is not null)
            {
                me["email"] = person.Email;
                me["verified"] = person.Verified;
            }
            else
            {
                me["email"] = null;
                me["verified"] = false;
            }

            return Json(HttpStatusCode.OK, me);
        }

        throw new InvalidOperationException($"The stand-in for Discord was asked {request.Method} {uri}, which it does not answer.");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
}
