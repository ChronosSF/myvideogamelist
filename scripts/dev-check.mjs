/*
 * dev-check.mjs — the acceptance test for a deployed environment, through the distribution. Dev's
 * by default; production's with --env prod (ADR 0103).
 *
 * The walkthrough's Phase 11 list as a program, to run after any change to the stacks and after
 * every resume (ADR 0044, 0046). Everything is asked of the site the way a browser would ask it -
 * https://<env>.myvideogamelist.net, or the domain itself for production - so a pass means the whole
 * chain answered: CloudFront, the viewer-request function, the balancer, and the two processes.
 *
 *   node scripts/dev-check.mjs [--env dev] [--game <igdb id>] [--limiter] [--profile mvgl-dev]
 *
 * Without MVGL_<ENV>_BASIC_AUTH (MVGL_DEV_BASIC_AUTH for dev) it checks only what needs no
 * credential: that the door is on, that the three exempt paths answer, that plain HTTP redirects,
 * and that a name which only redirects does. With the pair as `user:password` it checks the rest: health, that both
 * processes answer the commit that was deployed, the crawler headers, SITE_URL, every route's
 * Cache-Control and the HSTS every document carries, that the cache hits where it should and never where it must not, that a page the edge
 * serves from its cache runs its scripts by the nonce in the policy it was served with, that a 404 is a
 * 404, and that the write guard survives the edge; with --limiter, that the eleventh wrong password
 * is a 429, at the cost of the caller's own login
 * budget for five minutes. Prints one line per check and exits 1 if any failed. Nothing here
 * writes anything anywhere: the one POST that reaches the API is a sign-out by nobody.
 *
 * A site deployed open (ADR 0101) asks nobody for the pair, so there the whole list runs without
 * it and the pair, if set, is never sent. Which the site is, it is asked: /healthz with no
 * credentials is a 401 behind basic auth and a 200 without. Whether that is what was meant is the
 * App stack's BasicAuth output, read when the profile is signed in, and a site that disagrees with
 * its stack fails the first check.
 *
 * With the environment's AWS profile signed in (--profile, mvgl-<env> by default), it first asks AWS,
 * read only, whether the edge's web ACL is on the distribution, holds the rules it should and logs what
 * it refuses (ADR 0098, 0119), and which records the edge certificate is validated by, which it then asks
 * public DNS for: the certificate is renewed only while they are there (ADR 0103 §3). It asks whether the
 * balancer is internal, which is what keeps everybody but the distribution from it (ADR 0121). It also asks ECS
 * which image tag each service runs, and holds /version and /api/version to it (ADR 0059). Without the
 * profile those checks are skipped, and the run says so. Every request this script sends through the
 * distribution is counted, and when the rule's limit is known the last check
 * is that the run stayed under half of it, which leaves the rest for whoever runs it to browse with
 * from the same address. Behind basic auth a run sends 48 such requests with the pair, 59 with
 * --limiter, and 9 without; of an open site, 47, or 58 with --limiter. Production's has www to ask about:
 * one more of each.
 *
 * A game page is behind the web ACL's challenge (ADR 0119), and this script is refused one, not being a
 * browser. So it checks that it is, reads the page's cache policy from the .data a move inside the site
 * asks for, which no challenge is on, and asks what the edge does with a shared page of /games instead.
 *
 * The same profile is how it asks whether the alarms reach anybody: that the edge's alarms in
 * us-east-1 watch the distribution the App stack has now, and that each Alerts topic has a confirmed
 * subscription (ADR 0080, 0110). It reads the subscriptions' ARNs and never their address.
 */

import { resolveCname } from 'node:dns/promises';

import { runAws } from './aws-cli.mjs';
import { scriptsAdmitted } from './document-nonce.mjs';
import { site } from './site.mjs';

const ARGS = process.argv.slice(2);
function option(name, fallback) {
    const i = ARGS.indexOf(name);
    return i >= 0 && ARGS[i + 1] !== undefined ? ARGS[i + 1] : fallback;
}

const ENV = option('--env', 'dev');
const PROFILE = option('--profile', `mvgl-${ENV}`);
// Where the environment answers, the names that only redirect there, and whether it is indexable.
const WHERE = site(ENV);
const HOST = WHERE.host;
const SITE = `https://${HOST}`;
const GAME = option('--game', '1942');
const PAIR = process.env[WHERE.basicAuthVariable];
// The pair as a header, where there is one. Set aside by `theDoorIs` on finding the site open, so that
// a credential nothing asks for is never sent to it.
let AUTH = PAIR ? { authorization: `Basic ${Buffer.from(PAIR).toString('base64')}` } : null;

