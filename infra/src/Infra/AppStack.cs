using System.Globalization;
using Amazon.CDK;
using Amazon.CDK.AWS.CertificateManager;
using Amazon.CDK.AWS.EC2;
using Amazon.CDK.AWS.ECS;
using Amazon.CDK.AWS.ElasticLoadBalancingV2;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.Route53;
using Amazon.CDK.AWS.Route53.Targets;
using Amazon.CDK.AWS.SSM;
using Constructs;

namespace Infra;

/// <summary>
/// The disposable stack: the balancer, the one service that runs both processes, their log groups, the
/// distribution in front of the balancer, the DNS alias, and the alarms on all of it (ADR 0080). Destroying it is
/// the pause lever that matters, because the balancer is most of what an idle environment pays for (ADR 0044,
/// 0121). The distribution
/// lives here because its origin is the balancer this stack creates and destroys, which is also why
/// a park and a resume take several minutes longer than they did before it (ADR 0046).
/// </summary>
public sealed class AppStack : Stack
{
    private const string Production = "Production";

    /// <summary>The one service, and the family of its task definitions, which the scripts and the workflow name.</summary>
    internal const string ServiceName = "web";

    private const string ApiContainer = "api";
    private const string SsrContainer = "ssr";
    private const int ApiPort = 8080;
    private const int SsrPort = 3000;
    private const int ContainerMemoryMiB = 512;

    /// <summary>What the images are built for, here and in the migration task, which runs the API's (ADR 0121).</summary>
    internal static RuntimePlatform Arm { get; } = new()
    {
        CpuArchitecture = CpuArchitecture.ARM64,
        OperatingSystemFamily = OperatingSystemFamily.LINUX,
    };

    /// <summary>
    /// How long the balancer keeps an idle connection to a target open. The SSR server is given it as
    /// <c>BALANCER_IDLE_TIMEOUT_SECONDS</c> and keeps its own idle connections longer, so that the
    /// balancer never sends a request down one the server is closing, which the viewer gets as a 502.
    /// The server refuses to start without it (ADR 0093).
    /// </summary>
    private const int BalancerIdleTimeoutSeconds = 60;

    /// <summary>
    /// The distribution, whose id the edge's alarms in <c>us-east-1</c> read, as a weak cross-region
    /// reference: a resume makes a new one with a new id (ADR 0110).
    /// </summary>
    public Amazon.CDK.AWS.CloudFront.IDistribution Distribution { get; }

