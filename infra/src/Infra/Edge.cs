using Amazon.CDK;
using Amazon.CDK.AWS.CertificateManager;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Amazon.CDK.AWS.ElasticLoadBalancingV2;
using Constructs;
using MyVideoGameList.Server.Security;

namespace Infra;

/// <summary>
/// CloudFront in front of the balancer: one origin, and the distribution decides only what is cached
/// and what is forwarded; the balancer goes on routing between the two processes. What each setting
/// is for is ADR 0044's "CloudFront, and what it may believe"; what this phase added is ADR 0046.
/// Part of the application stack, because its origin is the balancer that stack creates and destroys.
/// </summary>
public sealed class Edge : Construct
{
    public Distribution Distribution { get; }

    public Edge(Construct scope, string id, Site site, ApplicationLoadBalancer alb, ICertificate certificate,
        string webAclArn, IKeyValueStore basicAuthStore, string originVerifyValue)
        : base(scope, id)
    {
        var origin = new LoadBalancerV2Origin(alb, new LoadBalancerV2OriginProps
        {
            ProtocolPolicy = OriginProtocolPolicy.HTTPS_ONLY,
            OriginSslProtocols = [OriginSslPolicy.TLS_V1_2],
            // Sixty rather than the default thirty: the API's own ceiling on an IGDB call is thirty
            // seconds (ADR 0034), and the reader should get the API's 502 that says what happened,
            // not CloudFront's 504 cutting in at the same moment.
            ReadTimeout = Duration.Seconds(60),
            // How the balancer knows a request came through this distribution and not through some
            // other (ADR 0046): its listener's rules require the header, and its default action is
            // a 403. The value is a Secrets Manager dynamic reference, resolved by CloudFormation.
            CustomHeaders = new Dictionary<string, string> { [site.OriginVerifyHeader] = originVerifyValue },
        });

        // One function on the viewer request of every behaviour, the default included, before the cache
        // is consulted, with two jobs (functions/viewer-request.js). It sends a request that arrived by
        // any name but the host's to the same address on the host, which is how production's www only
        // redirects (ADR 0066 §2). And where the site is behind it, it is the basic-auth door: on every
        // behaviour, since one without it is an open door, and before the cache, so cached pages are
        // behind it too. The credential is read from the store; it is nowhere in the repository.
        //
        // Where it has neither job - a site that is open (Site.BehindBasicAuth, ADR 0101) and answers
        // by one name - the function is still made and no behaviour names it. It and its reading of
        // the store are then one line from being the door again, and the Data stack's output that
        // carries the store goes on being read.
        var redirected = site.RedirectedHosts;
        var viewerRequest = new Function(this, "ViewerRequest", new FunctionProps
        {
            FunctionName = site.ViewerRequestFunctionName,
            Runtime = FunctionRuntime.JS_2_0,
            KeyValueStore = basicAuthStore,
            Code = FunctionCode.FromInline(ViewerRequestFunction(site)),
            Comment = $"Sends every other host to {site.Host}"
                + (site.BehindBasicAuth ? ", then HTTP basic authentication against the store's basic-auth key" : ""),
        });
        FunctionAssociation[] onEveryBehaviour = site.ViewerRequestRuns
            ? [new FunctionAssociation { EventType = FunctionEventType.VIEWER_REQUEST, Function = viewerRequest }]
            : [];

        // One cache policy for every cached page. The managed policies do not fit: CachingOptimized
        // has a minimum TTL of one second, and any minimum above zero makes CloudFront cache a
        // response the origin marked `private, no-store` - the root's fail-closed default (ADR 0013)
        // depends on a minimum of 0 - and the UseOriginCacheControlHeaders pair put every cookie in
        // the cache key, which gives each signed-in reader a private copy of a public page.
        var pages = new CachePolicy(this, "Pages", new CachePolicyProps
        {
            CachePolicyName = $"{site.Prefix}-pages",
            Comment = "Every cached page: the origin's Cache-Control decides, and only the query strings the pages read are in the key",
            // 0 is the only minimum at which no-store and private are honoured; 0 by default, so a
            // response that states no policy is not cached; a year at most, so CloudFront can serve
            // stale for the whole of the game page's day of stale-while-revalidate.
            MinTtl = Duration.Seconds(0),
            DefaultTtl = Duration.Seconds(0),
            MaxTtl = Duration.Days(365),
            // 0032's six browse parameters and 0067's `esrb`, `page` for a public profile, and React
            // Router's `_routes`, which a .data request carries once a route opts out of revalidation.
            // Nine of the ten names a cache policy holds by default; an eleventh needs a quota increase.
            QueryStringBehavior = CacheQueryStringBehavior.AllowList("search", "sort", "platform", "genre", "year", "minScore", "esrb", "page", "_routes"),
            // The server render reads no cookie and no header.
            HeaderBehavior = CacheHeaderBehavior.None(),
            CookieBehavior = CacheCookieBehavior.None(),
            EnableAcceptEncodingGzip = true,
            EnableAcceptEncodingBrotli = true,
        });

        // The home page's policy: the pages policy, with one cookie in the key - the flag the API sets
        // while a browser is signed in, which names nobody (ADR 0074, SignedInFlag on the server). Two
        // copies of `/` and of its .data, the visitor's and the signed-in reader's, each the same for
        // everybody it is served to; the session cookie is in no key. A cookie in the key travels to the
        // origin too, so the loader reads the flag and nothing else.
        var home = new CachePolicy(this, "Home", new CachePolicyProps
        {
            CachePolicyName = $"{site.Prefix}-home",
            Comment = "The home page and its .data: as the pages, and a copy each for a browser with and without the signed-in flag",
            MinTtl = Duration.Seconds(0),
            DefaultTtl = Duration.Seconds(0),
            MaxTtl = Duration.Days(365),
            // The home page reads no query string of its own. `_routes` is React Router's, which its .data
            // request carries once a route opts out of revalidation, as on the pages policy.
            QueryStringBehavior = CacheQueryStringBehavior.AllowList("_routes"),
            HeaderBehavior = CacheHeaderBehavior.None(),
            // SignedInFlag.CookieName on the server; the client's serverMirrors.test.ts holds this to it.
            CookieBehavior = CacheCookieBehavior.AllowList("mvgl_signed_in"),
            EnableAcceptEncodingGzip = true,
            EnableAcceptEncodingBrotli = true,
        });

        // React Router's lazy route discovery: before a client navigation to a route the page has not
        // seen, it asks `/__manifest?paths=…&version=…` for that route's modules. The server answers a
        // version other than its build's - or none - with a 204 telling the page to reload, and the page
        // reloads once and then fails the next navigation with "Unable to discover routes due to manifest
        // version mismatch". On the default behaviour neither parameter reached the origin, so every
        // undiscovered route failed that way. Both are in the key here, and so travel to the origin; an
        // answer is the same for everybody asking those paths of that build, which is why it is sent
        // public and immutable for a year, and a 204 states no policy and is never kept.
        var manifest = new CachePolicy(this, "Manifest", new CachePolicyProps
        {
            CachePolicyName = $"{site.Prefix}-manifest",
            Comment = "React Router's route manifest: keyed on the paths asked about and the build's version",
            MinTtl = Duration.Seconds(0),
            DefaultTtl = Duration.Seconds(0),
            MaxTtl = Duration.Days(365),
            QueryStringBehavior = CacheQueryStringBehavior.AllowList("paths", "version"),
            HeaderBehavior = CacheHeaderBehavior.None(),
            CookieBehavior = CacheCookieBehavior.None(),
            EnableAcceptEncodingGzip = true,
            EnableAcceptEncodingBrotli = true,
        });

        // The balancer's certificate is for the site's name, not for the balancer's own, and
        // CloudFront accepts an origin certificate that matches either the origin domain or the
        // forwarded Host - so every behaviour forwards Host, and one that forgot would answer 502.
        // No managed policy forwards only Host. Whatever is in the cache key travels as well.
        var hostOnly = new OriginRequestPolicy(this, "HostOnly", new OriginRequestPolicyProps
        {
            OriginRequestPolicyName = $"{site.Prefix}-host-only",
            Comment = "The Host header and nothing else; the cache key's query strings travel as well",
            HeaderBehavior = OriginRequestHeaderBehavior.AllowList("Host"),
            CookieBehavior = OriginRequestCookieBehavior.None(),
            QueryStringBehavior = OriginRequestQueryStringBehavior.None(),
        });

        // HSTS on the documents, which nothing gave it before: the API sends its own through UseHsts, and
        // the SSR server sends none (ADR 0112). The API's values, from the constants it reads too, so that
        // a page and the API it calls send the host one policy. On every behaviour, /api/* included, and
        // over the origin's where it sends one, so that whatever a browser is answered with by this
        // distribution, the policy in it is this one.
        //
        // HSTS and nothing else: no other security header, no custom header, no CORS, no removal. Above
        // all never Content-Security-Policy, which on a document names the nonce its render drew. A policy
        // that set, rewrote or removed it would part the header from the body it was drawn for, and every
        // page the edge served would run none of its scripts (ADR 0053 §2). dev-check.mjs holds a copy the
        // edge served to its own policy, which is the check that would see it (#437).
        var headers = new ResponseHeadersPolicy(this, "Headers", new ResponseHeadersPolicyProps
        {
            ResponseHeadersPolicyName = $"{site.Prefix}-headers",
            Comment = "HSTS as the API sends it, and nothing else: never Content-Security-Policy, which carries a document's nonce",
            SecurityHeadersBehavior = new ResponseSecurityHeadersBehavior
            {
                StrictTransportSecurity = new ResponseHeadersStrictTransportSecurity
                {
                    AccessControlMaxAge = Duration.Days(StrictTransport.MaxAgeDays),
                    IncludeSubdomains = StrictTransport.IncludeSubDomains,
                    Preload = StrictTransport.Preload,
                    Override = true,
                },
            },
        });

        // Every behaviour is made here, so none can be added without the headers policy, the function or
        // the redirect to HTTPS.
        BehaviorOptions Behaviour(ICachePolicy cache, IOriginRequestPolicy originRequest, AllowedMethods? methods = null) => new()
        {
            Origin = origin,
            ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
            AllowedMethods = methods ?? AllowedMethods.ALLOW_GET_HEAD,
            CachePolicy = cache,
            OriginRequestPolicy = originRequest,
            ResponseHeadersPolicy = headers,
            FunctionAssociations = onEveryBehaviour,
        };

        // Nothing per-user is cached, by an explicit behaviour rather than by the origin's header
        // alone (ADR 0013), with every viewer header, cookie and query string forwarded. The patterns
        // end in `*` with no slash before it, because React Router 8 asks for `/lists.data`, not
        // `/lists/...`: with a slash, the .data request would fall through to the cached default.
        var uncached = Behaviour(CachePolicy.CACHING_DISABLED, OriginRequestPolicy.ALL_VIEWER);
        var behaviours = new Dictionary<string, IBehaviorOptions>
        {
            // Every write goes here, and this is the one behaviour that allows anything but GET and
            // HEAD. AllViewer is what carries X-MVGL-Request across (ADR 0033): without it every
            // write is a 403 that looks like an application bug. No CORS policy, here or anywhere.
            ["/api/*"] = Behaviour(CachePolicy.CACHING_DISABLED, OriginRequestPolicy.ALL_VIEWER, AllowedMethods.ALLOW_ALL),
            // The hashed bundles, which the SSR server sends immutable for a year (server/serve.ts).
            ["/assets/*"] = Behaviour(CachePolicy.CACHING_OPTIMIZED, hostOnly),
            // The home page alone: no wildcard, so the root and nothing under it, which the distribution
            // can match because it names no default root object. And its .data, which React Router 8 asks
            // for as `/_.data` on a navigation to it: keyed on the flag too, since a navigation made before
            // `/api/auth/me` has answered knows no more than a page load does (ADR 0074).
            ["/"] = Behaviour(home, hostOnly),
            ["/_.data"] = Behaviour(home, hostOnly),
            // The route manifest, by its exact path: React Router 8's default `manifestPath`.
            ["/__manifest"] = Behaviour(manifest, hostOnly),
            ["/lists*"] = uncached,
            ["/wishlist*"] = uncached,
            ["/user*"] = uncached,
            ["/news*"] = uncached,
            ["/import*"] = uncached,
            ["/admin*"] = uncached,
            ["/calendar*"] = uncached,
        };

        Distribution = new Distribution(this, "Distribution", new DistributionProps
        {
            Comment = site.Host,
            // The host, and the names that only redirect to it, which the certificate covers too.
            DomainNames = [site.Host, .. redirected],
            Certificate = certificate,
            MinimumProtocolVersion = SecurityPolicyProtocol.TLS_V1_2_2021,
            HttpVersion = HttpVersion.HTTP2_AND_3,
            PriceClass = PriceClass.PRICE_CLASS_100,
            // The web ACL: an address over its limit is answered 429, before the basic-auth function and
            // before the cache, so a 401 and an edge hit count too (ADR 0098), and a game page is given only to
            // a browser that answered a challenge (ADR 0119) or a crawler it lets by (ADR 0120). Its ARN, as
            // AWS WAF's current version asks; the ACL lives in us-east-1, in WafStack.
            WebAclId = webAclArn,
            // `/games`, `/games/{id}`, `/u/*`, robots.txt, the sitemaps, every 404, and their .data forms,
            // the home page's included: each cached for exactly what @/lib/cache says, and nothing else.
            DefaultBehavior = Behaviour(pages, hostOnly),
            AdditionalBehaviors = behaviours,
            // For a cached behaviour CloudFront keeps a 404, a 414 and the 500 to 504 family for at
            // least an "error caching minimum TTL" of ten seconds, whatever the origin said - so a
            // `private, no-store` 502 would be served from the edge for ten seconds, against the
            // rule that caching a failure outlives the failure. 0 for the server errors, and nothing
            // else changes: no error page, no status rewrite. 404 is left alone: the origin gives it
            // s-maxage=60, and it must stay a real 404.
            ErrorResponses = new[] { 500, 502, 503, 504 }
                .Select(status => new ErrorResponse { HttpStatus = status, Ttl = Duration.Seconds(0) })
                .ToArray(),
        });
    }

