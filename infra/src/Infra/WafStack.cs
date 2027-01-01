using Amazon.CDK;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.WAFv2;
using Constructs;

namespace Infra;

/// <summary>
/// The web ACL on the distribution, alone in a stack in <c>us-east-1</c>, the only Region a CloudFront
/// web ACL can be made in. An address that sends more than <see cref="RequestsPerFiveMinutes"/> requests the
/// first rule counts in five minutes is answered 429 until it slows down, so that no one address can spend
/// the four IGDB calls a second the whole site shares (ADR 0098). The rest are for the crawler that comes from
/// hundreds of addresses: a game page is given only to a browser that has answered a silent challenge
/// (ADR 0119), to a search engine AWS WAF has verified, and to what draws a link's preview (ADR 0120), and each
/// search engine is given only so many (ADR 0122). Everything else is allowed.
/// </summary>
/// <remarks>
/// A stack of its own, beside <c>EdgeCert</c> rather than in it, because it bills by the hour and
/// <c>EdgeCert</c> is long-lived: <c>scripts/dev-env.mjs</c> deploys it just before <c>App</c> on a
/// resume and destroys it after <c>App</c> on a park, since the distribution holds the ACL and AWS WAF
/// refuses to delete an ACL something still uses. The application stack reads its ARN the way it reads
/// the certificate, as a weak cross-region reference, so the pipeline's <c>App</c> deploy needs nothing
/// new; the pipeline never deploys this stack (ADR 0098 §3).
/// </remarks>
public sealed class WafStack : Stack
{
    /// <summary>
    /// How many requests one address may send in <see cref="WindowSeconds"/> before the rule answers 429.
    /// </summary>
    /// <remarks>
    /// Counted from a local run on 2026-11-15 (ADR 0098 §1). What the rule counts is every request but
    /// <see cref="UncountedPrefix"/> and <see cref="UncountedPath"/>: a document, a <c>.data</c>, an
    /// <c>/api/</c> call, the icon.
    /// <list type="bullet">
    /// <item>A game page loaded afresh, signed in: about 13 - the document, eleven API calls, the icon.
    /// The home page: about 11. Any page signed out: about 3.</item>
    /// <item>A move to a game page inside the site: about 6 - its <c>.data</c> and five API calls.</item>
    /// <item>Brisk browsing, a game page every ten seconds: 30 pages x 6 = 180 in five minutes.</item>
    /// <item>Twenty search results opened in tabs at once: 20 x 13 = 260.</item>
    /// <item>Two people behind one address at an ordinary pace, a page every twenty to thirty seconds:
    /// about 180 to 240 between them.</item>
    /// </list>
    /// And the other side: IGDB allows four calls a second, 1,200 in five minutes, for the whole site.
    /// A game page the API has not seen lately costs three (the game, its completion times, its related
    /// games), a browse or a search page one, and anything the edge or the API has kept none. So 300
    /// requests can spend at most 900, and only by asking for nothing but games nobody has looked at:
    /// one call in four is always somebody else's. An office or a school behind one address does not
    /// fit; that is production's question, and #447's load check measures where the budget really runs
    /// out and tunes this.
    /// </remarks>
    public const int RequestsPerFiveMinutes = 300;

    /// <summary>The window the rule counts over, in seconds: AWS WAF's default, and what the limit is written for.</summary>
    public const int WindowSeconds = 300;

    /// <summary>The rule's name, and the name of its metrics, the <c>Rule</c> dimension.</summary>
    public const string RuleName = "requests-per-address";

    /// <summary>The path prefix the rule does not count: the hashed bundles, dozens to a page load.</summary>
    public const string UncountedPrefix = "/assets/";

    /// <summary>
    /// React Router's route manifest, which the rule does not count either. It costs IGDB nothing, and a
    /// refusal of it would be a plain error rather than a 429 the page can tell apart: route discovery
    /// throws <c>Error("429 ")</c> where a <c>.data</c> request throws a route error with the status, so
    /// the page would say something failed on our side (ADR 0098 §1). Left alone, a refused reader's
    /// next move fails on its <c>.data</c>, which says what happened.
    /// </summary>
    public const string UncountedPath = "/__manifest";