let failed = 0;
let skipped = 0;
function report(ok, what, detail = '') {
    if (!ok) failed++;
    console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}${detail ? `: ${detail}` : ''}`);
}

function skip(what, why) {
    skipped++;
    console.log(`skip ${what}: ${why}`);
}

/**
 * Requests sent through the distribution that the edge's rate rule counts: everything but /assets/, which
 * this script never asks for, and /__manifest (WafStack.UncountedPrefix and UncountedPath).
 */
let throughTheEdge = 0;

async function get(path, { auth = false, method = 'GET', headers = {}, payload = undefined, redirect = 'follow', base = SITE } = {}) {
    // By any of the distribution's names, over either scheme: the rule counts an address, not a name.
    const throughTheDistribution = [HOST, ...WHERE.redirectedHosts].includes(new URL(base).host);
    if (throughTheDistribution && !path.startsWith('/__manifest')) throughTheEdge++;
    const response = await fetch(`${base}${path}`, {
        method,
        redirect,
        headers: { ...(auth && AUTH ? AUTH : {}), ...headers },
        body: payload,
        signal: AbortSignal.timeout(45_000),
    });
    const body = await response.text();
    return { status: response.status, headers: response.headers, body };
}

const cache = (r) => r.headers.get('cache-control') ?? '(none)';
/** A Strict-Transport-Security value as its directives, lower case and sorted, so two spellings of one policy are equal. */
const hsts = (r) => (r.headers.get('strict-transport-security') ?? '')
    .split(';').map((d) => d.trim().toLowerCase().replace(/\s*=\s*/, '=')).filter(Boolean).sort().join('; ') || '(none)';
const xcache = (r) => (r.headers.get('x-cache') ?? '(none)').replace(' from cloudfront', '');
const stamp = () => Math.random().toString(36).slice(2, 10);

// ---------------------------------------------------------------------------------------------
// The edge's web ACL, asked of AWS rather than of the site (ADR 0098): a request it allows looks the
// same with it as without it. Read only, through the environment's profile.
// ---------------------------------------------------------------------------------------------

const EDGE_REGION = 'us-east-1';
const WAF_STACK = `Mvgl-${ENV}-Waf`;
const APP_STACK = `Mvgl-${ENV}-App`;
const WEB_ACL_LOG_GROUP = `aws-waf-logs-mvgl-${ENV}-edge`;

/** `aws` with the profile, its answer as JSON, or null when it failed or answered with anything else. */
function aws(args) {
    const r = runAws(PROFILE, args);
    return r.ok ? r.value : null;
}

function stackOutput(stack, key, region = []) {
    const outputs = aws(['cloudformation', 'describe-stacks', '--stack-name', stack, ...region, '--query', 'Stacks[0].Outputs']);
    return outputs?.find((o) => o.OutputKey === key)?.OutputValue ?? null;
}

/** The rule's limit and window when the ACL could be read, so the run can be held to it at the end. */
async function theFirewall(who) {
    if (!who.ok) {
        skip("the edge's web ACL", who.missing ? who.error : `the ${PROFILE} profile is not signed in (aws sso login --profile ${PROFILE})`);
        return null;
    }

    const arn = stackOutput(WAF_STACK, 'WebAclArn', ['--region', EDGE_REGION]);
    const distribution = stackOutput(APP_STACK, 'DistributionId');
    const named = distribution
        ? aws(['cloudfront', 'get-distribution-config', '--id', distribution, '--query', 'DistributionConfig.WebACLId'])
        : null;
    report(arn !== null && named === arn, `the distribution names ${WAF_STACK}'s web ACL`,
        arn === null ? `${WAF_STACK} has no WebAclArn output in ${EDGE_REGION}` : `${named || '(none)'}`);
    if (arn === null) return null;

    // arn:aws:wafv2:us-east-1:<account>:global/webacl/<name>/<id>
    const [, , name, id] = arn.split(':').at(-1).split('/');
    const acl = aws(['wafv2', 'get-web-acl', '--scope', 'CLOUDFRONT', '--region', EDGE_REGION, '--name', name, '--id', id])?.WebACL;
    // In the order they are evaluated. The rate rule is first everywhere, since a challenge nobody answered
    // ends the evaluation and would hide the request from a rate rule behind it.
    const rules = [...(acl?.Rules ?? [])].sort((a, b) => a.Priority - b.Priority);
    const rate = rules[0]?.Statement?.RateBasedStatement;
    const answer = rules[0]?.Action?.Block?.CustomResponse?.ResponseCode;
    report(rate?.AggregateKeyType === 'IP' && answer === 429 && acl?.DefaultAction?.Allow !== undefined,
        'the web ACL allows by default, and its first rule is a rate rule, keyed on the address, that answers 429',
        rate ? `${rate.Limit} requests in ${rate.EvaluationWindowSec} s, answering ${answer}` : `${rules.length} rules`);
    // Bot Control labels a request for the rules after it to read, and refuses nobody: a group has an override
    // where a rule has an action (ADR 0120).
    const others = rules.slice(1).map((r) => `${r.Name} (${Object.keys(r.Action ?? r.OverrideAction ?? {})[0] ?? 'no action'})`);
    const meant = ['bot-control (Count)', 'unverified-search-crawlers (Count)', 'discord-previews (Challenge)',
        'pages-per-search-engine (Block)', 'challenge-game-pages (Challenge)'];
    report(acl !== undefined && others.join() === meant.join(),
        `the web ACL's other rules are ${meant.join(', ')}`,
        `${others.join(', ') || 'none'}${others.join() === meant.join() ? '' : `; ${WAF_STACK} is deployed by hand, never by the pipeline`}`);

    const logging = aws(['wafv2', 'get-logging-configuration', '--resource-arn', arn, '--region', EDGE_REGION])?.LoggingConfiguration;
    const redacted = (logging?.RedactedFields ?? [])
        .map((f) => (f.QueryString !== undefined ? 'query string' : f.SingleHeader?.Name?.toLowerCase()));
    report((logging?.LogDestinationConfigs ?? []).some((d) => d.endsWith(`:log-group:${WEB_ACL_LOG_GROUP}`))
        && ['authorization', 'cookie', 'referer', 'query string'].every((field) => redacted.includes(field)),
        `the web ACL logs what it refuses to ${WEB_ACL_LOG_GROUP}, with credentials, Referer and the query string redacted`,
        logging ? `${logging.LogDestinationConfigs.join(', ')}; redacted: ${redacted.join(', ') || 'nothing'}` : 'no logging configuration');

    return rate ? { limit: rate.Limit, window: rate.EvaluationWindowSec } : null;
}