    public AppStack(Construct scope, string id, IStackProps props, Site site, IHostedZone zone, DataStack data,
        ICertificate edgeCertificate, string webAclArn, string imageTag)
        : base(scope, id, props)
    {
        var balancerSubnets = data.Vpc.SelectSubnets(new SubnetSelection { SubnetGroupName = DataStack.BalancerSubnets });

        // Kept, because the alarms count lines in it.
        var apiLogs = LogGroup(site, "api");
        var (task, apiContainer) = WebTask(site, data, balancerSubnets, imageTag, apiLogs);
        var service = Service(data, task);

        // Internal: it has private addresses and nothing else, in subnets with no route to the internet, and only
        // a CloudFront distribution of this account can reach it, through a VPC origin (ADR 0121). A public one
        // pays for an address in each zone to be reached by nobody but CloudFront.
        var alb = new ApplicationLoadBalancer(this, "Balancer", new ApplicationLoadBalancerProps
        {
            LoadBalancerName = $"{site.Prefix}-internal",
            Vpc = data.Vpc,
            InternetFacing = false,
            SecurityGroup = data.AlbSecurityGroup,
            VpcSubnets = new SubnetSelection { SubnetGroupName = DataStack.BalancerSubnets },
            IdleTimeout = Duration.Seconds(BalancerIdleTimeoutSeconds),
            // The balancer preserves X-Forwarded-For rather than appending CloudFront's address to
            // it, so the right-most entry is the viewer and the API's ForwardLimit stays 1 (D-7).
            // Trustworthy only because nothing but our own distribution reaches the balancer, which has
            // no public address.
            XffHeaderProcessingMode = XffHeaderProcessingMode.PRESERVE,
        });

        // Thirty seconds rather than the default three hundred, or every deploy waits five minutes
        // for the old task to drain.
        var apiTargets = TargetGroup("ApiTargets", data, ApiPort, "/healthz");
        var ssrTargets = TargetGroup("SsrTargets", data, SsrPort, "/robots.txt");
        apiTargets.AddTarget(service.LoadBalancerTarget(new LoadBalancerTargetOptions { ContainerName = ApiContainer, ContainerPort = ApiPort }));
        ssrTargets.AddTarget(service.LoadBalancerTarget(new LoadBalancerTargetOptions { ContainerName = SsrContainer, ContainerPort = SsrPort }));

        // One listener, on 443: the viewer's plain HTTP is redirected by the distribution, and the API
        // never redirects (ADR 0044).
        //
        // Open = false, because CDK otherwise adds an ingress rule for the listener's port to the
        // balancer's security group, which here is the data stack's. Every ingress rule the balancer has
        // is owned by DataStack and nothing else; the review on #175 caught this.
        //
        // It asks for no proof that a request is our distribution's, as it did while it had a public
        // address (ADR 0046): a VPC origin can be named only by a distribution of the account it is in,
        // or of one it has been shared with, and this one is shared with nobody (ADR 0121).
        var https = alb.AddListener("Https", new BaseApplicationListenerProps
        {
            Port = 443,
            Open = false,
            Certificates = [ListenerCertificate.FromCertificateManager(data.Certificate)],
            DefaultTargetGroups = [ssrTargets],
        });
        https.AddTargetGroups("Api", new AddApplicationTargetGroupsProps
        {
            Priority = 10,
            Conditions = [ListenerCondition.PathPatterns(["/api/*"])],
            TargetGroups = [apiTargets],
        });
        // Not under /api/, so without this rule they would reach the SSR server and 404. Exposed in
        // production as in dev (D-5, ADR 0103): each /readyz is an IGDB call open to anyone, which is
        // a third of what a game page nobody has looked at costs, and the web ACL's rate rule counts
        // both alike (ADR 0098). It is also what a deploy's smoke test asks through the distribution.
        https.AddTargetGroups("Health", new AddApplicationTargetGroupsProps
        {
            Priority = 20,
            Conditions = [ListenerCondition.PathPatterns(["/healthz", "/readyz"])],
            TargetGroups = [apiTargets],
        });

        var edge = new Edge(this, "Edge", site, alb, edgeCertificate, webAclArn, data.BasicAuthStore);
        Distribution = edge.Distribution;

        // The API takes a withdrawn profile off the edge itself, after the write that withdrew it
        // (ADR 0058), so it is told which distribution - a resume makes a new one with a new id -
        // and may create invalidations on that one, and do nothing else to it or to any other. The
        // reference runs one way: the task definition waits for the distribution, which waits for
        // the balancer, and neither of those refers back to a task or a service, so there is no
        // cycle. It does mean a resume starts the API only once the distribution exists.
        apiContainer.AddEnvironment("CloudFront__DistributionId", edge.Distribution.DistributionId);
        task.TaskRole.AddToPrincipalPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "InvalidateWithdrawnProfiles",
            Actions = ["cloudfront:CreateInvalidation"],
            Resources = [edge.Distribution.DistributionArn],
        }));

        // The hostname is the zone's own name, so the alias sits at the zone apex, and it names the
        // distribution: the balancer is in no DNS record. A and AAAA both, since CloudFront is
        // dual-stack where the balancer was IPv4-only.
        var target = RecordTarget.FromAlias(new CloudFrontTarget(edge.Distribution));
        _ = new ARecord(this, "Alias", new ARecordProps { Zone = zone, Target = target });
        _ = new AaaaRecord(this, "AliasV6", new AaaaRecordProps { Zone = zone, Target = target });
        // And the names that only redirect, production's www: the same two records each, so that the
        // request reaches the distribution, whose function answers it with the redirect (ADR 0103).
        foreach (var host in site.RedirectedHosts)
        {
            var label = host[..host.IndexOf('.', StringComparison.Ordinal)];
            var name = char.ToUpperInvariant(label[0]) + label[1..];
            _ = new ARecord(this, $"{name}Alias", new ARecordProps { Zone = zone, RecordName = host, Target = target });
            _ = new AaaaRecord(this, $"{name}AliasV6", new AaaaRecordProps { Zone = zone, RecordName = host, Target = target });
        }

        // Here rather than in a stack of their own, because what they watch is named by this stack's
        // balancer and log group, which a resume makes anew (ADR 0080).
        _ = new Alarms(this, "Alarms", site, alb, [apiTargets, ssrTargets], apiLogs);

        _ = new CfnOutput(this, "LoadBalancerDnsName", new CfnOutputProps { Value = alb.LoadBalancerDnsName });
        _ = new CfnOutput(this, "ApiTargetGroupArn", new CfnOutputProps { Value = apiTargets.TargetGroupArn });
        _ = new CfnOutput(this, "SsrTargetGroupArn", new CfnOutputProps { Value = ssrTargets.TargetGroupArn });
        // What the pipeline invalidates after a deploy, read from here rather than copied anywhere.
        _ = new CfnOutput(this, "DistributionId", new CfnOutputProps { Value = edge.Distribution.DistributionId });
        _ = new CfnOutput(this, "DistributionDomainName", new CfnOutputProps { Value = edge.Distribution.DistributionDomainName });
        // Whether this deployment asks for the basic-auth pair. The pipeline's smoke test, `dev-env.mjs
        // resume` and `dev-check.mjs` read it here, so none of them assumes which it is (ADR 0101).
        _ = new CfnOutput(this, "BasicAuth", new CfnOutputProps { Value = site.BehindBasicAuth ? "on" : "off" });
        // Where the site answers, which the pipeline's smoke test asks: one workflow deploys every
        // environment, and reads the address here rather than working it out again (ADR 0103).
        _ = new CfnOutput(this, "SiteUrl", new CfnOutputProps { Value = $"https://{site.Host}" });
    }

    /// <summary>
    /// The one task definition, which runs the API and the SSR server side by side (ADR 0121), and the API's
    /// container, which is handed back so that the distribution id can join its environment once the
    /// distribution exists.
    /// </summary>
    /// <remarks>
    /// The two share the task's address, its security group and its role, so the SSR server's process could ask
    /// for the API's credentials, which it does not. Each keeps the half gigabyte it had as a task of its own, so
    /// one that leaks is stopped before it takes the other's.
    /// </remarks>
    private (FargateTaskDefinition Task, ContainerDefinition Api) WebTask(
        Site site, DataStack data, ISelectedSubnets balancerSubnets, string imageTag, LogGroup logs)
    {
        var task = new FargateTaskDefinition(this, "webTask", new FargateTaskDefinitionProps
        {
            Family = $"{site.Prefix}-{ServiceName}",
            // The smallest Fargate has. Two weeks of dev, two tasks of this size, averaged under 5% of it
            // each, and dev's load check found IGDB's limit long before the processor's (#447, ADR 0121).
            Cpu = 256,
            MemoryLimitMiB = 2 * ContainerMemoryMiB,
            // A fifth cheaper than x86 for the same size. The images are built for it alone, so an image pushed
            // before ADR 0121 does not start here.
            RuntimePlatform = Arm,
            // Named, because the production account's email role trusts it by its ARN, and a resume
            // makes it anew (ADR 0088). Everything else about it is what the task definition would
            // have made.
            TaskRole = new Role(this, "apiTaskRole", new RoleProps
            {
                RoleName = site.ApiTaskRoleName,
                AssumedBy = new ServicePrincipal("ecs-tasks.amazonaws.com"),
            }),
        });

        // The ring that signs the cookie lives in Parameter Store under this path, and the task role
        // may read and write beneath it and nowhere else in the store (ADR 0043). The repository is
        // built on the first protect, not at boot, so a wrong policy fails the first sign-in. The
        // role may also invalidate this stack's distribution, granted in the constructor once the
        // distribution exists (ADR 0058), and send email as the production account's role, below.
        var parameterArn = $"arn:{Aws.PARTITION}:ssm:{Region}:{Account}:parameter{site.DataProtectionPath}";
        task.TaskRole.AddToPrincipalPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "DataProtectionKeyRing",
            Actions = ["ssm:GetParametersByPath", "ssm:PutParameter"],
            Resources = [parameterArn, $"{parameterArn}/*"],
        }));

        // The sign-in providers' keys, which the API reads itself as it starts, from SecureString parameters set by
        // hand (ADR 0113). Read, never written. Encrypted under the account's default key, aws/ssm, as the key ring
        // is, whose key policy lets the account's principals decrypt through Systems Manager, so no KMS grant: the
        // key ring has read the same way since ADR 0043 with the statement above and nothing more.
        var signInArn = $"arn:{Aws.PARTITION}:ssm:{Region}:{Account}:parameter{site.SignInParameterPath}";
        task.TaskRole.AddToPrincipalPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "SignInProviderKeys",
            Actions = ["ssm:GetParametersByPath"],
            Resources = [signInArn, $"{signInArn}/*"],
        }));

        // IGDB's and Turnstile's keys, set by hand as SecureString parameters, which cost nothing where a secret of
        // Secrets Manager's costs $0.40 a month (ADR 0121). Read by ECS as the task starts.
        Amazon.CDK.AWS.ECS.Secret Key(string id, string name)
        {
            // Never used: CloudFormation looks a parameter of this type up by its name as it builds the change set,
            // so a deploy where nobody has set one stops there and names it, as AdminAccountIdIsSet does below.
            _ = new Amazon.CDK.CfnParameter(this, $"{id}IsSet", new Amazon.CDK.CfnParameterProps
            {
                Type = "AWS::SSM::Parameter::Name",
                Default = name,
                Description = "Checked for at deploy time only. ECS reads the value itself as the task starts.",
            });
            return Amazon.CDK.AWS.ECS.Secret.FromSsmParameter(StringParameter.FromSecureStringParameterAttributes(
                this, id, new SecureStringParameterAttributes { ParameterName = name }));
        }

        var container = task.AddContainer(ApiContainer, new ContainerDefinitionOptions
        {
            Image = ContainerImage.FromEcrRepository(data.ApiRepository, imageTag),
            PortMappings = [new PortMapping { ContainerPort = ApiPort }],
            MemoryLimitMiB = ContainerMemoryMiB,
            // What the SSR server waits for before it starts, so that the balancer never sends a page to one
            // whose API is still starting beside it. The liveness check alone, which asks nothing of the database
            // or IGDB. The image has no curl, and bash opens a connection by itself.
            HealthCheck = new Amazon.CDK.AWS.ECS.HealthCheck
            {
                Command =
                [
                    "CMD", "bash", "-c",
                    $"exec 3<>/dev/tcp/127.0.0.1/{ApiPort} && printf 'GET /healthz HTTP/1.0\\r\\n\\r\\n' >&3 && read -r status <&3 && [[ $status == *' 200 '* ]]",
                ],
                Interval = Duration.Seconds(10),
                Timeout = Duration.Seconds(5),
                Retries = 6,
                StartPeriod = Duration.Seconds(120),
            },
            Environment = new Dictionary<string, string>
            {
                // Production in dev too: the application's only environment switch is
                // IsDevelopment(), and everything behind it must be off in anything deployed. Never
                // an HTTPS port, never ASPNETCORE_FORWARDEDHEADERS_ENABLED (ADR 0044).
                ["ASPNETCORE_ENVIRONMENT"] = Production,
                ["ConnectionStrings__DefaultConnection"] = Connection.String(data, site),
                ["DataProtection__ParameterPath"] = site.DataProtectionPath,
                // Where the sign-in providers' keys are, if any are (ADR 0113). The path, never the keys.
                ["SignIn__ParameterPath"] = site.SignInParameterPath,
                // The balancer's subnets are the trust list, and the limit stays 1 even behind
                // CloudFront, because the balancer preserves the header (ADR 0033, 0044).
                ["ForwardedHeaders__Enabled"] = "true",
                ["ForwardedHeaders__ForwardLimit"] = "1",
                ["ForwardedHeaders__KnownNetworks__0"] = balancerSubnets.Subnets[0].Ipv4CidrBlock,
                ["ForwardedHeaders__KnownNetworks__1"] = balancerSubnets.Subnets[1].Ipv4CidrBlock,
            },
            Secrets = new Dictionary<string, Amazon.CDK.AWS.ECS.Secret>
            {
                ["PGPASSWORD"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(data.DbSecret, "password"),
                ["Igdb__ClientId"] = Key("IgdbClientId", $"{site.IgdbParameterPath}/client-id"),
                ["Igdb__ClientSecret"] = Key("IgdbClientSecret", $"{site.IgdbParameterPath}/client-secret"),
                // Both halves of the sign-up's check (ADR 0092). The site key is public, and the API hands it to
                // the page; it lives beside the secret so that one widget's pair is set in one place.
                ["Turnstile__SiteKey"] = Key("TurnstileSiteKey", $"{site.TurnstileParameterPath}/site-key"),
                ["Turnstile__SecretKey"] = Key("TurnstileSecretKey", $"{site.TurnstileParameterPath}/secret-key"),
                // Who the admin is (ADR 0042): an account id, set by hand in Parameter Store and read by the
                // task as it starts, so that naming somebody is that value and a restart of the service, with
                // no deploy. It is no secret; it comes this way because the id exists only once its owner has
                // signed up, and so that it is in no template and nowhere in a public repository. The
                // parameter is nobody's stack's: a park must not take it, and it has to be there before
                // this stack deploys (ADR 0102).
                ["Admin__AccountIds__0"] = Amazon.CDK.AWS.ECS.Secret.FromSsmParameter(
                    StringParameter.FromStringParameterName(this, "AdminAccountId", site.AdminAccountIdParameter)),
            },
            Logging = Logging(logs, "api"),
        });

        // Asked for and never used. A stack parameter of this type makes CloudFormation fetch the value
        // as it builds the change set, so a deploy in an account where nobody has made the parameter
        // stops there and names it, before anything changes. The task definition above holds only the
        // parameter's ARN, which CloudFormation does not look up: without this the first sign of a
        // missing parameter is a task that cannot start, minutes into the deploy, and on a resume the
        // whole stack rolled back.
        _ = new Amazon.CDK.CfnParameter(this, "AdminAccountIdIsSet", new Amazon.CDK.CfnParameterProps
        {
            Type = "AWS::SSM::Parameter::Value<String>",
            Default = site.AdminAccountIdParameter,
            Description = "Checked for at deploy time only. The API's task reads the value itself as it starts.",
        });

        // Email goes through the production account's SES, which has production access (ADR 0088),
        // in the one Region the domain is verified in, whichever this stack is deployed to. The API
        // sends from EmailIdentity.FromAddress by default, the constant the grant below and the
        // production account's email role are both conditioned on.
        container.AddEnvironment("Email__Ses__Region", Site.EmailRegion);
        // Where an email's links lead: the host the distribution answers, never the request's (ADR 0089).
        container.AddEnvironment("Email__SiteUrl", $"https://{site.Host}");
        if (site.IsProduction)
        {
            // Production sends as its own task role, with the statement the dev role is granted.
            task.TaskRole.AddToPrincipalPolicy(EmailStack.SendFromNoReply());
        }
        else
        {
            // Every other environment sends as the production account's role.
            container.AddEnvironment("Email__Ses__RoleArn", site.EmailRoleArn);
            task.TaskRole.AddToPrincipalPolicy(new PolicyStatement(new PolicyStatementProps
            {
                Sid = "SendEmailAsProduction",
                Actions = ["sts:AssumeRole"],
                Resources = [site.EmailRoleArn],
            }));
        }

        AddSsrContainer(site, data, imageTag, task, container);
        return (task, container);
    }

    private void AddSsrContainer(Site site, DataStack data, string imageTag, FargateTaskDefinition task, ContainerDefinition api)
    {
        var container = task.AddContainer(SsrContainer, new ContainerDefinitionOptions
        {
            Image = ContainerImage.FromEcrRepository(data.SsrRepository, imageTag),
            PortMappings = [new PortMapping { ContainerPort = SsrPort }],
            MemoryLimitMiB = ContainerMemoryMiB,
            Environment = new Dictionary<string, string>
            {
                // Beside it in the task, over loopback, which the API trusts for no forwarded header: a
                // loader's call is the SSR server's own, whatever it says of whom it is for (ADR 0033).
                ["API_BASE_URL"] = $"http://127.0.0.1:{ApiPort}",
                ["SITE_URL"] = $"https://{site.Host}",
                ["PORT"] = SsrPort.ToString(CultureInfo.InvariantCulture),
                ["BALANCER_IDLE_TIMEOUT_SECONDS"] = BalancerIdleTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
                // HOST stays unset so the server listens on every interface, which the balancer needs.
            },
            Logging = Logging(LogGroup(site, "ssr"), "ssr"),
        });
        // Production alone is indexable. Anywhere else the variable stays unset, and every response
        // then says noindex, nofollow: forgetting costs production its indexing, never another
        // environment its privacy (ADR 0036). The server takes exactly "true".
        if (site.Indexable)
        {
            container.AddEnvironment("SITE_INDEXABLE", "true");
        }

        // And stopped before the API is, for the same dependency, so a page under way still has its API.
        container.AddContainerDependencies(new ContainerDependency { Container = api, Condition = ContainerDependencyCondition.HEALTHY });
    }

    private ApplicationTargetGroup TargetGroup(string id, DataStack data, int port, string healthPath) =>
        new(this, id, new ApplicationTargetGroupProps
        {
            Vpc = data.Vpc,
            Port = port,
            Protocol = ApplicationProtocol.HTTP,
            TargetType = TargetType.IP,
            DeregistrationDelay = Duration.Seconds(30),
            // Never /readyz: it makes a live IGDB call behind a thirty-second ceiling, and in an
            // IGDB outage the balancer would remove the very instance ADR 0034 says must stay in
            // rotation. /robots.txt is a resource route that calls nothing upstream.
            HealthCheck = new Amazon.CDK.AWS.ElasticLoadBalancingV2.HealthCheck { Path = healthPath },
        });

    private LogGroup LogGroup(Site site, string name) =>
        new(this, $"{name}Logs", new LogGroupProps
        {
            LogGroupName = site.LogGroup(name),
            Retention = RetentionDays.TWO_WEEKS,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });

    private static LogDriver Logging(ILogGroup logs, string name) =>
        LogDrivers.AwsLogs(new AwsLogDriverProps { LogGroup = logs, StreamPrefix = name });

    private FargateService Service(DataStack data, FargateTaskDefinition task) =>
        new(this, "webService", new FargateServiceProps
        {
            ServiceName = ServiceName,
            Cluster = data.Cluster,
            TaskDefinition = task,
            // One task is what makes AddMemoryCache correct: the IGDB token, the caches
            // and both limiters are per process (ADR 0033, 0034). Not raised before #101.
            DesiredCount = 1,
            AssignPublicIp = true,
            VpcSubnets = new SubnetSelection { SubnetGroupName = "tasks" },
            SecurityGroups = [data.ApiSecurityGroup],
            // The API, and then the SSR server, on a quarter of a processor between them.
            HealthCheckGracePeriod = Duration.Seconds(180),
            // A deploy starts the new task before stopping the old one, and a revision whose tasks
            // never pass their health checks is rolled back rather than retried.
            MinHealthyPercent = 100,
            MaxHealthyPercent = 200,
            CircuitBreaker = new DeploymentCircuitBreaker { Enable = true, Rollback = true },
        });
}