    /// <summary>The challenge's name, and the name of its metrics, the <c>Rule</c> dimension.</summary>
    public const string ChallengeRuleName = "challenge-game-pages";

    /// <summary>
    /// The paths the challenge is for: a game page's two tabs, as documents. Anchored at both ends, because
    /// a move inside the site asks for <c>/games/12.data</c>, and a <c>fetch</c> cannot run a challenge: it
    /// would be handed a 202 with nothing in it, and the page would fail (ADR 0119 §2).
    /// </summary>
    /// <remarks>
    /// Matched once the path is decoded and in lower case, and with any slashes after it, because React Router
    /// serves <c>/Games/%31%32//</c> as it serves <c>/games/12</c>. The digits are all an id can be: the page's
    /// loader answers any other spelling of a number with a 404.
    /// </remarks>
    public const string ChallengedPaths = "^/games/[0-9]+(/yours)?/*$";

    /// <summary>The name of the rule that runs Bot Control over a game page's requests, and of its metrics.</summary>
    public const string BotControlRuleName = "bot-control";

    /// <summary>
    /// The name of the rule that counts whoever calls itself a search engine and is not verified as one, and of
    /// its metrics. It refuses nobody: it is how a name that is lied about shows, and how AWS WAF failing to
    /// know a real one would (ADR 0120 §2).
    /// </summary>
    public const string UnverifiedCrawlersRuleName = "unverified-search-crawlers";

    /// <summary>The name of the rule that bounds what is let by as Discord's preview, and of its metrics.</summary>
    public const string DiscordRuleName = "discord-previews";

    /// <summary>
    /// How a search engine's crawler names itself in <c>User-Agent</c>, in lower case: the four of
    /// <see cref="SearchEngines"/> that crawl. Anything can give one of these. A deployment lets them by on it
    /// alone only where <see cref="Site.TrustsCrawlerNames"/>.
    /// </summary>
    public const string SearchCrawlers = "(googlebot|bingbot|applebot|duckduckbot)/";

    /// <summary>
    /// The search engines the challenge lets by once Bot Control has verified them, by the names it labels them
    /// with. The challenge's 202 carries neither the page nor its <c>noindex</c>, so a search engine held at it
    /// can neither list a game page nor be told not to (ADR 0119 §4).
    /// </summary>
    /// <remarks>
    /// Names, and not Bot Control's <c>search_engine</c> category, which on 28 December 2026 also held PetalBot,
    /// Sogou and DataForSEO's crawler: verified, and nobody this site needs to spend IGDB's calls on. The last is
    /// Search Console's, which fetches a page when its owner asks how Google sees it.
    /// </remarks>
    public static readonly string[] SearchEngines = ["googlebot", "bingbot", "applebot", "duckduckbot", "google_inspection_tool"];

    /// <summary>
    /// The link previews the challenge lets by once Bot Control has verified them, by the names it labels them
    /// with: Facebook's, X's, LinkedIn's and Telegram's, each of which fetches a page when somebody posts a link
    /// to it. Names here too, because Bot Control's <c>social_media</c> category also holds Pinterest's crawler,
    /// which walks sites to index them.
    /// </summary>
    public static readonly string[] LinkPreviews = ["facebook", "twitter", "linkedin", "telegram"];

    /// <summary>
    /// How many requests for game pages, from everywhere together, may call themselves Discord's preview in
    /// <see cref="WindowSeconds"/>. AWS WAF knows its name and cannot verify it, so past this it is challenged
    /// as anything else is. Discord fetches a link once for everybody who sees it, and thirty pages are ninety
    /// IGDB calls of the 1,200 that five minutes allow (ADR 0120 §3).
    /// </summary>
    public const int DiscordPreviewsPerFiveMinutes = 30;

    /// <summary>The name of the rule that bounds how fast each search engine reads game pages, and of its metrics.</summary>
    public const string SearchEnginePaceRuleName = "pages-per-search-engine";