// ---------------------------------------------------------------------------------------------
// The edge certificate's validation records, asked of public DNS, which is where ACM looks for them
// before it renews (ADR 0103 §3). Which records they are is ACM's to say, read only, through the
// environment's profile.
// ---------------------------------------------------------------------------------------------

const EDGE_CERT_STACK = `Mvgl-${ENV}-EdgeCert`;
const dnsName = (name) => name.toLowerCase().replace(/\.$/, '');

/** What a name is a CNAME for in public DNS: nothing, when it has no such record. */
async function cnames(name) {
    try {
        return (await resolveCname(dnsName(name))).map(dnsName);
    } catch (error) {
        if (error.code === 'ENOTFOUND' || error.code === 'ENODATA') return [];
        throw error;
    }
}

/**
 * The certificate CloudFront presents covers every name the distribution answers by, and each of its
 * validation records is still in public DNS. ACM renews a certificate only while they are, and looks
 * 45 days before it expires. Production's are the records the holding page's certificate was
 * validated by too, a record being made for a name and an account, and nothing AWS documents says
 * what becomes of them when that certificate is deleted. So it is asked, on the day and on every run
 * after.
 */
async function theCertificate(who) {
    if (!who.ok) {
        skip("the edge certificate's validation records", who.missing ? who.error : `the ${PROFILE} profile is not signed in (aws sso login --profile ${PROFILE})`);
        return;
    }

    const arn = stackOutput(EDGE_CERT_STACK, 'CertificateArn', ['--region', EDGE_REGION]);
    const certificate = arn
        ? aws(['acm', 'describe-certificate', '--region', EDGE_REGION, '--certificate-arn', arn, '--query', 'Certificate'])
        : null;
    const validations = certificate?.DomainValidationOptions ?? [];
    const names = [HOST, ...WHERE.redirectedHosts];
    report(certificate?.Status === 'ISSUED' && names.every((name) => validations.some((v) => v.DomainName === name)),
        `the edge certificate is issued, for ${names.join(' and ')}`,
        certificate
            ? `${certificate.Status}, for ${validations.map((v) => v.DomainName).join(', ') || 'no name'}`
            : `${EDGE_CERT_STACK} names no certificate that could be read in ${EDGE_REGION}`);

    for (const { DomainName: name, ResourceRecord: record } of validations) {
        if (!record) {
            report(false, `${name} is validated by a DNS record`, 'ACM names none for it');
            continue;
        }
        const found = await cnames(record.Name);
        report(found.includes(dnsName(record.Value)),
            `${name}'s validation record is in public DNS, which the certificate's renewal needs`,
            found.length > 0
                ? `${dnsName(record.Name)} is ${found.join(', ')}`
                : `${dnsName(record.Name)} has no CNAME: put it back (infra/README.md, "The first deploy")`);
    }
}

// ---------------------------------------------------------------------------------------------
// Whether the balancer has a public address, asked of AWS and not of the network (ADR 0121). Its name is in
// public DNS with private addresses, and what a request to those does says more about the network this runs
// on than about the balancer: no route, no answer, or somebody else's machine at the same address.
// ---------------------------------------------------------------------------------------------

const BALANCER = `mvgl-${ENV}-internal`;

function theBalancer(who) {
    if (!who.ok) {
        skip('whether the balancer has a public address', who.missing ? who.error : `the ${PROFILE} profile is not signed in (aws sso login --profile ${PROFILE})`);
        return;
    }
    const found = runAws(PROFILE, ['elbv2', 'describe-load-balancers', '--names', BALANCER, '--query', 'LoadBalancers[].Scheme']);
    const scheme = found.ok ? found.value?.[0] : null;
    report(scheme === 'internal', `the balancer ${BALANCER} is internal, with no public address`,
        scheme ?? (found.ok ? 'AWS names none' : found.error));
}

// ---------------------------------------------------------------------------------------------
// Whether an alarm reaches anybody, asked of AWS: the edge's alarms watch the distribution the App stack
// has now, and each topic the alarms send to has a subscription somebody confirmed (ADR 0080, 0110). Read
// only, through the environment's profile, and never the address: only the subscriptions' ARNs are asked.
// ---------------------------------------------------------------------------------------------

const ALERTS_STACK = `Mvgl-${ENV}-Alerts`;
const EDGE_ALERTS_STACK = `Mvgl-${ENV}-EdgeAlerts`;
const EDGE_ALARMS_STACK = `Mvgl-${ENV}-EdgeAlarms`;
const EDGE_ALARM = `mvgl-${ENV}-edge-`;
const VIEWER_REQUEST = `mvgl-${ENV}-viewer-request`;

