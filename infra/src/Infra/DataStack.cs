using Amazon.CDK;
using Amazon.CDK.AWS.CertificateManager;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.EC2;
using Amazon.CDK.AWS.ECR;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.RDS;
using Amazon.CDK.AWS.Route53;
using Amazon.CDK.AWS.SecretsManager;
using Amazon.CDK.AWS.ServiceDiscovery;
using Constructs;
using MyVideoGameList.Server.Security;

namespace Infra;

/// <summary>
/// Everything long-lived: the network and every security group, the database and its secret, the
/// image repositories, the cluster, the regional certificate, the deploy role GitHub assumes, and the store
/// the basic-auth credential lives in. The application stack can be destroyed and recreated without
/// touching any of it, which is the pause lever that matters (ADR 0044).
/// </summary>
public sealed class DataStack : Stack
{
    public Vpc Vpc { get; }
    public SecurityGroup AlbSecurityGroup { get; }
    public SecurityGroup ApiSecurityGroup { get; }
    public DatabaseInstance Database { get; }
    public DatabaseSecret DbSecret { get; }
    public Repository ApiRepository { get; }
    public Repository SsrRepository { get; }
    public Amazon.CDK.AWS.ECS.Cluster Cluster { get; }
    public ICertificate Certificate { get; }
    public KeyValueStore BasicAuthStore { get; }

    /// <summary>The subnets the balancer is in, which are the API's forwarded-headers trust list.</summary>
    internal const string BalancerSubnets = "balancer";

    /// <summary>
    /// The database's engine, class and size, and the names it is made with. Named once because the move
    /// of dev's database is rehearsed into a stand-in of the same shape as production's (ADR 0109).
    /// </summary>
    internal static PostgresEngineVersion DatabaseEngineVersion => PostgresEngineVersion.VER_18;

    internal static Amazon.CDK.AWS.EC2.InstanceType DatabaseInstanceType =>
        Amazon.CDK.AWS.EC2.InstanceType.Of(InstanceClass.BURSTABLE4_GRAVITON, InstanceSize.MICRO);

    internal const int DatabaseStorageGiB = 20;

    internal const string DatabaseName = "myvideogamelist";

    internal const string DatabaseUser = "mvgl";