    /// <summary>
    /// How many game pages each verified search engine may ask for in <see cref="WindowSeconds"/> before it is
    /// answered 429. Half of the 120 the API lets all game pages read from IGDB in that time
    /// (<c>GamePageShare</c>: one every two and a half seconds), so that one of them in a hurry leaves the other
    /// half to readers. Applebot asked for up to 126, and readers were refused (ADR 0122).
    /// </summary>
    public const int PagesPerSearchEnginePerFiveMinutes = 60;

    /// <summary>What every label of Bot Control's begins with.</summary>
    private const string BotLabel = "awswaf:managed:aws:bot-control:bot:";

    /// <summary>
    /// How long a browser that answered is not asked again, in seconds: a day. AWS WAF's default is five
    /// minutes, and its range is five minutes to three days. A crawler that can answer once can answer
    /// again, so a short time would cost only readers (ADR 0119 §3).
    /// </summary>
    public const int ChallengeImmunitySeconds = 86_400;

    private const string ResponseBodyKey = "rate-limited";

    /// <summary>What the refusal's <c>Retry-After</c> says, in seconds.</summary>
    private const string RetryAfterSeconds = "60";

    /// <summary>
    /// What a refused request is answered with. HTML, because the reader most likely to meet it is a
    /// person, and a person meets it as a page they asked for: twenty tabs opened at once are twenty
    /// documents. The client does not read it: a <c>.data</c> request or an <c>/api/</c> call answered 429
    /// by anything but the API is shown the client's own sentence for it (<c>RATE_LIMITED</c> in
    /// <c>@/lib/api</c>), so nothing here has to be <c>ProblemDetails</c> (ADR 0098 §4). Never a sentence
    /// that says something failed on our side, and nothing loaded from anywhere: it is all inline.
    /// </summary>
    private const string ResponseBody =
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">"
        + "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"robots\" content=\"noindex\">"
        + "<title>Too many requests - MyVideoGameList</title>"
        + "<style>:root{color-scheme:light dark;font-family:system-ui,sans-serif;line-height:1.5}"
        + "body{max-width:34rem;margin:15vh auto;padding:0 1rem}</style></head><body>"
        + "<h1>Too many requests</h1>"
        + "<p>MyVideoGameList has had more requests from your network address in the last few minutes than one "
        + "person browsing would send. Wait a few minutes, then reload the page.</p>"
        + "<p>Several people sharing one connection can do this between them without anybody doing anything wrong.</p>"
        + "</body></html>";

    /// <summary>The ACL's ARN, which the distribution names as its <c>WebACLId</c>.</summary>
    public string WebAclArn { get; }

