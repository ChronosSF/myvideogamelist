using Amazon.Runtime;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;

namespace MyVideoGameList.Server.Security;

/// <summary>
/// A deployment's sign-in providers' keys, read from Systems Manager Parameter Store as the API starts, into the
/// configuration keys <see cref="SignInProviderRegistration"/> reads (ADR 0113 §7).
/// </summary>
/// <remarks>
/// <para>
/// <b>Read by the API, not handed to the task by ECS</b>, as the admin parameter is (ADR 0102), because a
/// provider's keys are optional where the admin's id is not. A parameter ECS is told to hand over must exist, or
/// the task does not start; so every environment would need four parameters made before the first deploy that
/// names them, and a CloudFormation check can look for none of them, since a SecureString cannot be a template's
/// parameter. Read here, a path with nothing under it is a deployment that offers no provider, which is what a
/// deployment with no keys must be.
/// </para>
/// <para>
/// <b>Free</b>: standard parameters cost nothing, and SecureString under the account's default key,
/// <c>aws/ssm</c>, costs nothing a month. The key ring is kept the same way (ADR 0043), and the task role reads it
/// with <c>ssm:GetParametersByPath</c> alone; this asks the same of its own path.
/// </para>
/// <para>
/// <b>A path that cannot be read stops the host</b>, with the reason, as a key ring no store holds does: a
/// deployment meant to offer a provider would otherwise start without it. So does a parameter under the path that
/// this does not read, which is a name mistyped. The migration task names no path and reads nothing.
/// </para>
/// </remarks>
public static class SignInParameters
{
    /// <summary>The configuration key naming the path, which the App stack sets and nothing else does.</summary>
    public const string PathKey = "SignIn:ParameterPath";

    /// <summary>
    /// Each parameter under the path, by its name there, and the configuration key it is read into. The Facebook
    /// pair is read now, so that it can be set before the code that uses it ships.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> Keys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["google/client-id"] = $"{SignInProviderRegistration.SectionName}:Google:ClientId",
        ["google/client-secret"] = $"{SignInProviderRegistration.SectionName}:Google:ClientSecret",
        ["facebook/app-id"] = $"{SignInProviderRegistration.SectionName}:Facebook:AppId",
        ["facebook/app-secret"] = $"{SignInProviderRegistration.SectionName}:Facebook:AppSecret",
    };

    /// <summary>How long one request to Systems Manager may take, before the host gives up starting.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>A bound on the pages read: ten parameters a page, and four are read.</summary>
    private const int MaxPages = 5;

    /// <summary>Adds the parameters under the configured path to the configuration, where a path is configured.</summary>
    public static void AddSignInParameters(this IConfigurationManager configuration)
    {
        var path = configuration[PathKey]?.Trim();
        if (string.IsNullOrEmpty(path)) return;

        IReadOnlyList<Parameter> parameters;
        try
        {
            // Region and credentials from the task's own environment, as the key ring's client has them.
            using var client = new AmazonSimpleSystemsManagementClient(new AmazonSimpleSystemsManagementConfig
            {
                Timeout = RequestTimeout,
            });
            parameters = ReadAsync(client, path).GetAwaiter().GetResult();
        }
        catch (AmazonServiceException failure)
        {
            throw new InvalidOperationException(
                $"The sign-in providers' keys under {path} could not be read ({failure.ErrorCode}). The API's task role "
                + "needs ssm:GetParametersByPath on that path (ADR 0113).", failure);
        }

        configuration.AddInMemoryCollection(Map(path, parameters.Select(parameter => (parameter.Name, parameter.Value))));
    }

    private static async Task<IReadOnlyList<Parameter>> ReadAsync(IAmazonSimpleSystemsManagement client, string path)
    {
        var found = new List<Parameter>();
        string? next = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var response = await client.GetParametersByPathAsync(new GetParametersByPathRequest
            {
                Path = path,
                Recursive = true,
                WithDecryption = true,
                NextToken = next,
            });
            found.AddRange(response.Parameters ?? []);
            next = response.NextToken;
            if (string.IsNullOrEmpty(next)) return found;
        }

        throw new InvalidOperationException($"More than {MaxPages} pages of parameters under {path}; only four are read.");
    }

    /// <summary>
    /// The parameters' names under <paramref name="path"/>, turned into the configuration keys they set. A name this
    /// does not read stops the host: it is a key meant for a provider, mistyped, and that provider would quietly be
    /// off.
    /// </summary>
    internal static Dictionary<string, string?> Map(string path, IEnumerable<(string Name, string Value)> parameters)
    {
        var prefix = path.TrimEnd('/') + "/";
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, value) in parameters)
        {
            var relative = name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name;
            if (!Keys.TryGetValue(relative, out var key))
            {
                throw new InvalidOperationException(
                    $"{name} is under {path} but is none of the parameters the API reads there: "
                    + $"{string.Join(", ", Keys.Keys)} (ADR 0113).");
            }

            settings[key] = value;
        }

        return settings;
    }
}
