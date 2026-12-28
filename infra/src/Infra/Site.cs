namespace Infra;

/// <summary>
/// Every name the stacks agree on, derived from the one context value that distinguishes an
/// environment. <c>prod</c> is a second value and a second account, not a second code base (ADR 0044,
/// 0103).
/// </summary>
public sealed record Site(string Env)
{
    /// <summary>The registered domain, whose zone lives in the production account (ADR 0044).</summary>
    public const string Domain = "myvideogamelist.net";

    /// <summary>Production's <c>env</c>: the one environment that answers at the domain itself.</summary>
    public const string Production = "prod";

    public bool IsProduction => Env == Production;

    /// <summary>The resource-name prefix: <c>mvgl-dev</c>.</summary>
    public string Prefix => $"mvgl-{Env}";

    /// <summary>The stack-name prefix: <c>Mvgl-dev-Data</c>.</summary>
    public string StackName(string part) => $"Mvgl-{Env}-{part}";

    /// <summary>
    /// The public hostname, and the name of the environment's hosted zone: <c>dev.myvideogamelist.net</c>,
    /// whose zone is delegated from the domain's, and for production the domain itself - the apex is
    /// the canonical host and <c>www</c> only redirects to it (ADR 0066).
    /// </summary>
    public string Host => IsProduction ? Domain : $"{Env}.{Domain}";

    /// <summary>
    /// The other names the distribution answers by, each of which only redirects to <see cref="Host"/>:
    /// <c>www</c> for production, and none for any other environment (ADR 0066 §2, 0103). The edge's
    /// certificate covers them, the zone points them at the distribution, and the viewer-request
    /// function sends a request for one to the same path on the host.
    /// </summary>
    public string[] RedirectedHosts => IsProduction ? [$"www.{Domain}"] : [];

    /// <summary>
    /// Whether a crawler may index the site: production's alone (ADR 0036). The SSR server is given
    /// <c>SITE_INDEXABLE=true</c> for it, and every other environment says <c>noindex, nofollow</c> on
    /// every response.
    /// </summary>
    public bool Indexable => IsProduction;

    /// <summary>
    /// Whether the challenge on game pages lets a search engine's crawler by on its name alone, as well as one
    /// AWS WAF has verified (ADR 0120). Never production's, where a crawler that lied would be let by too. Any
    /// other environment's while the verification is on trial, so that a real one it fails to know is still told
    /// <c>noindex</c>, and is counted.
    /// </summary>
    public bool TrustsCrawlerNames => !IsProduction;

    /// <summary>The Cloud Map private namespace the SSR server found the API through before ADR 0121, which goes too.</summary>
    public string InternalDomain => $"{Prefix}.internal";

    /// <summary>The Parameter Store path the Data Protection key ring lives under (ADR 0043).</summary>
    public string DataProtectionPath => $"/mvgl/{Env}/data-protection";

    /// <summary>
    /// The Parameter Store path the sign-in providers' keys live under, as SecureString parameters set by hand
    /// (ADR 0113): <c>google/client-id</c> and <c>google/client-secret</c> beneath it. The API reads it as it
    /// starts, and a path with nothing under it offers no provider, so nothing has to exist before a deploy.
    /// </summary>
    public string SignInParameterPath => $"/mvgl/{Env}/sign-in";

    /// <summary>The ECS cluster the service runs in.</summary>
    public string ClusterName => Prefix;

    /// <summary>The database instance's identifier, which is also what its metrics are named by.</summary>
    public string DatabaseIdentifier => $"{Prefix}-db";

    /// <summary>
    /// How many days of automated backups RDS keeps of the database, which is how far back it can be
    /// put: fourteen for production, seven for any other environment (ADR 0107). Damage has to be
    /// noticed inside that window to be undone.
    /// </summary>
    public int BackupRetentionDays => IsProduction ? 14 : 7;

    public string DbSecretName => $"mvgl/{Env}/db";

    /// <summary>
    /// The Parameter Store path of IGDB's keys, two SecureString parameters set by hand, <c>client-id</c> and
    /// <c>client-secret</c> (ADR 0121). Both have to be there before the application stack deploys.
    /// </summary>
    public string IgdbParameterPath => $"/mvgl/{Env}/igdb";

    /// <summary>
    /// The path of the pair of keys this environment's Turnstile widget has, <c>site-key</c> and
    /// <c>secret-key</c>, the same way (ADR 0092, 0121).
    /// </summary>
    public string TurnstileParameterPath => $"/mvgl/{Env}/turnstile";

    /// <summary>Where the two pairs were before ADR 0121, for dev until the old release's leftovers go.</summary>
    public string IgdbSecretName => $"mvgl/{Env}/igdb";

    public string TurnstileSecretName => $"mvgl/{Env}/turnstile";

    /// <summary>
    /// The only GitHub Actions identity allowed to assume the deploy role: a job in this repository
    /// that declares this environment. Matched with StringEquals, never a wildcard (ADR 0044).
    /// </summary>
    public string GitHubSubject => $"repo:ChronosSF/myvideogamelist:environment:{Env}";

    public string LogGroup(string part) => $"/mvgl/{Env}/{part}";

    /// <summary>The origin-verify header's secret, which goes with those two (ADR 0046, 0121).</summary>
    public string OriginVerifySecretName => $"mvgl/{Env}/origin-verify";