    public WafStack(Construct scope, string id, IStackProps props, Site site) : base(scope, id, props)
    {
        var acl = new CfnWebACL(this, "WebAcl", new CfnWebACLProps
        {
            Name = site.WebAclName,
            // AWS WAF's pattern for a description admits letters, digits, spaces and + = : # @ / - , . and
            // nothing else: no parentheses, no apostrophe.
            Description = $"A rate-based rule and a challenge on game pages for {site.Host}, ADR 0098, 0119, 0120 and 0122",
            Scope = "CLOUDFRONT",
            DefaultAction = new CfnWebACL.DefaultActionProperty { Allow = new CfnWebACL.AllowActionProperty() },
            VisibilityConfig = Visibility(site.WebAclName),
            CustomResponseBodies = new Dictionary<string, object>
            {
                [ResponseBodyKey] = new CfnWebACL.CustomResponseBodyProperty
                {
                    ContentType = "TEXT_HTML",
                    Content = ResponseBody,
                },
            },
            Rules = new object[] { RateRule(), BotControlRule(), UnverifiedCrawlersRule(), DiscordRule(), SearchEnginePaceRule(), ChallengeRule(site) },
        });

        // What the rule refused, for two weeks or until a park, whichever comes first: AWS WAF keeps its
        // sampled requests for three hours, and the address a refusal was for is the one thing worth
        // reading afterwards. The name has to start aws-waf-logs-, and the group has to be in the ACL's
        // Region. Destroyed with the stack, because a resume makes the stack again with the same name.
        var logGroup = new LogGroup(this, "WebAclLog", new LogGroupProps
        {
            LogGroupName = site.WebAclLogGroup,
            Retention = RetentionDays.TWO_WEEKS,
            RemovalPolicy = RemovalPolicy.DESTROY,
        });
        var logging = new CfnLoggingConfiguration(this, "WebAclLogging", new CfnLoggingConfigurationProps
        {
            ResourceArn = acl.AttrArn,
            // The group's ARN in the form AWS WAF's guide gives, ending in the group's name. CDK's
            // LogGroupArn ends in ":*" instead.
            LogDestinationConfigs =
            [
                FormatArn(new ArnComponents
                {
                    Service = "logs",
                    Resource = "log-group",
                    ResourceName = site.WebAclLogGroup,
                    ArnFormat = ArnFormat.COLON_RESOURCE_NAME,
                }),
            ],
            // A refused request's credentials are never written: the basic-auth pair, while the door is
            // on, and the session cookie. Nor its query string, or the Referer that repeats a page's:
            // a search can be an email address, which is why no log line of ours carries either
            // (CLAUDE.md). The path, the address and the rule are what a refusal is read by.
            RedactedFields = new object[]
            {
                new CfnLoggingConfiguration.FieldToMatchProperty { SingleHeader = new Dictionary<string, object> { ["Name"] = "authorization" } },
                new CfnLoggingConfiguration.FieldToMatchProperty { SingleHeader = new Dictionary<string, object> { ["Name"] = "cookie" } },
                new CfnLoggingConfiguration.FieldToMatchProperty { SingleHeader = new Dictionary<string, object> { ["Name"] = "referer" } },
                new CfnLoggingConfiguration.FieldToMatchProperty { QueryString = new Dictionary<string, object>() },
            },
            // Only what a rule blocked or counted: an allowed request is the site working, and logging
            // every one would cost more than the ACL does. Nor a challenge, which a crawler is handed by the
            // hundred thousand a day; the rule's metrics count them (ADR 0119 §5).
            LoggingFilter = new Dictionary<string, object>
            {
                ["DefaultBehavior"] = "DROP",
                ["Filters"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["Behavior"] = "KEEP",
                        ["Requirement"] = "MEETS_ANY",
                        ["Conditions"] = new object[]
                        {
                            new Dictionary<string, object> { ["ActionCondition"] = new Dictionary<string, object> { ["Action"] = "BLOCK" } },
                            new Dictionary<string, object> { ["ActionCondition"] = new Dictionary<string, object> { ["Action"] = "COUNT" } },
                        },
                    },
                },
            },
        });
        logging.Node.AddDependency(logGroup);

        WebAclArn = acl.AttrArn;