/** How many of a topic's subscriptions were confirmed: an unconfirmed one's ARN is `PendingConfirmation`. */
function confirmedSubscriptions(topicArn) {
    const arns = aws(['sns', 'list-subscriptions-by-topic', '--topic-arn', topicArn, '--region', topicArn.split(':')[3],
        '--query', 'Subscriptions[].SubscriptionArn']);
    return Array.isArray(arns) ? arns.filter((arn) => arn.startsWith('arn:')).length : null;
}

async function theAlarms(who) {
    if (!who.ok) {
        skip('whether the alarms reach anybody', who.missing ? who.error : `the ${PROFILE} profile is not signed in (aws sso login --profile ${PROFILE})`);
        return;
    }

    // SNS deletes a subscription nobody confirmed within two days, and the link at the foot of every alarm's
    // email removes one, and CloudFormation notices neither (infra/README.md, "Things that will bite you").
    const topics = {};
    for (const [stack, region] of [[ALERTS_STACK, []], [EDGE_ALERTS_STACK, ['--region', EDGE_REGION]]]) {
        topics[stack] = stackOutput(stack, 'TopicArn', region);
        const confirmed = topics[stack] ? confirmedSubscriptions(topics[stack]) : null;
        report(confirmed > 0, `${stack}'s topic has a confirmed subscription`,
            topics[stack] === null ? `${stack} has no TopicArn output${region.length ? ` in ${EDGE_REGION}` : ''}: deploy it (infra/README.md, "Alarms")`
                : confirmed === null ? 'its subscriptions could not be read' : `${confirmed} confirmed`);
    }

    // The distribution's metrics are named by its id, which a resume makes anew: an alarm naming another is
    // an alarm on a distribution that is gone.
    const alarms = aws(['cloudwatch', 'describe-alarms', '--region', EDGE_REGION, '--alarm-name-prefix', EDGE_ALARM,
        '--query', 'MetricAlarms[].{name: AlarmName, state: StateValue, actions: AlarmActions, metrics: Metrics, dimensions: Dimensions}']) ?? [];
    const tells = (alarm) => topics[EDGE_ALERTS_STACK] !== null && (alarm.actions ?? []).includes(topics[EDGE_ALERTS_STACK]);
    const distribution = stackOutput(APP_STACK, 'DistributionId');
    const rate = alarms.find((alarm) => alarm.name === `${EDGE_ALARM}5xx-rate`);
    const watched = [...new Set((rate?.metrics ?? [])
        .flatMap((m) => m.MetricStat?.Metric?.Dimensions ?? [])
        .filter((d) => d.Name === 'DistributionId')
        .map((d) => d.Value))];
    report(rate !== undefined && watched.length === 1 && watched[0] === distribution && tells(rate),
        `${EDGE_ALARM}5xx-rate watches ${APP_STACK}'s distribution and tells ${EDGE_ALERTS_STACK}'s topic`,
        rate ? `${watched.join(', ') || 'no distribution'} (${APP_STACK} has ${distribution ?? 'none'}), ${rate.state}`
            : `no such alarm in ${EDGE_REGION}: deploy ${EDGE_ALARMS_STACK} (infra/README.md, "Alarms")`);

    // The function's alarm exists where the function runs, and only there: behind the door, or where a name
    // only redirects (Site.ViewerRequestRuns). Whether the door is on is the stack's to say.
    const door = stackOutput(APP_STACK, 'BasicAuth');
    if (door === null && WHERE.redirectedHosts.length === 0) {
        skip(`whether an alarm watches ${VIEWER_REQUEST}`, `${APP_STACK} says nothing of the door: no stack, or no BasicAuth output`);
        return;
    }
    const runs = door === 'on' || WHERE.redirectedHosts.length > 0;
    const thrown = alarms.find((alarm) => alarm.name === `${EDGE_ALARM}function-errors`);
    if (runs) {
        report(thrown !== undefined && (thrown.dimensions ?? []).some((d) => d.Name === 'FunctionName' && d.Value === VIEWER_REQUEST) && tells(thrown),
            `${EDGE_ALARM}function-errors watches ${VIEWER_REQUEST} and tells ${EDGE_ALERTS_STACK}'s topic`,
            thrown ? thrown.state : `no such alarm in ${EDGE_REGION}: deploy ${EDGE_ALARMS_STACK}`);
    } else {
        report(thrown === undefined, `no alarm watches ${VIEWER_REQUEST}, which runs for nobody on an open site with one name`,
            thrown ? 'there is one' : 'none');
    }
}

// ---------------------------------------------------------------------------------------------
// Without credentials.
// ---------------------------------------------------------------------------------------------

/**
 * Whether the site is behind basic auth, 'on' or 'off', by asking it: /healthz with no credentials is
 * a 401 with a Basic challenge behind the door and a 200 without it (ADR 0101). Where AWS can be asked,
 * the App stack's BasicAuth output says which was deployed, and the site has to agree: a door found
 * open that was meant shut is the failure this script most exists to catch. A stack from before that
 * output is 'on', as every deploy before it was.
 */
