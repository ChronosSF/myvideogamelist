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
using Amazon.CDK.AWS.ServiceDiscovery;
using Amazon.CDK.AWS.SSM;
using Constructs;

namespace Infra;

/// <summary>
/// The disposable stack: the balancer, both services, their log groups, the distribution in front of
/// the balancer, the DNS alias, and the alarms on all of it (ADR 0080). Destroying it is the pause lever that matters, because the
/// balancer, not the containers, is what an idle environment pays for (ADR 0044). The distribution
/// lives here because its origin is the balancer this stack creates and destroys, which is also why
/// a park and a resume take several minutes longer than they did before it (ADR 0046).
/// </summary>
public sealed class AppStack : Stack
{
    private const string Production = "Production";

    /// <summary>
    /// How long the balancer keeps an idle connection to a target open. The SSR task is given it as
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
        var albSubnets = data.Vpc.SelectSubnets(new SubnetSelection { SubnetGroupName = "alb" });
        var taskSubnets = new SubnetSelection { SubnetGroupName = "tasks" };

        // Kept, because the alarms count lines in it.
        var apiLogs = LogGroup(site, "api");
        var (apiTask, apiContainer) = ApiTask(site, data, albSubnets, imageTag, apiLogs);
        var apiService = Service(site, data, "api", apiTask, data.ApiSecurityGroup, taskSubnets, registerInNamespace: true);
        var ssrService = Service(site, data, "ssr", SsrTask(site, data, imageTag), data.SsrSecurityGroup, taskSubnets, registerInNamespace: false);

        var alb = new ApplicationLoadBalancer(this, "Alb", new ApplicationLoadBalancerProps
        {
            LoadBalancerName = $"{site.Prefix}-alb",
            Vpc = data.Vpc,
            InternetFacing = true,
            SecurityGroup = data.AlbSecurityGroup,
            VpcSubnets = new SubnetSelection { SubnetGroupName = "alb" },
            IdleTimeout = Duration.Seconds(BalancerIdleTimeoutSeconds),
            // The balancer preserves X-Forwarded-For rather than appending CloudFront's address to
            // it, so the right-most entry is the viewer and the API's ForwardLimit stays 1 (D-7).
            // Trustworthy only because nothing but CloudFront reaches the balancer: the prefix list
            // in DataStack, and the origin-verify header the listener requires below.
            XffHeaderProcessingMode = XffHeaderProcessingMode.PRESERVE,
        });

        // Thirty seconds rather than the default three hundred, or every deploy waits five minutes
        // for the old task to drain.
        var apiTargets = TargetGroup("Api", data, 8080, "/healthz");
        var ssrTargets = TargetGroup("Ssr", data, 3000, "/robots.txt");
        apiTargets.AddTarget(apiService);
        ssrTargets.AddTarget(ssrService);

        // One listener, on 443. The port-80 redirect went with CloudFront: the balancer's group
        // admits CloudFront's prefix list on 443 only (DataStack), so nothing could reach port 80,
        // and the viewer's plain HTTP is redirected by the distribution instead. The API never
        // redirects (ADR 0044).
        //
        // Open = false, because CDK otherwise "opens" an internet-facing balancer by adding
        // 0.0.0.0/0 ingress on the listener port to its security group - which here is the data
        // stack's, and would silently undo the CloudFront-only rule it holds. Every ingress rule the
        // balancer has is owned by DataStack and nothing else; the review on #175 caught this.
        //
        // The prefix list proves only that a request came through *some* distribution, so ours
        // sends a header whose value is a secret, the listener's default action is a 403, and every
        // forwarding rule requires the header (ADR 0046). The value is a Secrets Manager dynamic
        // reference, which CloudFormation resolves at deploy time: it is in no template.
        var originVerify = data.OriginVerify.SecretValue.UnsafeUnwrap();
        var fromOurDistribution = ListenerCondition.HttpHeader(site.OriginVerifyHeader, [originVerify]);
        var https = alb.AddListener("Https", new BaseApplicationListenerProps
        {
            Port = 443,
            Open = false,
            Certificates = [ListenerCertificate.FromCertificateManager(data.Certificate)],
            DefaultAction = ListenerAction.FixedResponse(403, new FixedResponseOptions
            {
                ContentType = "text/plain",
                MessageBody = "This balancer answers its own distribution only.",
            }),
        });
        https.AddTargetGroups("Api", new AddApplicationTargetGroupsProps
        {
            Priority = 10,
            Conditions = [fromOurDistribution, ListenerCondition.PathPatterns(["/api/*"])],
            TargetGroups = [apiTargets],
        });
        // Not under /api/, so without this rule they would reach the SSR server and 404. Exposed in
        // production as in dev (D-5, ADR 0103): each /readyz is an IGDB call open to anyone, which is
        // a third of what a game page nobody has looked at costs, and the web ACL's rate rule counts
        // both alike (ADR 0098). It is also what a deploy's smoke test asks through the distribution.
        https.AddTargetGroups("Health", new AddApplicationTargetGroupsProps
        {
            Priority = 20,
            Conditions = [fromOurDistribution, ListenerCondition.PathPatterns(["/healthz", "/readyz"])],
            TargetGroups = [apiTargets],
        });
        https.AddTargetGroups("Ssr", new AddApplicationTargetGroupsProps
        {
            Priority = 30,
            Conditions = [fromOurDistribution],
            TargetGroups = [ssrTargets],
        });

        var edge = new Edge(this, "Edge", site, alb, edgeCertificate, webAclArn, data.BasicAuthStore, originVerify);
        Distribution = edge.Distribution;