        // For people and scripts, as EdgeCert's CertificateArn is: dev-check.mjs compares it with the
        // distribution's WebACLId. The reference App reads is an output CDK adds beside it.
        _ = new CfnOutput(this, "WebAclArn", new CfnOutputProps { Value = acl.AttrArn });
    }

    /// <summary>
    /// An address past the limit is answered 429 (ADR 0098). First, because a challenge a client has not
    /// answered ends the evaluation there: behind it, a flood of unanswered challenges would never be counted.
    /// </summary>
    private static CfnWebACL.RuleProperty RateRule() => new()
    {
        Name = RuleName,
        Priority = 0,
        Action = new CfnWebACL.RuleActionProperty
        {
            Block = new CfnWebACL.BlockActionProperty
            {
                // 429, not AWS WAF's 403: a 403 says "you may not", which is not true, and
                // the client knows a 429 for what it is (ADR 0098 §4).
                CustomResponse = new CfnWebACL.CustomResponseProperty
                {
                    ResponseCode = 429,
                    CustomResponseBodyKey = ResponseBodyKey,
                    // So that the client waits rather than asking again within seconds: the
                    // navbar's search holds for a 429's Retry-After, up to its own thirty
                    // seconds, and five without one. A minute is a guess at how soon the rate
                    // falls back under the limit; AWS says only that it checks every ten.
                    ResponseHeaders = new object[]
                    {
                        new CfnWebACL.CustomHTTPHeaderProperty { Name = "Retry-After", Value = RetryAfterSeconds },
                    },
                },
            },
        },
        Statement = new CfnWebACL.StatementProperty
        {
            RateBasedStatement = new CfnWebACL.RateBasedStatementProperty
            {
                Limit = RequestsPerFiveMinutes,
                EvaluationWindowSec = WindowSeconds,
                // The address the request came from, never X-Forwarded-For: the viewer
                // writes that header, so keying on it would let every request choose its
                // own bucket. With the ACL on the distribution itself, that address is the
                // one that connected to CloudFront: the viewer's, or their network's. AWS
                // does not say so in as many words; the next resume's burst shows it
                // (ADR 0098 §5).
                AggregateKeyType = "IP",
                // Every request but the bundles and the route manifest.
                ScopeDownStatement = new CfnWebACL.StatementProperty
                {
                    NotStatement = new CfnWebACL.NotStatementProperty
                    {
                        Statement = new CfnWebACL.StatementProperty
                        {
                            OrStatement = new CfnWebACL.OrStatementProperty
                            {
                                Statements = new object[]
                                {
                                    PathIs("STARTS_WITH", UncountedPrefix),
                                    PathIs("EXACTLY", UncountedPath),
                                },
                            },
                        },
                    },
                },
            },
        },
        VisibilityConfig = Visibility(RuleName),
    };

    /// <summary>
    /// AWS WAF's Bot Control at its common level, over game pages alone, which labels a request with the bot it
    /// comes from and whether that is proved. The labels are all it is here for: the rules after it read them.
    /// </summary>
    /// <remarks>
    /// Counted as a group, so that nothing it matches is refused by it, whatever rules AWS adds. It stops at the
    /// first of its rules that matches, and none of them matches a verified search engine, which gets its labels
    /// all the same. AWS's default version, unpinned: it has known every bot named here since its first.
    /// </remarks>
    private static CfnWebACL.RuleProperty BotControlRule() => new()
    {
        Name = BotControlRuleName,
        Priority = 1,
        OverrideAction = new CfnWebACL.OverrideActionProperty { Count = new Dictionary<string, object>() },
        Statement = new CfnWebACL.StatementProperty
        {
            ManagedRuleGroupStatement = new CfnWebACL.ManagedRuleGroupStatementProperty
            {
                VendorName = "AWS",
                Name = "AWSManagedRulesBotControlRuleSet",
                ManagedRuleGroupConfigs = new object[]
                {
                    new CfnWebACL.ManagedRuleGroupConfigProperty
                    {
                        AwsManagedRulesBotControlRuleSet = new CfnWebACL.AWSManagedRulesBotControlRuleSetProperty { InspectionLevel = "COMMON" },
                    },
                },
                ScopeDownStatement = AGamePage(),
            },
        },
        VisibilityConfig = Visibility(BotControlRuleName),
    };

    /// <summary>Counts a game page asked for in a search engine's name by a client that is not verified as one.</summary>
    private static CfnWebACL.RuleProperty UnverifiedCrawlersRule() => new()
    {
        Name = UnverifiedCrawlersRuleName,
        Priority = 2,
        Action = new CfnWebACL.RuleActionProperty { Count = new CfnWebACL.CountActionProperty() },
        Statement = All(AGamePage(), NamedAsASearchCrawler(), Not(Verified(SearchEngines))),
        VisibilityConfig = Visibility(UnverifiedCrawlersRuleName),
    };

    /// <summary>
    /// Past <see cref="DiscordPreviewsPerFiveMinutes"/>, from every address together, a request that calls itself
    /// Discord's preview is challenged like any other. Under it, <see cref="ChallengeRule"/> lets it by.
    /// </summary>
    private static CfnWebACL.RuleProperty DiscordRule() => new()
    {
        Name = DiscordRuleName,
        Priority = 3,
        Action = new CfnWebACL.RuleActionProperty { Challenge = new CfnWebACL.ChallengeActionProperty() },
        Statement = new CfnWebACL.StatementProperty
        {
            RateBasedStatement = new CfnWebACL.RateBasedStatementProperty
            {
                Limit = DiscordPreviewsPerFiveMinutes,
                EvaluationWindowSec = WindowSeconds,
                // One count for everybody, since the crawl this is for sends four requests from an address.
                AggregateKeyType = "CONSTANT",
                ScopeDownStatement = All(AGamePage(), Labelled("name:discordbot")),
            },
        },
        VisibilityConfig = Visibility(DiscordRuleName),
    };

    /// <summary>
    /// Past <see cref="PagesPerSearchEnginePerFiveMinutes"/>, a verified search engine is answered 429 until it
    /// slows down. Under it, <see cref="ChallengeRule"/> lets it by.
    /// </summary>
    /// <remarks>
    /// A block, where <see cref="DiscordRule"/> challenges: a crawler cannot answer a challenge, and a 429 is what
    /// tells a search engine to slow its crawl. With no body, since nobody but a crawler is sent it. Only verified
    /// ones are counted, so that a crawler that takes Google's name cannot spend Google's count.
    /// </remarks>
    private static CfnWebACL.RuleProperty SearchEnginePaceRule() => new()
    {
        Name = SearchEnginePaceRuleName,
        Priority = 4,
        Action = new CfnWebACL.RuleActionProperty
        {
            Block = new CfnWebACL.BlockActionProperty
            {
                CustomResponse = new CfnWebACL.CustomResponseProperty
                {
                    ResponseCode = 429,
                    ResponseHeaders = new object[]
                    {
                        new CfnWebACL.CustomHTTPHeaderProperty { Name = "Retry-After", Value = RetryAfterSeconds },
                    },
                },
            },
        },
        Statement = new CfnWebACL.StatementProperty
        {
            RateBasedStatement = new CfnWebACL.RateBasedStatementProperty
            {
                Limit = PagesPerSearchEnginePerFiveMinutes,
                EvaluationWindowSec = WindowSeconds,
                // A count for each name Bot Control labels, whatever address it comes from, so that one search
                // engine's burst never refuses another.
                AggregateKeyType = "CUSTOM_KEYS",
                CustomKeys = new object[]
                {
                    new CfnWebACL.RateBasedStatementCustomKeyProperty
                    {
                        LabelNamespace = new CfnWebACL.RateLimitLabelNamespaceProperty { Namespace = BotLabel + "name:" },
                    },
                },
                // Written out rather than All(AGamePage(), Verified(SearchEngines)): AWS WAF refuses an AND
                // directly inside an AND, at the deploy and not at the synthesis.
                ScopeDownStatement = All(AGamePage(), Labelled("verified"), Named(SearchEngines)),
            },
        },
        VisibilityConfig = Visibility(SearchEnginePaceRuleName),
    };

    /// <summary>
    /// A game page asked for as a document is given to a browser that holds a token from AWS WAF's silent
    /// challenge, and any other client is answered with the challenge, a 202, instead (ADR 0119), but for a
    /// verified search engine and what draws a link's preview (ADR 0120).
    /// </summary>
    /// <remarks>
    /// Whatever the method. AWS says to challenge only a <c>GET</c>, since nothing else can run what it is
    /// answered with, but no browser asks for a game page any other way, and a <c>HEAD</c> costs the same three
    /// IGDB calls. A token still good is not a verdict, as a rule's match usually is: AWS WAF goes on to
    /// whatever rules follow, and allows the request when none objects.
    /// </remarks>
    private static CfnWebACL.RuleProperty ChallengeRule(Site site)
    {
        CfnWebACL.StatementProperty[] letBy = [Verified(SearchEngines), Verified(LinkPreviews), Labelled("name:discordbot")];
        return new CfnWebACL.RuleProperty
        {
            Name = ChallengeRuleName,
            Priority = 5,
            Action = new CfnWebACL.RuleActionProperty { Challenge = new CfnWebACL.ChallengeActionProperty() },
            ChallengeConfig = new CfnWebACL.ChallengeConfigProperty
            {
                ImmunityTimeProperty = new CfnWebACL.ImmunityTimePropertyProperty { ImmunityTime = ChallengeImmunitySeconds },
            },
            Statement = All(AGamePage(), Not(Any(site.TrustsCrawlerNames ? [.. letBy, NamedAsASearchCrawler()] : letBy))),
            VisibilityConfig = Visibility(ChallengeRuleName),
        };
    }

    /// <summary>A game page's two tabs, asked for as documents, however the path is spelled.</summary>
    private static CfnWebACL.StatementProperty AGamePage() => new()
    {
        RegexMatchStatement = new CfnWebACL.RegexMatchStatementProperty
        {
            FieldToMatch = new CfnWebACL.FieldToMatchProperty { UriPath = new Dictionary<string, object>() },
            RegexString = ChallengedPaths,
            TextTransformations = Transformed("URL_DECODE", "LOWERCASE"),
        },
    };

    /// <summary>A request that gives a search engine's name, which is no proof that it comes from one.</summary>
    private static CfnWebACL.StatementProperty NamedAsASearchCrawler() => new()
    {
        RegexMatchStatement = new CfnWebACL.RegexMatchStatementProperty
        {
            FieldToMatch = new CfnWebACL.FieldToMatchProperty
            {
                SingleHeader = new Dictionary<string, object> { ["Name"] = "user-agent" },
            },
            RegexString = SearchCrawlers,
            TextTransformations = Transformed("LOWERCASE"),
        },
    };

    /// <summary>One of <paramref name="names"/>, whose address Bot Control has checked against its owner's.</summary>
    private static CfnWebACL.StatementProperty Verified(string[] names) =>
        All(Labelled("verified"), Named(names));

    /// <summary>One of <paramref name="names"/> as Bot Control labels it, verified or not.</summary>
    private static CfnWebACL.StatementProperty Named(string[] names) =>
        Any([.. names.Select(name => Labelled($"name:{name}"))]);

    /// <summary>A request Bot Control gave a label, which only a rule after it can read.</summary>
    private static CfnWebACL.StatementProperty Labelled(string label) => new()
    {
        LabelMatchStatement = new CfnWebACL.LabelMatchStatementProperty { Scope = "LABEL", Key = BotLabel + label },
    };

    private static CfnWebACL.StatementProperty All(params CfnWebACL.StatementProperty[] statements) =>
        new() { AndStatement = new CfnWebACL.AndStatementProperty { Statements = statements } };

    private static CfnWebACL.StatementProperty Any(params CfnWebACL.StatementProperty[] statements) =>
        new() { OrStatement = new CfnWebACL.OrStatementProperty { Statements = statements } };

    private static CfnWebACL.StatementProperty Not(CfnWebACL.StatementProperty statement) =>
        new() { NotStatement = new CfnWebACL.NotStatementProperty { Statement = statement } };

    /// <summary>What is done to the part of a request a rule reads, in this order, before it is matched.</summary>
    private static object[] Transformed(params string[] types) =>
        [.. types.Select((type, i) => new CfnWebACL.TextTransformationProperty { Priority = i, Type = type })];

    /// <summary>A request whose path, as sent, matches <paramref name="value"/> in the way <paramref name="how"/> says.</summary>
    private static CfnWebACL.StatementProperty PathIs(string how, string value) => new()
    {
        ByteMatchStatement = new CfnWebACL.ByteMatchStatementProperty
        {
            FieldToMatch = new CfnWebACL.FieldToMatchProperty { UriPath = new Dictionary<string, object>() },
            PositionalConstraint = how,
            SearchString = value,
            TextTransformations = Transformed("NONE"),
        },
    };

    /// <summary>Metrics and sampled requests, named after the rule or the ACL.</summary>
    private static CfnWebACL.VisibilityConfigProperty Visibility(string metricName) => new()
    {
        CloudWatchMetricsEnabled = true,
        SampledRequestsEnabled = true,
        MetricName = metricName,
    };
}