    public DataStack(Construct scope, string id, IStackProps props, Site site, IHostedZone zone)
        : base(scope, id, props)
    {
        // Two availability zones because a balancer and an RDS subnet group each need two; no NAT
        // gateway (ADR 0015) - the task has a public address and reaches IGDB, Steam, ECR and the
        // AWS APIs through the internet gateway. The balancer gets subnets of its own so that "the
        // balancer's subnets" is an exact thing to name in the forwarded-headers trust list, and they have
        // no route to the internet, which CloudFront's private connection to it does not need (ADR 0121).
        //
        // The order decides each subnet's addresses, and an address changed is a subnet replaced, the
        // database's among them. So dev, which was made with a public group for its balancer in front, keeps
        // that group where it is, empty, and has the new one after the rest.
        var tasks = new SubnetConfiguration { Name = "tasks", SubnetType = SubnetType.PUBLIC, CidrMask = 24 };
        var isolated = new SubnetConfiguration { Name = "data", SubnetType = SubnetType.PRIVATE_ISOLATED, CidrMask = 24 };
        var balancer = new SubnetConfiguration { Name = BalancerSubnets, SubnetType = SubnetType.PRIVATE_ISOLATED, CidrMask = 27 };
        Vpc = new Vpc(this, "Vpc", new VpcProps
        {
            VpcName = site.Prefix,
            MaxAzs = 2,
            NatGateways = 0,
            SubnetConfiguration = MovedToOneTask(site)
                ? [new SubnetConfiguration { Name = "alb", SubnetType = SubnetType.PUBLIC, CidrMask = 27 }, tasks, isolated, balancer]
                : [balancer, tasks, isolated],
        });

        // Every group and every rule between them live here, so the application stack can come
        // and go without touching them and the two stacks cannot form a dependency cycle.
        AlbSecurityGroup = Group("Alb", "the load balancer", allowAllOutbound: true);
        // The task's, which runs the SSR server beside the API (ADR 0121). A group's description cannot be
        // changed without replacing it.
        ApiSecurityGroup = Group("Api", "the API tasks", allowAllOutbound: true);
        var dbSecurityGroup = Group("Db", "the database", allowAllOutbound: false);

        // Only CloudFront's origin-facing addresses may reach the balancer, which is what AWS asks of a VPC
        // origin's group, and since the balancer has no public address the only ones that can are our own
        // distribution's, over its private connection (ADR 0121). The managed list counts as 55 rules
        // against a default quota of 60 per group, so it fits on one port and not on two.
        var cloudFront = PrefixList.FromLookup(this, "CloudFrontOrigins", new PrefixListLookupOptions
        {
            PrefixListName = "com.amazonaws.global.cloudfront.origin-facing",
        });
        AlbSecurityGroup.AddIngressRule(Peer.PrefixList(cloudFront.PrefixListId), Port.Tcp(443), "HTTPS from CloudFront only");

        ApiSecurityGroup.AddIngressRule(AlbSecurityGroup, Port.Tcp(8080), "from the balancer");
        ApiSecurityGroup.AddIngressRule(AlbSecurityGroup, Port.Tcp(3000), "from the balancer, for the SSR server");
        dbSecurityGroup.AddIngressRule(ApiSecurityGroup, Port.Tcp(5432), "from the API tasks");

        // A generated secret of our own rather than RDS's managed master password: that one rotates
        // on a schedule, ECS reads secrets only when a task starts, and a running task would be left
        // holding a password that no longer works.
        DbSecret = new DatabaseSecret(this, "DbSecret", new DatabaseSecretProps
        {
            SecretName = site.DbSecretName,
            Username = DatabaseUser,
        });

        Database = new DatabaseInstance(this, "Database", new DatabaseInstanceProps
        {
            Engine = DatabaseInstanceEngine.Postgres(new PostgresInstanceEngineProps { Version = DatabaseEngineVersion }),
            InstanceType = DatabaseInstanceType,
            InstanceIdentifier = site.DatabaseIdentifier,
            DatabaseName = DataStack.DatabaseName,
            Credentials = Credentials.FromSecret(DbSecret),
            Vpc = Vpc,
            VpcSubnets = new SubnetSelection { SubnetGroupName = "data" },
            SecurityGroups = [dbSecurityGroup],
            PubliclyAccessible = false,
            MultiAz = false,
            AllocatedStorage = DatabaseStorageGiB,
            StorageType = StorageType.GP3,
            StorageEncrypted = true,
            BackupRetention = Duration.Days(site.BackupRetentionDays),
            DeletionProtection = true,
            EnablePerformanceInsights = false,
            RemovalPolicy = RemovalPolicy.SNAPSHOT,
        });

        ApiRepository = ImageRepository("Api", "mvgl/api");
        SsrRepository = ImageRepository("Ssr", "mvgl/ssr");

        // The cluster costs nothing.
        Cluster = new Amazon.CDK.AWS.ECS.Cluster(this, "Cluster", new Amazon.CDK.AWS.ECS.ClusterProps
        {
            ClusterName = site.ClusterName,
            Vpc = Vpc,
            EnableFargateCapacityProviders = true,
            DefaultCloudMapNamespace = MovedToOneTask(site)
                ? new Amazon.CDK.AWS.ECS.CloudMapNamespaceOptions
                {
                    Name = site.InternalDomain,
                    Type = NamespaceType.DNS_PRIVATE,
                    UseForServiceConnect = false,
                }
                : null,
        });

        Certificate = new Certificate(this, "Certificate", new CertificateProps
        {
            DomainName = site.Host,
            Validation = CertificateValidation.FromDns(zone),
        });

        // The basic-auth credential for the CloudFront function, kept here so it survives a destroy
        // of the application stack. The value is set by hand, never in the repository.
        BasicAuthStore = new KeyValueStore(this, "BasicAuth", new KeyValueStoreProps
        {
            KeyValueStoreName = $"{site.Prefix}-basic-auth",
            // Worded so that dev's is the text it was made with: the store is long-lived, and a
            // changed comment is a change to it for nothing.
            Comment = $"basic-auth: the expected Authorization header value for the {site.Env} site",
        });

        var deployRole = DeployRole(site);

        var taskSubnets = Vpc.SelectSubnets(new SubnetSelection { SubnetGroupName = "tasks" });
        _ = new CfnOutput(this, "TaskSubnetIds", new CfnOutputProps { Value = Fn.Join(",", taskSubnets.SubnetIds) });
        _ = new CfnOutput(this, "ApiSecurityGroupId", new CfnOutputProps { Value = ApiSecurityGroup.SecurityGroupId });
        _ = new CfnOutput(this, "ApiRepositoryUri", new CfnOutputProps { Value = ApiRepository.RepositoryUri });
        _ = new CfnOutput(this, "SsrRepositoryUri", new CfnOutputProps { Value = SsrRepository.RepositoryUri });
        _ = new CfnOutput(this, "DatabaseEndpoint", new CfnOutputProps { Value = Database.InstanceEndpoint.Hostname });
        _ = new CfnOutput(this, "BasicAuthStoreArn", new CfnOutputProps { Value = BasicAuthStore.KeyValueStoreArn });
        _ = new CfnOutput(this, "DeployRoleArn", new CfnOutputProps { Value = deployRole.RoleArn });

        if (MovedToOneTask(site)) KeepWhatTheOldReleaseReads(site);
    }