async function theDoorIs(signedIn) {
    const r = await get('/healthz');
    const found = r.status === 401 && /^Basic /.test(r.headers.get('www-authenticate') ?? '') ? 'on'
        : r.status === 200 ? 'off'
            : null;
    if (found === null) {
        report(false, '/healthz without credentials says whether the site is behind basic auth', `${r.status}, ${xcache(r)}`);
        return 'on';
    }
    if (signedIn) {
        const meant = stackOutput(APP_STACK, 'BasicAuth') === 'off' ? 'off' : 'on';
        report(found === meant, `basic auth at the edge is ${meant}, as ${APP_STACK} was deployed`, `found ${found}`);
    } else {
        skip(`whether basic auth is meant to be ${found}`, `found ${found}; ${APP_STACK} says which was deployed, and the ${PROFILE} profile is not signed in`);
    }
    if (found === 'off') AUTH = null;
    return found;
}

async function theDoor(door) {
    for (const path of ['/', '/healthz', '/lists']) {
        const r = await get(path);
        report(door === 'on'
            ? r.status === 401 && /^Basic /.test(r.headers.get('www-authenticate') ?? '')
            : r.status === 200,
        door === 'on' ? `${path} without credentials is a 401 with a Basic challenge` : `${path} answers anybody`,
        `${r.status}, ${xcache(r)}`);
    }
    // ADR 0044, D-8: fetched with credentials: 'omit', so exempt - and GET only.
    for (const tail of ['reviews', 'community-scores', 'community-times']) {
        const r = await get(`/api/games/${GAME}/${tail}`);
        report(r.status === 200, `/api/games/${GAME}/${tail} answers without credentials (D-8)`, `${r.status}`);
    }
    // Only a door has an exemption to check the edges of. On an open site this POST reaches the API.
    if (door === 'on') {
        const post = await get(`/api/games/${GAME}/reviews`, { method: 'POST', headers: { 'X-MVGL-Request': '1' } });
        report(post.status === 401 || post.status === 503, `POST to an exempt path is not exempt`, `${post.status}`);
    }

    const http = await get('/', { base: `http://${HOST}`, redirect: 'manual' });
    report(http.status === 301 && (http.headers.get('location') ?? '').startsWith(SITE),
        'plain HTTP is redirected to HTTPS', `${http.status} -> ${http.headers.get('location')}`);

    // A name that only redirects, production's www (ADR 0066 §2, 0103): the same path and query on the
    // host, by a 301, and before the door, so it needs no pair. A term of its own, so that the answer
    // is the function's and not one the edge kept.
    for (const name of WHERE.redirectedHosts) {
        const path = `/games?search=${stamp()}`;
        const r = await get(path, { base: `https://${name}`, redirect: 'manual' });
        report(r.status === 301 && r.headers.get('location') === `${SITE}${path}`,
            `${name} is redirected to the same address on ${HOST}`, `${r.status} -> ${r.headers.get('location')}`);
    }
}

// ---------------------------------------------------------------------------------------------
// With the pair.
// ---------------------------------------------------------------------------------------------

async function health() {
    const live = await get('/healthz', { auth: true });
    report(live.status === 200 && live.body.trim() === 'Healthy', '/healthz is 200 Healthy', `${live.status} ${live.body.trim()}`);
    const ready = await get('/readyz', { auth: true });
    report(ready.status === 200, '/readyz is 200', `${ready.status} ${ready.body.trim()}`
        + (ready.body.trim() === 'Degraded' ? ' - still a 200 by design (ADR 0034), but here it means IGDB is unreachable or its keys are wrong' : ''));
}

const CLUSTER = `mvgl-${ENV}`;

/**
 * Which commit each process says it was built from (ADR 0059): the SSR server at /version and the API at
 * /api/version. Both have to name the same full commit, never `unknown`, which is an image built without
 * the deploy workflow's arguments. With the profile signed in, that commit also has to be the one ECS was
 * told to run: each service's task definition names its image by the tag the workflow pushed, the commit's
 * first twelve characters. Neither answer is kept at the edge (/api/* is never cached, and /version says
 * `private, no-store`), so what answers is what is running.
 */
async function deployedCommit(signedIn) {
    const answers = {};
    for (const path of ['/version', '/api/version']) {
        const r = await get(path, { auth: true });
        let sha = null;
        try {
            sha = JSON.parse(r.body)?.sha ?? null;
        } catch {
            // Not JSON: reported below by what it is not.
        }
        answers[path] = typeof sha === 'string' && /^[0-9a-f]{40}$/.test(sha) ? sha : null;
        report(answers[path] !== null, `${path} names the full commit it was built from`, `${r.status}, ${sha ?? r.body.slice(0, 40)}`);
    }
    const [ssr, api] = [answers['/version'], answers['/api/version']];
    if (ssr === null || api === null) return;
    report(ssr === api, 'the SSR server and the API were built from one commit', ssr === api ? ssr.slice(0, 12) : `${ssr.slice(0, 12)} and ${api.slice(0, 12)}`);

    if (!signedIn) {
        skip('that the commit answering is the one deployed', `the ${PROFILE} profile is not signed in, and ECS says which tags the service runs`);
        return;
    }
    // One service, whose task runs both processes, each in the container named for it (ADR 0121).
    const definition = aws(['ecs', 'describe-services', '--cluster', CLUSTER, '--services', 'web',
        '--query', 'services[0].taskDefinition']);
    const images = definition === null ? null : aws(['ecs', 'describe-task-definition', '--task-definition', definition,
        '--query', 'taskDefinition.containerDefinitions[].[name,image]']);
    for (const [container, path, answered] of [['api', '/api/version', api], ['ssr', '/version', ssr]]) {
        const tag = images?.find(([name]) => name === container)?.[1].split(':').at(-1) ?? null;
        report(tag !== null && answered.startsWith(tag), `the ${container} container runs the image tagged with the commit it answers`,
            `${tag ?? 'no image'}; ${path} says ${answered.slice(0, 12)}`);
    }
}