    /// <summary>
    /// Whether the site is behind HTTP basic auth at the edge (ADR 0046). Dev's comes off while it is open
    /// to its testers (ADR 0101), and this line is the whole of that: deployed with it, the distribution
    /// asks nobody for the pair; changed back and deployed, it asks again. The App stack says which it was
    /// deployed with in its <c>BasicAuth</c> output, which is what every check of the site reads.
    /// Production is behind it from its first deploy, and opening it is the launch (ADR 0103).
    /// </summary>
    public bool BehindBasicAuth => Env != "dev";

    /// <summary>
    /// The CloudFront function on the viewer request, which is also the name of its metrics, the
    /// <c>FunctionName</c> dimension, in <c>us-east-1</c>.
    /// </summary>
    public string ViewerRequestFunctionName => $"{Prefix}-viewer-request";

    /// <summary>
    /// Whether the viewer-request function has a job, and so is on every behaviour: the door, or a name
    /// that only redirects (ADR 0101, 0103). Where it has neither it is made and no behaviour names it,
    /// so it runs for nobody, and no alarm watches it (ADR 0110).
    /// </summary>
    public bool ViewerRequestRuns => BehindBasicAuth || RedirectedHosts.Length > 0;

    /// <summary>
    /// The web ACL on the distribution, which is also the name of its metrics, the <c>WebACL</c>
    /// dimension, in <c>us-east-1</c> (ADR 0098).
    /// </summary>
    public string WebAclName => $"{Prefix}-edge";

    /// <summary>Where the web ACL logs what it refused. AWS WAF takes only a name beginning <c>aws-waf-logs-</c>.</summary>
    public string WebAclLogGroup => $"aws-waf-logs-{WebAclName}";

    /// <summary>
    /// The topic every alarm of the environment is sent to, which the Alerts stack keeps and the
    /// alarms name rather than reference, so that no App deploy waits on it (ADR 0080).
    /// </summary>
    public string AlertsTopicName => $"{Prefix}-alerts";

    /// <summary>
    /// The Parameter Store parameter holding the address the alarms are emailed to. Set by hand in
    /// the environment's account and read at deploy time: the repository is public (ADR 0080).
    /// </summary>
    public string AlarmEmailParameter => $"/mvgl/{Env}/alarm-email";

    /// <summary>
    /// The Parameter Store parameter holding the id of the account that is the environment's admin
    /// (ADR 0042, 0102). Set by hand, since an account has an id only once somebody has signed up for
    /// it and the repository is public, and read by the API's task as it starts. Until there is such
    /// an account it holds <see cref="NoAdmin"/>.
    /// </summary>
    public string AdminAccountIdParameter => $"/mvgl/{Env}/admin-account-id";

    /// <summary>What the parameter holds while nobody is the admin: a word no account id can be.</summary>
    public const string NoAdmin = "none";

    /// <summary>The namespace of the metrics the API's log feeds.</summary>
    public string MetricNamespace => $"MVGL/{Env}";

    /// <summary>
    /// The production account: the domain's zone, the SES identity, and production access (ADR 0044,
    /// 0088).
    /// </summary>
    /// <remarks>
    /// Named here, with <see cref="DevAccount"/>, because a role in one account trusts a role in the
    /// other, and each side has to say which. An account id grants nothing by itself, and
    /// <c>cdk.context.json</c> has named both since the first lookups, in its keys.
    /// </remarks>
    public const string ProductionAccount = "381466680659";

    /// <summary>The dev environment's account.</summary>
    public const string DevAccount = "334393515036";

    /// <summary>The environment's account.</summary>
    public string Account => IsProduction ? ProductionAccount : Env == "dev" ? DevAccount
        : throw new InvalidOperationException($"No account is known for env={Env}.");

    /// <summary>
    /// The Region the domain is verified in with SES, where production access was granted (#418).
    /// </summary>
    /// <remarks>
    /// Named rather than taken from the deploying profile, as no other Region here is but
    /// CloudFront's: an SES identity and its production access belong to one Region, so the stack
    /// that grants sending on it, and every API that sends, have to name that one, whatever Region a
    /// profile defaults to (ADR 0088).
    /// </remarks>
    public const string EmailRegion = "eu-central-1";

    /// <summary>
    /// The address every email is from, and the only one the production account's email role lets
    /// another account send from: the API's own constant, compiled into this app, so the role and the
    /// API's default <c>Email:From</c> cannot drift (ADR 0088).
    /// </summary>
    public const string EmailFromAddress = MyVideoGameList.Server.Services.Email.EmailIdentity.FromAddress;

    /// <summary>
    /// The SES configuration set every email is sent under, which the production account's email stack
    /// makes: the API's own constant, which every send names (ADR 0091).
    /// </summary>
    public const string EmailConfigurationSet = MyVideoGameList.Server.Services.Email.EmailIdentity.ConfigurationSet;

    /// <summary>
    /// The API task's role, by name rather than CloudFormation's generated one, because the
    /// production account's email role trusts it by its ARN, and a park and a resume make it anew.
    /// </summary>
    public string ApiTaskRoleName => $"{Prefix}-api-task";

    /// <summary>
    /// The role in the production account that this environment's API sends email as, through
    /// production's SES (ADR 0088). Production's own API will send as its task role, with no such role.
    /// </summary>
    public string EmailRoleName => $"{Prefix}-email";

    /// <summary>The ARN of <see cref="EmailRoleName"/>, which is always in the production account.</summary>
    public string EmailRoleArn => $"arn:aws:iam::{ProductionAccount}:role/{EmailRoleName}";
}