    /// <summary>
    /// Whether the environment was deployed before the two processes shared a task, and moves to it from that
    /// shape (ADR 0121): dev, and never production, whose first deploy is the new one.
    /// </summary>
    private static bool MovedToOneTask(Site site) => !site.IsProduction;

    /// <summary>
    /// What a release from before ADR 0121 is made of and a newer one never asks for: the two secrets whose keys
    /// are parameters now, the header's, the SSR task's group, and every output that release reads. This stack is
    /// deployed first, while that release is still the one serving, and may still be the one gone back to if the
    /// next fails; and CloudFormation reads an output again whenever it deploys what names it. All of it goes, with
    /// the namespace above, once dev has run in the new shape (<c>infra/README.md</c>, "Moving dev to one task").
    /// <b>Dev's empty <c>alb</c> group stays first in the VPC's list</b>: taking it out moves the addresses of every
    /// subnet after it, the database's among them, and a subnet whose addresses change is replaced.
    /// </summary>
    private void KeepWhatTheOldReleaseReads(Site site)
    {
        var ssrSecurityGroup = Group("Ssr", "the SSR tasks", allowAllOutbound: true);
        ApiSecurityGroup.AddIngressRule(ssrSecurityGroup, Port.Tcp(8080), "from the SSR server");
        ssrSecurityGroup.AddIngressRule(AlbSecurityGroup, Port.Tcp(3000), "from the balancer");

        var igdb = new Secret(this, "IgdbSecret", new SecretProps
        {
            SecretName = site.IgdbSecretName,
            Description = "IGDB client credentials. Set the real ClientId and ClientSecret by hand.",
            GenerateSecretString = new SecretStringGenerator
            {
                SecretStringTemplate = "{\"ClientId\":\"set-me\"}",
                GenerateStringKey = "ClientSecret",
            },
        });
        var turnstile = new Secret(this, "TurnstileSecret", new SecretProps
        {
            SecretName = site.TurnstileSecretName,
            Description = "Cloudflare Turnstile's site key and secret key. Set the real SiteKey and SecretKey by hand.",
            GenerateSecretString = new SecretStringGenerator
            {
                SecretStringTemplate = $"{{\"SiteKey\":\"{TurnstilePlaceholder.SiteKey}\"}}",
                GenerateStringKey = "SecretKey",
            },
        });
        var originVerify = new Secret(this, "OriginVerify", new SecretProps
        {
            SecretName = site.OriginVerifySecretName,
            Description = "The value of the header CloudFront sends to the balancer, which the listener requires",
            GenerateSecretString = new SecretStringGenerator
            {
                ExcludePunctuation = true,
                PasswordLength = 40,
            },
        });

        // By the names CDK gave them when the application stack read them, which are what that release asks for.
        var publicSubnets = Vpc.SelectSubnets(new SubnetSelection { SubnetGroupName = "alb" }).SubnetIds;
        foreach (var (name, value) in new Dictionary<string, string>
        {
            ["PublishOutputFnGetAttSsrSecurityGroup381B3BF1GroupId4CBC44FA"] = ssrSecurityGroup.SecurityGroupId,
            ["PublishOutputRefIgdbSecret62B7496D3D96330E"] = igdb.SecretArn,
            ["PublishOutputRefTurnstileSecret5935B58E6FE60815"] = turnstile.SecretArn,
            ["PublishOutputRefOriginVerifyED6A82E80F84119C"] = originVerify.SecretArn,
            ["PublishOutputRefVpcalbSubnet1Subnet0D0230517D8BEAEC"] = publicSubnets[0],
            ["PublishOutputRefVpcalbSubnet2Subnet7B6FD25562B5A26E"] = publicSubnets[1],
            ["PublishOutputFnGetAttClusterDefaultServiceDiscoveryNamespaceC336F9B4IdB1363B50"] = Cluster.DefaultCloudMapNamespace!.NamespaceId,
        })
        {
            new CfnOutput(this, $"Old{name[^8..]}", new CfnOutputProps { Value = value }).OverrideLogicalId(name);
        }
    }

    private SecurityGroup Group(string id, string description, bool allowAllOutbound) =>
        new(this, $"{id}SecurityGroup", new SecurityGroupProps
        {
            Vpc = Vpc,
            Description = $"MVGL: {description}",
            AllowAllOutbound = allowAllOutbound,
        });

    private Repository ImageRepository(string id, string name) =>
        new(this, $"{id}Repository", new RepositoryProps
        {
            RepositoryName = name,
            // Images are SHA-tagged and never overwritten (ADR 0007).
            ImageTagMutability = TagMutability.IMMUTABLE,
            LifecycleRules = [new LifecycleRule { MaxImageCount = 20, Description = "keep the most recent 20 images" }],
            RemovalPolicy = RemovalPolicy.RETAIN,
        });