        // The API takes a withdrawn profile off the edge itself, after the write that withdrew it
        // (ADR 0058), so it is told which distribution - a resume makes a new one with a new id -
        // and may create invalidations on that one, and do nothing else to it or to any other. The
        // reference runs one way: the task definition waits for the distribution, which waits for
        // the balancer, and neither of those refers back to a task or a service, so there is no
        // cycle. It does mean a resume starts the API only once the distribution exists.
        apiContainer.AddEnvironment("CloudFront__DistributionId", edge.Distribution.DistributionId);
        apiTask.TaskRole.AddToPrincipalPolicy(new PolicyStatement(new PolicyStatementProps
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
    /// The API's task definition, and its container, which is handed back so that the distribution
    /// id can join its environment once the distribution exists.
    /// </summary>
    private (FargateTaskDefinition Task, ContainerDefinition Container) ApiTask(
        Site site, DataStack data, ISelectedSubnets albSubnets, string imageTag, LogGroup logs)
    {
        // Named, because the production account's email role trusts it by its ARN, and a resume
        // makes it anew (ADR 0088). Everything else about it is what the task definition would
        // have made.
        var task = Task(site, "api", new Role(this, "apiTaskRole", new RoleProps
        {
            RoleName = site.ApiTaskRoleName,
            AssumedBy = new ServicePrincipal("ecs-tasks.amazonaws.com"),
        }));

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

        var container = task.AddContainer("api", new ContainerDefinitionOptions
        {
            Image = ContainerImage.FromEcrRepository(data.ApiRepository, imageTag),
            PortMappings = [new PortMapping { ContainerPort = 8080 }],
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
                ["ForwardedHeaders__KnownNetworks__0"] = albSubnets.Subnets[0].Ipv4CidrBlock,
                ["ForwardedHeaders__KnownNetworks__1"] = albSubnets.Subnets[1].Ipv4CidrBlock,
            },
            Secrets = new Dictionary<string, Amazon.CDK.AWS.ECS.Secret>
            {
                ["PGPASSWORD"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(data.DbSecret, "password"),
                ["Igdb__ClientId"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(data.IgdbSecret, "ClientId"),
                ["Igdb__ClientSecret"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(data.IgdbSecret, "ClientSecret"),
                // Both halves of the sign-up's check (ADR 0092). The site key is public, and the API hands it to
                // the page; it lives beside the secret so that one widget's pair is set in one place.
                ["Turnstile__SiteKey"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(data.TurnstileSecret, "SiteKey"),
                ["Turnstile__SecretKey"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(data.TurnstileSecret, "SecretKey"),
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

        return (task, container);
    }

    private FargateTaskDefinition SsrTask(Site site, DataStack data, string imageTag)
    {
        var task = Task(site, "ssr");

        var container = task.AddContainer("ssr", new ContainerDefinitionOptions
        {
            Image = ContainerImage.FromEcrRepository(data.SsrRepository, imageTag),
            PortMappings = [new PortMapping { ContainerPort = 3000 }],
            Environment = new Dictionary<string, string>
            {
                // Inside the VPC, by the name Cloud Map registers for the API service, plain HTTP.
                ["API_BASE_URL"] = $"http://api.{site.InternalDomain}:8080",
                ["SITE_URL"] = $"https://{site.Host}",
                ["PORT"] = "3000",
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

        return task;
    }

    private ApplicationTargetGroup TargetGroup(string id, DataStack data, int port, string healthPath) =>
        new(this, $"{id}TargetGroup", new ApplicationTargetGroupProps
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

    /// <summary>
    /// A task definition; its role is <paramref name="taskRole"/>, or one the definition makes.
    /// </summary>
    private FargateTaskDefinition Task(Site site, string name, IRole? taskRole = null) =>
        // The smallest Fargate size; neither process has been measured (ADR 0044).
        new(this, $"{name}Task", new FargateTaskDefinitionProps
        {
            Family = $"{site.Prefix}-{name}",
            Cpu = 256,
            MemoryLimitMiB = 512,
            TaskRole = taskRole,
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

    private FargateService Service(Site site, DataStack data, string name, FargateTaskDefinition task,
        ISecurityGroup securityGroup, SubnetSelection subnets, bool registerInNamespace) =>
        new(this, $"{name}Service", new FargateServiceProps
        {
            ServiceName = name,
            Cluster = data.Cluster,
            TaskDefinition = task,
            // One task per service is what makes AddMemoryCache correct: the IGDB token, the caches
            // and both limiters are per process (ADR 0033, 0034). Not raised before #101.
            DesiredCount = 1,
            AssignPublicIp = true,
            VpcSubnets = subnets,
            SecurityGroups = [securityGroup],
            HealthCheckGracePeriod = Duration.Seconds(60),
            // A deploy starts the new task before stopping the old one, and a revision whose tasks
            // never pass their health checks is rolled back rather than retried.
            MinHealthyPercent = 100,
            MaxHealthyPercent = 200,
            CircuitBreaker = new DeploymentCircuitBreaker { Enable = true, Rollback = true },
            // Cloud Map DNS rather than Service Connect: a name and nothing else, no sidecar, and the
            // API sees the SSR task's own address rather than loopback (ADR 0044).
            CloudMapOptions = registerInNamespace
                ? new CloudMapOptions
                {
                    Name = name,
                    CloudMapNamespace = data.Cluster.DefaultCloudMapNamespace,
                    DnsRecordType = DnsRecordType.A,
                    DnsTtl = Duration.Seconds(10),
                }
                : null,
        });
}