    /// <summary>
    /// The viewer-request function's source, read from beside the built assembly, with what it has to
    /// know about the environment put in place of its tokens: the host it redirects every other name
    /// to, which is the one the certificate and the records are made for; whether it is the basic-auth
    /// door as well; and the environment's name, for the door's realm. Each is written once, in
    /// <c>Site</c>.
    /// </summary>
    private static string ViewerRequestFunction(Site site)
    {
        // With one kind of line ending, whatever the checkout has: the pipeline deploys from Linux and a
        // resume from the owner's machine, and a function whose text differed between them would be
        // published again by each in turn.
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "functions", "viewer-request.js"))
            .ReplaceLineEndings("\n");
        var values = new Dictionary<string, string>
        {
            ["__CANONICAL_HOST__"] = site.Host,
            ["__BASIC_AUTH__"] = site.BehindBasicAuth ? "on" : "off",
            ["__ENV__"] = site.Env,
        };

        foreach (var (token, value) in values)
        {
            // A token that is gone is a function that redirects to nothing, or a door that cannot be
            // told to shut: refuse to synthesise it.
            if (!source.Contains(token, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"viewer-request.js no longer carries {token}.");
            }

            source = source.Replace(token, value, StringComparison.Ordinal);
        }

        return source;
    }
}
