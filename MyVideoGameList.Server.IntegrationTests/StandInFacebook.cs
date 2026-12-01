using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.WebUtilities;

namespace MyVideoGameList.Server.IntegrationTests;

/// <summary>
/// Facebook's two back-channel endpoints, as far as the test host has them (ADR 0113 §10): the Graph API's token
/// exchange and <c>/me</c>, answered from people a test registers, each under the code Meta would hand the browser
/// for them. The rest is the framework's own Facebook handler, as <see cref="StandInGoogle"/> leaves Google's.
/// </summary>
/// <remarks>
/// Checked as Meta checks them: the app's keys and the redirect address at the exchange, and at <c>/me</c> the
/// token and its <c>appsecret_proof</c>, the HMAC of the token under the app secret. It answers only the fields
/// asked for, so a handler that asked for names would be seen asking.
/// </remarks>
public sealed class StandInFacebook : HttpMessageHandler
{
    public const string AppId = "integration-facebook-app";
    public const string AppSecret = "integration-facebook-secret";

    /// <summary>A person with a Facebook account: Meta's id for them in this app, and the address it gives, if any.</summary>
    public sealed record Person(string Id, string? Email);

    private static int people;

    private readonly ConcurrentDictionary<string, Person> byCode = new();

    private readonly ConcurrentQueue<string> fieldsAsked = new();

    /// <summary>Every <c>fields</c> the handler asked <c>/me</c> for, in order.</summary>
    public IReadOnlyList<string> FieldsAsked => fieldsAsked.ToArray();

    /// <summary>A person nobody else in this run is, and the code Meta would send their browser back with.</summary>
    public (Person Person, string Code) Register(string? email)
    {
        var person = new Person($"{Interlocked.Increment(ref people)}{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}", email);
        return (person, CodeFor(person));
    }

    public string CodeFor(Person person)
    {
        var code = $"fb-code-{Guid.NewGuid():N}";
        byCode[code] = person;
        return code;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;

        if (request.Method == HttpMethod.Post && uri.GetLeftPart(UriPartial.Path) == FacebookDefaults.TokenEndpoint)
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (form["client_id"] != AppId
                || form["client_secret"] != AppSecret
                || !form["redirect_uri"].ToString().EndsWith("/api/auth/signin-facebook", StringComparison.Ordinal)
                || string.IsNullOrEmpty(form["code_verifier"])
                || !byCode.ContainsKey(form["code"].ToString()))
            {
                return Json(HttpStatusCode.BadRequest, new { error = new { message = "Invalid verification code format.", type = "OAuthException", code = 100 } });
            }

            return Json(HttpStatusCode.OK, new { access_token = $"fb-token-{form["code"]}", token_type = "bearer", expires_in = 5183944 });
        }

        if (request.Method == HttpMethod.Get && uri.GetLeftPart(UriPartial.Path) == FacebookDefaults.UserInformationEndpoint)
        {
            var query = QueryHelpers.ParseQuery(uri.Query);
            var token = query["access_token"].ToString();
            var proof = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.ASCII.GetBytes(AppSecret), Encoding.ASCII.GetBytes(token)));

            if (!token.StartsWith("fb-token-", StringComparison.Ordinal)
                || query["appsecret_proof"] != proof
                || !byCode.TryGetValue(token["fb-token-".Length..], out var person))
            {
                return Json(HttpStatusCode.BadRequest, new { error = new { message = "Invalid OAuth access token.", type = "OAuthException", code = 190 } });
            }

            var fields = query["fields"].ToString();
            fieldsAsked.Enqueue(fields);

            var me = new Dictionary<string, object> { ["id"] = person.Id };
            if (person.Email is not null && fields.Split(',').Contains("email")) me["email"] = person.Email;
            if (fields.Split(',').Contains("name")) me["name"] = "Somebody's Name";
            return Json(HttpStatusCode.OK, me);
        }

        throw new InvalidOperationException($"The stand-in for Facebook was asked {request.Method} {uri}, which it does not answer.");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
}