async function crawlers() {
    // What a crawler is told is the environment's to decide (ADR 0036): production is indexable, so it
    // names its sitemap and sends no X-Robots-Tag of its own; anything else names none and says noindex,
    // nofollow on every response. Neither ever disallows a path.
    const robots = await get('/robots.txt', { auth: true });
    const disallowsSomething = /^Disallow:\s*\S/m.test(robots.body);
    const sitemapLine = /^Sitemap:\s*(\S+)/m.exec(robots.body)?.[1] ?? null;
    const robotsDetail = `${robots.status}${disallowsSomething ? ', disallows a path' : ''}, ${sitemapLine ? `Sitemap: ${sitemapLine}` : 'no Sitemap line'}`;
    const tag = robots.headers.get('x-robots-tag');
    if (WHERE.indexable) {
        report(robots.status === 200 && !disallowsSomething && sitemapLine === `${SITE}/sitemap.xml`,
            `/robots.txt is 200, disallows nothing and names ${SITE}/sitemap.xml`, robotsDetail);
        report(tag === null, 'SITE_INDEXABLE arrived: documents carry no X-Robots-Tag', tag ?? '(none)');
    } else {
        report(robots.status === 200 && !disallowsSomething && sitemapLine === null,
            '/robots.txt is 200, disallows nothing and names no sitemap', robotsDetail);
        report(tag === 'noindex, nofollow', 'documents carry X-Robots-Tag: noindex, nofollow', tag ?? '(none)');
    }
    const api = await get('/api/home', { auth: true });
    report(/noindex/.test(api.headers.get('x-robots-tag') ?? ''), 'API responses carry X-Robots-Tag: noindex', api.headers.get('x-robots-tag') ?? '(none)');
    apiStrictTransport = hsts(api);
    const sitemap = await get('/sitemaps/pages.xml', { auth: true });
    const locs = [...sitemap.body.matchAll(/<loc>([^<]+)<\/loc>/g)].map((m) => m[1]);
    report(sitemap.status === 200 && locs.length > 0 && locs.every((l) => l.startsWith(SITE)),
        `SITE_URL arrived: every <loc> in /sitemaps/pages.xml begins ${SITE}`, `${sitemap.status}, ${locs.length} entries`);
}

/** What the API's answer sent as Strict-Transport-Security, which every document is held to (ADR 0112). */
let apiStrictTransport = null;

async function cacheHeaders() {
    // ADR 0013's policies, read through CloudFront.
    const expected = {
        '/': 'public, max-age=0, s-maxage=300, stale-while-revalidate=600',
        '/games': 'public, max-age=0, s-maxage=600, stale-while-revalidate=3600',
        [`/games/${GAME}.data`]: 'public, max-age=0, s-maxage=3600, stale-while-revalidate=86400',
        '/lists': 'private, no-store',
        '/wishlist': 'private, no-store',
        '/user': 'private, no-store',
        '/news': 'private, no-store',
        '/import': 'private, no-store',
        '/admin': 'private, no-store',
        '/calendar': 'private, no-store',
    };
    const documents = [];
    for (const [path, policy] of Object.entries(expected)) {
        const r = await get(path, { auth: true });
        report(r.status === 200 && cache(r) === policy, `${path} says ${policy}`, `${r.status}, ${cache(r)}`);
        if (!path.endsWith('.data')) documents.push(r);
    }
    const missing = await get(`/no-such-page-${stamp()}`, { auth: true });
    report(missing.status === 404 && /s-maxage=60\b/.test(cache(missing)), 'a 404 is a real 404 with s-maxage=60', `${missing.status}, ${cache(missing)}`);
    documents.push(missing);

    // HSTS on the documents, shared and private, a 404 included, which the edge's response headers policy
    // adds as the API sends it on its own answers: one host, one policy (ADR 0112). A year, every name
    // under the host, and never the preload list's directive, which is the domain owner's call (ADR 0033).
    const found = [...new Set(documents.map(hsts))];
    const expectedHsts = 'includesubdomains; max-age=31536000';
    report(apiStrictTransport === expectedHsts && found.length === 1 && found[0] === expectedHsts,
        "every document carries the API's Strict-Transport-Security: max-age=31536000; includeSubDomains, no preload",
        `documents: ${found.join(' | ')}; the API: ${apiStrictTransport ?? '(not asked)'}`);
}

/**
 * A game page asked for by anything but a browser is AWS WAF's challenge, and no game: a 202 that names
 * itself in a header (ADR 0119). Asked for as a browser asks, since the challenge's page is sent only to a
 * request that accepts HTML. What it cannot show is a browser getting through, which a person has to.
 *
 * A search engine's crawler is let by, since the challenge carries no `noindex` and the page does: by its name
 * where the verification is on trial, and only from an address AWS WAF has verified anywhere else, which this
 * machine's is not (ADR 0120). Discord's preview is let by on its name everywhere, a few at a time.
 */