    /// <summary>
    /// The role GitHub Actions assumes through OIDC, so no AWS key is ever stored in GitHub. It can
    /// push the two images, run the migration task, read service health and assume the CDK bootstrap
    /// roles - and little else. Everything it deploys, it deploys as those roles (ADR 0044).
    /// </summary>
    private Role DeployRole(Site site)
    {
        // An account holds one provider per URL; a fresh account has none.
        var gitHub = new OpenIdConnectProvider(this, "GitHub", new OpenIdConnectProviderProps
        {
            Url = "https://token.actions.githubusercontent.com",
            ClientIds = ["sts.amazonaws.com"],
        });

        var role = new Role(this, "DeployRole", new RoleProps
        {
            RoleName = $"{site.Prefix}-github-deploy",
            Description = "Assumed by GitHub Actions deploy jobs through OIDC",
            MaxSessionDuration = Duration.Hours(1),
            AssumedBy = new WebIdentityPrincipal(gitHub.OpenIdConnectProviderArn, new Dictionary<string, object>
            {
                ["StringEquals"] = new Dictionary<string, object>
                {
                    ["token.actions.githubusercontent.com:aud"] = "sts.amazonaws.com",
                    ["token.actions.githubusercontent.com:sub"] = site.GitHubSubject,
                },
            }),
        });

        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "AssumeCdkBootstrapRoles",
            Actions = ["sts:AssumeRole"],
            Resources = [$"arn:{Aws.PARTITION}:iam::{Account}:role/cdk-hnb659fds-*"],
        }));
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "EcrLogin",
            Actions = ["ecr:GetAuthorizationToken"],
            Resources = ["*"],
        }));
        ApiRepository.GrantPullPush(role);
        SsrRepository.GrantPullPush(role);
        // The workflow asks whether a tag is already pushed before building, and GrantPullPush does
        // not cover the asking: without this, the answer was always "no", every run rebuilt, and the
        // push into an immutable repository succeeded only while the rebuilt digest was identical.
        ApiRepository.Grant(role, "ecr:DescribeImages");
        SsrRepository.Grant(role, "ecr:DescribeImages");
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "RunTheMigrationTask",
            Actions = ["ecs:RunTask"],
            Resources = [$"arn:{Aws.PARTITION}:ecs:{Region}:{Account}:task-definition/{site.Prefix}-migrate:*"],
        }));
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "PassTheMigrationTaskRoles",
            Actions = ["iam:PassRole"],
            Resources =
            [
                $"arn:{Aws.PARTITION}:iam::{Account}:role/{site.Prefix}-migrate-task",
                $"arn:{Aws.PARTITION}:iam::{Account}:role/{site.Prefix}-migrate-execution",
            ],
        }));
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "ReadHealth",
            Actions = ["ecs:DescribeTasks", "ecs:DescribeServices", "elasticloadbalancing:DescribeTargetHealth"],
            Resources = ["*"],
        }));
        // The workflow reads the task subnets, the API security group and the target groups from
        // stack outputs rather than carrying copies of them, and prints the migration bundle's
        // log so a failed release says why. Reads only, on this environment's stacks and that one
        // log group.
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "ReadStackOutputs",
            Actions = ["cloudformation:DescribeStacks"],
            // The two stacks it reads, by name - not every stack of this environment's.
            Resources =
            [
                $"arn:{Aws.PARTITION}:cloudformation:{Region}:{Account}:stack/{site.StackName("Data")}/*",
                $"arn:{Aws.PARTITION}:cloudformation:{Region}:{Account}:stack/{site.StackName("App")}/*",
            ],
        }));
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "ReadTheMigrationLog",
            Actions = ["logs:FilterLogEvents", "logs:GetLogEvents", "logs:DescribeLogStreams"],
            Resources = [$"arn:{Aws.PARTITION}:logs:{Region}:{Account}:log-group:{site.LogGroup("migrate")}:*"],
        }));
        // Every deploy invalidates `/*`: a cached page names hashed bundles the new container no
        // longer has, because the bundles are served by the SSR container and not from S3 (ADR
        // 0044). Distributions are global, so the ARN has no Region; any distribution of this
        // account, since the one that exists is recreated on every resume with a new id.
        role.AddToPolicy(new PolicyStatement(new PolicyStatementProps
        {
            Sid = "InvalidateAfterADeploy",
            Actions = ["cloudfront:CreateInvalidation", "cloudfront:GetInvalidation"],
            Resources = [$"arn:{Aws.PARTITION}:cloudfront::{Account}:distribution/*"],
        }));

        return role;
    }
}