async function theChallenge() {
    const r = await get(`/games/${GAME}`, { auth: true, headers: { accept: 'text/html' } });
    const action = r.headers.get('x-amzn-waf-action');
    report(r.status === 202 && action === 'challenge', `/games/${GAME} is given to no client that has not answered the challenge`,
        `${r.status}, x-amzn-waf-action ${action ?? '(none)'}`);

    const crawler = await get(`/games/${GAME}`, { auth: true, headers: { accept: 'text/html', 'user-agent': 'Mozilla/5.0 (compatible; Googlebot/2.1)' } });
    const robots = crawler.headers.get('x-robots-tag');
    if (WHERE.trustsCrawlerNames) {
        report(crawler.status === 200 && /noindex/.test(robots ?? ''), 'a search engine\'s crawler is given the page, and its noindex',
            `${crawler.status}, x-robots-tag ${robots ?? '(none)'}`);
    } else {
        report(crawler.status === 202, 'a client that only calls itself Googlebot is challenged like any other', `${crawler.status}`);
    }

    const discord = await get(`/games/${GAME}`, { auth: true, headers: { accept: 'text/html', 'user-agent': 'Mozilla/5.0 (compatible; Discordbot/2.0; +https://discordapp.com)' } });
    report(discord.status === 200 && /property="og:title"/.test(discord.body), 'Discord is given the page its preview is drawn from', `${discord.status}`);
}

async function cacheBehaviour() {
    // A term nobody has searched for is a Miss; the same term again is a Hit; a different term is
    // its own entry. That is the query string being in the cache key (0032's parameters).
    const term = stamp();
    const first = await get(`/games?search=${term}`, { auth: true });
    const second = await get(`/games?search=${term}`, { auth: true });
    const other = await get(`/games?search=${stamp()}`, { auth: true });
    report(xcache(first) === 'Miss' && xcache(second) === 'Hit', '/games?search= is cached, keyed by the search',
        `${xcache(first)}, then ${xcache(second)}`);
    report(xcache(other) === 'Miss', 'a different ?search= is a different entry', xcache(other));

    // A parameter missing from the policy's allowlist is not merely shared between values: it never
    // reaches the origin, so the page renders as though nothing had been chosen. A fresh term under one
    // rating renders with that rating selected, and the same term under another is its own entry
    // (0067's `esrb`, the newest name on the list).
    const rated = stamp();
    const mature = await get(`/games?search=${rated}&esrb=m`, { auth: true });
    const teen = await get(`/games?search=${rated}&esrb=t`, { auth: true });
    report(/<option value="m" selected=""/.test(mature.body) && xcache(teen) === 'Miss',
        '?esrb= reaches the origin and is in the cache key', `${xcache(mature)}, then ${xcache(teen)} under another rating`);

    // The home page is kept twice, by the signed-in flag alone (ADR 0074). The two bodies differing is
    // what says the behaviour for `/` matched at all: the default keys on no cookie and forwards none,
    // so it would answer both with the welcome.
    const flag = { cookie: 'mvgl_signed_in=1' };
    const welcome = await get('/', { auth: true });
    const flagged = await get('/', { auth: true, headers: flag });
    const flaggedAgain = await get('/', { auth: true, headers: flag });
    report(/Create an account/.test(welcome.body) && /Welcome back/.test(flagged.body) && !/Create an account/.test(flagged.body),
        '/ draws the welcome without the signed-in flag, and the signed-in top section with it',
        `${welcome.status} and ${flagged.status}`);
    report(/^(Hit|RefreshHit)$/.test(xcache(flaggedAgain)), 'the flagged copy of / is served from the edge on the second request',
        `${xcache(flagged)}, then ${xcache(flaggedAgain)}; ${cache(flaggedAgain)}`);

    // Its .data too, which a navigation to the home page asks for: on the default behaviour it would be the
    // same answer either way, and a navigation made before auth answers would draw the welcome.
    const visitorData = await get('/_.data', { auth: true });
    const flaggedData = await get('/_.data', { auth: true, headers: flag });
    report(visitorData.status === 200 && flaggedData.status === 200 && visitorData.body !== flaggedData.body,
        '/_.data is keyed on the signed-in flag as / is', `${visitorData.status} and ${flaggedData.status}`);

    // React Router's lazy route discovery: a navigation to a route the page has not seen asks
    // `/__manifest` for it, by `paths` and the build's `version`. With either kept from the origin it
    // answers 204, and the page reloads once, then fails the next navigation with "Something went
    // wrong". The version is the one the home page was rendered with.
    const version = /__reactRouterManifest\s*=\s*\{[\s\S]*?"version":\s*"([^"]+)"/.exec(welcome.body)?.[1];
    const discovered = version
        ? await get(`/__manifest?paths=${encodeURIComponent('/games')}&version=${encodeURIComponent(version)}`, { auth: true })
        : null;
    report(discovered?.status === 200 && /^\{".+/.test(discovered.body),
        'route discovery (/__manifest) answers the routes asked for, by paths and version',
        version ? `${discovered.status}, ${discovered.body.slice(0, 40)}` : 'no manifest version in the home page');

    // A page the default behaviour keeps, and not a game's, which is challenged.
    const shared = '/games';
    const page = await get(shared, { auth: true });
    const again = await get(shared, { auth: true });
    report(/^(Hit|RefreshHit)$/.test(xcache(again)), `${shared} is served from the edge on the second request`, `${xcache(page)}, then ${xcache(again)}`);

    // A shared page's scripts run by the nonce its render drew, which only the header names (ADR 0053).
    // The edge keeps the two together only because it stores them together: anything there that sets,
    // rewrites or removes Content-Security-Policy on a document, or a validator that lets a 304 freshen
    // the header over the stored body, parts them, and the page runs none of its scripts with nothing in
    // any log. So it is asked of the copies the edge served, one through each behaviour that keeps
    // documents, never of an answer from the origin, which is always whole (#437).
    for (const [path, copy] of [[shared, again], ['/ (the signed-in copy)', flaggedAgain]]) {
        const scripts = scriptsAdmitted(copy.headers.get('content-security-policy'), copy.body);
        report(/^(Hit|RefreshHit)$/.test(xcache(copy)) && scripts.ok,
            `${path}, served from the edge, runs every script by the nonce or hash its own policy names`,
            `${xcache(copy)}; ${scripts.detail}`);
    }

    for (const path of ['/lists', '/user']) {
        const a = await get(path, { auth: true });
        const b = await get(path, { auth: true });
        report(xcache(a) !== 'Hit' && xcache(b) !== 'Hit', `${path} is never a Hit`, `${xcache(a)}, then ${xcache(b)}`);
    }
}

/**
 * Opt-in, because it spends the caller's own login budget for five minutes: ten wrong passwords
 * for an account that does not exist are 401s, and the eleventh is a 429 from the limiter behind
 * the edge. What this cannot show from outside is *which* address the limiter partitioned on -
 * the viewer's, as D-7 intends, or the edge's - because the API logs nothing about the address;
 * it shows that the limiter is on and that one caller's attempts land in one bucket.
 */
async function limiter() {
    const email = `nobody-${stamp()}@test.local`;
    const attempt = () => get('/api/auth/login', {
        auth: true,
        method: 'POST',
        headers: { 'X-MVGL-Request': '1', 'content-type': 'application/json' },
        payload: JSON.stringify({ email, password: 'not-the-password' }),
    });
    const statuses = [];
    for (let i = 0; i < 11; i++) statuses.push((await attempt()).status);
    report(statuses.slice(0, 10).every((s) => s === 401) && statuses[10] === 429,
        'the eleventh wrong password in five minutes is a 429', statuses.join(' '));
}

async function writeGuard() {
    // ADR 0033: no header is a 403 from the guard; the header and nobody signed in is a 401. A 403
    // on the second means CloudFront stripped X-MVGL-Request, which /api/*'s AllViewer must not.
    const bare = await get('/api/auth/logout', { auth: true, method: 'POST' });
    report(bare.status === 403, 'a write without X-MVGL-Request is refused with 403', `${bare.status}`);
    const marked = await get('/api/auth/logout', { auth: true, method: 'POST', headers: { 'X-MVGL-Request': '1' } });
    report(marked.status === 401, 'a write with X-MVGL-Request reaches the API (401: nobody signed in)', `${marked.status}`);
}

console.log(`Checking ${SITE}`);
// Whether AWS can be asked at all, once, for the web ACL, the edge certificate, the balancer and what the App
// stack was deployed as.
const who = runAws(PROFILE, ['sts', 'get-caller-identity']);
// Apart from the site's own checks, so that nothing AWS answers can keep them from running.
let rule = null;
try {
    rule = await theFirewall(who);
} catch (error) {
    report(false, "the edge's web ACL could be read", error.message);
}
try {
    await theCertificate(who);
} catch (error) {
    report(false, "the edge certificate's validation records could be asked for", error.code ?? error.message);
}
try {
    theBalancer(who);
} catch (error) {
    report(false, 'the balancer could be asked about', error.message);
}
try {
    await theAlarms(who);
} catch (error) {
    report(false, 'the alarms could be read', error.message);
}
try {
    const door = await theDoorIs(who.ok);
    if (door === 'on' && !AUTH) console.log(`  (behind basic auth, and no ${WHERE.basicAuthVariable}: credential-free checks only)`);
    await theDoor(door);
    if (door === 'off' || AUTH) {
        await health();
        await deployedCommit(who.ok);
        await crawlers();
        await cacheHeaders();
        await theChallenge();
        await cacheBehaviour();
        await writeGuard();
        if (ARGS.includes('--limiter')) await limiter();
    }
} catch (error) {
    report(false, 'a request failed outright', error.cause?.code ?? error.message);
}
// The acceptance test must never be what trips the rule it checks, nor leave the person running it
// too little of the limit to browse with from the same address.
if (rule) {
    report(throughTheEdge <= rule.limit / 2, 'this run stayed under half the rate rule\'s limit',
        `${throughTheEdge} requests through the distribution, against ${rule.limit} in ${rule.window} s`);
}
const skips = skipped === 0 ? '' : ` ${skipped} skipped.`;
console.log(failed === 0 ? `\nAll checks passed.${skips}` : `\n${failed} check(s) failed.${skips}`);
process.exit(failed === 0 ? 0 : 1);
