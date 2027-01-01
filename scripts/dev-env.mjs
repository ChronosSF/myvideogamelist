/*
 * dev-env.mjs — park, resume and inspect the AWS dev environment; and, with --env prod, inspect
 * production and make its application stack, which is never parked (ADR 0103).
 *
 * ---------------------------------------------------------------------------------------------
 * WHAT THIS IS FOR
 * ---------------------------------------------------------------------------------------------
 * An idle dev environment pays for its load balancer, not its containers (ADR 0044): awake it is
 * about $60 a month in Frankfurt from February 2027, and $74 until then, the edge's web ACL included (ADR 0098), and with the application
 * stack destroyed, the database stopped and the web ACL's stack gone it is about $4.64. Parking is
 * five commands in a fixed order with a wait in the middle, and the order is load-bearing — stop the
 * database only once the application stack is gone, or /healthz keeps the task running and
 * billing while every page fails, and destroy the web ACL only once the distribution that holds it
 * has gone with that stack, since AWS WAF refuses to delete an ACL something still uses. Resuming is the reverse
 * plus two lookups done by hand otherwise: the newest image tag in ECR, and whether the database
 * is back yet - and the migrations. Deploy dev, run while parked, pushes images and skips its
 * migrations along with its deploy, so the newest tag can need migrations the database has never
 * had. That is exactly the sequence that goes wrong at the one step skipped from memory, so it
 * lives here, with the pipeline's gate (D-6) toggled alongside: parking sets the DEV_DEPLOY_ENABLED
 * variable to false so that a run of Deploy dev cannot silently un-park the environment, and
 * resuming sets it back. Run Deploy dev before resuming, so that the newest tag is master's head
 * (ADR 0099).
 *
 * ---------------------------------------------------------------------------------------------
 * HOW TO RUN IT
 * ---------------------------------------------------------------------------------------------
 *   node scripts/dev-env.mjs status             what exists, and which cost row that is
 *   node scripts/dev-env.mjs park               destroy the edge's alarms and the App stack, stop
 *                                               the database, destroy the web ACL's stack, gate off
 *   node scripts/dev-env.mjs resume             start the database, migrate it at the newest tag,
 *                                               deploy the web ACL's stack, then App at that tag
 *                                               and the edge's alarms on its distribution, wait for
 *                                               the service, check the site, gate on
 *   node scripts/dev-env.mjs resume --tag <sha> the same, at a tag of your choosing
 *
 * Options on every command: --env <name> (default dev), --profile <aws profile> (default
 * mvgl-<env>). With --env prod, `status` and `resume` work as they do for dev and `park` refuses:
 * `resume` is how production's application stack is first made, since the pipeline only ever updates
 * one, and it stops before that stack while the holding page's still holds the domain's names, with
 * the migration and the web ACL done (ADR 0066 §8, 0103). Everything goes through `aws --profile`,
 * `cdk --profile` and `gh`, so it does
 * nothing unless the SSO session behind that profile is signed in: `aws sso login --profile
 * mvgl-dev` first. Unlike the other tools in this directory, which only print SQL, this one acts
 * on AWS — every command it runs is printed before it runs.
 *
 * The site is behind basic auth at the edge (ADR 0046), so `resume` proves the door is on - a 401
 * without credentials - and, when MVGL_DEV_BASIC_AUTH (MVGL_<ENV>_BASIC_AUTH) holds the pair as `user:password`, that
 * /healthz answers Healthy through it. Without the variable the gate still goes on: target health
 * is what `ecs wait services-stable` already proved, and the variable is the stronger proof.
 * Where the stack was deployed open (its BasicAuth output is `off`, ADR 0101), the proof is /healthz
 * answering Healthy to nobody in particular, and the pair is not sent. Where it could ask /healthz itself,
 * open or with the pair, `resume` then asks /version and /api/version too, and keeps the gate off unless
 * both answer the commit the tag it deployed names (ADR 0059, #433).
 *
 * ---------------------------------------------------------------------------------------------
 * WHAT IT DOES NOT DO
 * ---------------------------------------------------------------------------------------------
 * It never touches the long-lived stacks. `cdk deploy` deploys a stack's dependencies too, so
 * every deploy here is `--exclusively`, and nothing here deploys the Data stack at all. It never
 * deletes the database, the zone, a secret or an image: parking leaves everything a resume needs.
 * And it never chooses a tag that is not already in ECR.
 */

import { spawnSync } from 'node:child_process';
import { existsSync, realpathSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { runAws } from './aws-cli.mjs';
import { site } from './site.mjs';

const ARGS = process.argv.slice(2);
const COMMAND = ARGS[0];

function option(name, fallback) {
    const i = ARGS.indexOf(name);
    return i >= 0 && ARGS[i + 1] !== undefined ? ARGS[i + 1] : fallback;
}

const ENV = option('--env', 'dev');
const PROFILE = option('--profile', `mvgl-${ENV}`);
// Where the environment answers, and what holds its basic-auth pair for whoever runs this.
const WHERE = site(ENV);
// What the pipeline that deploys it is called, in what this prints.
const PIPELINE = `Deploy ${ENV}`;

/**
 * The one repository the deploy role trusts (infra/src/Infra/Site.cs), and so the only one whose
 * gate means anything. Pinned rather than inferred from the checkout, so a fork or another clone
 * cannot set a same-named variable somewhere else and carry on as though it had gated the pipeline.
 */
const REPOSITORY = 'ChronosSF/myvideogamelist';

/** Every name the stacks agree on, as infra/src/Infra/Site.cs derives them. */
const NAMES = {
    cluster: `mvgl-${ENV}`,
    database: `mvgl-${ENV}-db`,
    appStack: `Mvgl-${ENV}-App`,
    // The web ACL on the distribution, in CloudFront's Region whatever the profile's is (ADR 0098).
    wafStack: `Mvgl-${ENV}-Waf`,
    edgeRegion: 'us-east-1',
    // The edge's alarms, beside CloudFront's metrics, which read the distribution's id from the App stack,
    // and the long-lived stack whose topic they send to (ADR 0110).
    edgeAlarmsStack: `Mvgl-${ENV}-EdgeAlarms`,
    edgeAlertsStack: `Mvgl-${ENV}-EdgeAlerts`,
    // Production's holding page, in the same Region, which answers by the names its application stack
    // takes: the two cannot both be deployed (ADR 0066 §8). No other environment has one.
    holdingStack: `Mvgl-${ENV}-Holding`,
    dataStack: `Mvgl-${ENV}-Data`,
    migrateStack: `Mvgl-${ENV}-Migrate`,
    migrateTask: `mvgl-${ENV}-migrate`,
    migrateLogGroup: `/mvgl/${ENV}/migrate`,
    host: WHERE.host,
    apiRepository: 'mvgl/api',
    ssrRepository: 'mvgl/ssr',
    gateVariable: `${ENV.toUpperCase()}_DEPLOY_ENABLED`,
    gitHubEnvironment: ENV,
};

const REPO_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const INFRA = path.join(REPO_ROOT, 'infra');

// Cost rows from ADR 0044's table for Frankfurt, always-on dollars a month. Approximate on
// purpose: the balancer and the database bill started hours in full.
// The web ACL is ADR 0098's, 0120's and 0122's: until 31 January 2027, $5 for the ACL, $1 for each of its six rules
// and $10 for Bot Control, prorated by the hour, and $0.60 a million requests, with $0.40 a million challenges
// beside them. From 1 February AWS charges about $7.30 for the distribution it protects and the same $0.60,
// and nothing for the rest.
const COST = {
    awake: '≈ $74 a month, and ≈ $60 from February 2027: everything is running, the edge\'s web ACL included',
    appOnly: '≈ $19 a month: the database runs, the application stack is gone',
    parked: '≈ $4.64 a month: the idle floor — storage, secrets, zones, images',
    broken: 'the application stack is up but the database is not: every page fails and the balancer bills anyway',
    aclLeft: 'the web ACL\'s stack outlived the application stack, about $21 a month, and nothing from February 2027, for nothing. Park again to destroy it',
};

// ---------------------------------------------------------------------------------------------
// Running things. `aws` and `gh` are executables and run directly; `cdk` is run as the Node
// program it is. No shell is involved anywhere, on any platform.
// ---------------------------------------------------------------------------------------------

function show(cmd, args) {
    console.error(`> ${cmd} ${args.join(' ')}`);
}

/** `raw` for a command whose answer is text rather than JSON, such as `logs tail`: its value is the text. */
function aws(args, { allowFailure = false, raw = false } = {}) {
    show('aws', ['--profile', PROFILE, '--output', 'json', ...args]);
    const r = runAws(PROFILE, args, { raw });
    if (!r.ok && !allowFailure) fail(`aws ${args.slice(0, 2).join(' ')} failed:\n${r.error}`);
    return r;
}

/**
 * The CDK CLI is a Node program behind an npm shim - on Windows a .cmd that only a shell can
 * start. Rather than build a command line for a shell out of arguments, which is a thing nobody
 * should have to trust, find the program the shim points at and run it with this Node directly.
 *
 * The one infra/package-lock.json pins, which Deploy dev runs and CI audits, once `npm ci --prefix
 * infra` has installed it (#339). Until then whatever is on the PATH, said so, so that a park does
 * not stop halfway, after the gate and before the destroy, for want of that one command.
 */
function cdkEntry() {
    const pinned = path.join(INFRA, 'node_modules', 'aws-cdk', 'bin', 'cdk');
    if (existsSync(pinned)) return pinned;
    note('The pinned CDK CLI is not installed, so this runs the one on the PATH: npm ci --prefix infra');
    for (const dir of (process.env.PATH ?? '').split(path.delimiter)) {
        for (const shim of ['cdk', 'cdk.cmd']) {
            if (!existsSync(path.join(dir, shim))) continue;
            // npm's global layout: the shim beside node_modules/aws-cdk.
            const entry = path.join(dir, 'node_modules', 'aws-cdk', 'bin', 'cdk');
            if (existsSync(entry)) return entry;
            // Elsewhere the shim is a symlink to the program itself. A .cmd never is.
            if (shim === 'cdk') {
                try { return realpathSync(path.join(dir, shim)); } catch { /* keep looking */ }
            }
        }
    }
    fail('The CDK CLI is not installed: npm ci --prefix infra');
}

/** `allowFailure` for a step whose failure the caller reports itself: the answer is then whether it worked. */
function cdk(args, { allowFailure = false } = {}) {
    const full = ['--profile', PROFILE, '-c', `env=${ENV}`, ...args];
    show('cdk', full);
    const r = spawnSync(process.execPath, [cdkEntry(), ...full], { cwd: INFRA, stdio: 'inherit' });
    if (r.status !== 0 && !allowFailure) fail(`cdk ${args[0]} ${args[1]} failed with exit code ${r.status}`);
    return r.status === 0;
}

function gh(args) {
    show('gh', args);
    const r = spawnSync('gh', args, { cwd: REPO_ROOT, encoding: 'utf8' });
    return { ok: r.status === 0, out: (r.stdout || '').trim(), error: (r.stderr || '').trim() };
}

function fail(message) {
    console.error(`\n${message}`);
    process.exit(1);
}

function note(message) {
    console.error(message);
}

// ---------------------------------------------------------------------------------------------
// Reading the environment.
// ---------------------------------------------------------------------------------------------

/** A stack's status, or null if there is none. In the profile's Region unless `region` names another. */
function stackStatus(name, region = null) {
    const r = aws(['cloudformation', 'describe-stacks', '--stack-name', name, '--query', 'Stacks[0].StackStatus',
        ...(region ? ['--region', region] : [])], { allowFailure: true });
    if (!r.ok) {
        if (/does not exist/.test(r.error)) return null;
        fail(r.error);
    }
    return r.value;
}

/**
 * Whether the application stack was deployed behind basic auth: its BasicAuth output, 'on' or 'off'
 * (ADR 0101). A stack with no such output is 'on', which every deploy before that output was.
 */
function basicAuth() {
    const r = aws(['cloudformation', 'describe-stacks', '--stack-name', NAMES.appStack,
        '--query', "Stacks[0].Outputs[?OutputKey=='BasicAuth'].OutputValue | [0]"], { allowFailure: true });
    return r.ok && r.value === 'off' ? 'off' : 'on';
}

/**
 * Whether a stack stands with what it made: not absent, and not one whose creation never finished, failed and
 * rolled back, or is being deleted. A first create that failed is ROLLBACK_COMPLETE, which exists and holds
 * nothing.
 */
function stands(status) {
    return status !== null && !/^(REVIEW_IN_PROGRESS|CREATE_IN_PROGRESS|CREATE_FAILED|ROLLBACK_|DELETE_)/.test(status);
}

function databaseStatus() {
    const r = aws(['rds', 'describe-db-instances', '--db-instance-identifier', NAMES.database,
        '--query', 'DBInstances[0].DBInstanceStatus'], { allowFailure: true });
    if (!r.ok) {
        if (/DBInstanceNotFound/.test(r.error)) return null;
        fail(r.error);
    }
    return r.value;
}

/**
 * The services that are up: `web`, or `api` and `ssr` in an environment still in the shape before ADR 0121, or
 * sent back to it by a deploy that failed. A name that is not there is no error.
 */
function services() {
    const r = aws(['ecs', 'describe-services', '--cluster', NAMES.cluster, '--services', 'web', 'api', 'ssr',
        '--query', 'services[?status==`ACTIVE`].{name:serviceName,running:runningCount,desired:desiredCount}'],
        { allowFailure: true });
    return r.ok && Array.isArray(r.value) ? r.value : [];
}

/** Every tagged image in a repository, newest push first. */
function taggedImages(repository) {
    const r = aws(['ecr', 'describe-images', '--repository-name', repository,
        '--query', 'reverse(sort_by(imageDetails[?imageTags], &imagePushedAt))[].{tags:imageTags,pushed:imagePushedAt}'],
        { allowFailure: true });
    if (!r.ok) {
        // Before the Data stack exists there is no repository, and that is "no tags", not an error.
        if (/RepositoryNotFoundException/.test(r.error)) return [];
        fail(r.error);
    }
    return Array.isArray(r.value) ? r.value : [];
}

/**
 * The newest tag present in both repositories, or null. A release is one tag pushed to both;
 * one that is half-pushed, or whose second push failed, must not be the one chosen - and must
 * not stop an older complete one from being.
 */
function newestCommonTag() {
    const ssrTags = new Set(taggedImages(NAMES.ssrRepository).flatMap((image) => image.tags));
    for (const image of taggedImages(NAMES.apiRepository)) {
        const tag = image.tags.find((t) => ssrTags.has(t));
        if (tag) return tag;
    }
    return null;
}

function hasTag(repository, tag) {
    const r = aws(['ecr', 'describe-images', '--repository-name', repository, '--image-ids', `imageTag=${tag}`,
        '--query', 'length(imageDetails)'], { allowFailure: true });
    return r.ok && r.value === 1;
}

/**
 * The site answers through the distribution, behind basic auth at the edge (ADR 0046). Without
 * the pair the proof is the 401 that says the door is on; with MVGL_DEV_BASIC_AUTH set to
 * `user:password`, the proof is /healthz answering Healthy through CloudFront and the
 * balancer. A new distribution can take a few minutes to answer by its alias. A
 * function error rather than a 401 means the store has no key: the function fails closed.
 *
 * Deployed open (ADR 0101), the proof is /healthz answering Healthy to nobody in particular, and
 * the pair is never sent. Which it is, `door` says, from the stack that was just deployed.
 */
async function healthy(door, attempts = 18) {
    const url = `https://${NAMES.host}/healthz`;
    const pair = door === 'off' ? undefined : process.env[WHERE.basicAuthVariable];
    const headers = pair ? { authorization: `Basic ${Buffer.from(pair).toString('base64')}` } : {};
    const answers = door === 'off' || pair;
    const expecting = answers ? '200 Healthy' : 'a 401 at the door';
    for (let i = 1; i <= attempts; i++) {
        try {
            const response = await fetch(url, { headers, signal: AbortSignal.timeout(15_000) });
            const body = (await response.text()).trim();
            if (answers ? response.status === 200 && body === 'Healthy' : response.status === 401) return true;
            note(`  ${url}: ${response.status} ${body.slice(0, 80)} (attempt ${i} of ${attempts}, expecting ${expecting})`);
        } catch (error) {
            note(`  ${url}: ${error.cause?.code ?? error.name} (attempt ${i} of ${attempts})`);
        }
        if (i < attempts) await new Promise((resolve) => setTimeout(resolve, 10_000));
    }
    return false;
}

/**
 * Both processes say they were built from the commit `tag` names (ADR 0059): the SSR server at /version
 * and the API at /api/version, each `{ sha, builtAt }` with the full commit, of which the tag is the first
 * twelve characters. Neither answer is kept at the edge: /api/* is never cached, and /version says
 * `private, no-store`, which the pages policy's minimum TTL of 0 obeys. And `services-stable` returns only
 * once each service is down to one deployment. So the first answer should be the release's, and the few
 * tries are for a request that fails on the way, not for a cache to catch up.
 *
 * Asked only where /healthz was: behind the door without the pair it cannot be, and says so.
 * Answers null when it was not asked, and otherwise whether both answered the tag.
 */
async function answersTag(door, tag, attempts = 6) {
    const pair = door === 'off' ? undefined : process.env[WHERE.basicAuthVariable];
    if (door !== 'off' && !pair) return null;
    const headers = pair ? { authorization: `Basic ${Buffer.from(pair).toString('base64')}` } : {};
    for (const path of ['/version', '/api/version']) {
        const url = `https://${NAMES.host}${path}`;
        let found = null;
        for (let i = 1; i <= attempts; i++) {
            try {
                const response = await fetch(url, { headers, signal: AbortSignal.timeout(15_000) });
                found = response.ok ? (await response.json())?.sha ?? null : `a ${response.status}`;
            } catch (error) {
                found = error.cause?.code ?? error.name;
            }
            if (typeof found === 'string' && found.startsWith(tag)) break;
            note(`  ${url}: ${found ?? 'no sha'} (attempt ${i} of ${attempts}, expecting ${tag}…)`);
            if (i < attempts) await new Promise((resolve) => setTimeout(resolve, 10_000));
        }
        if (typeof found !== 'string' || !found.startsWith(tag)) return false;
        note(`  ${url}: ${found}`);
    }
    return true;
}

// ---------------------------------------------------------------------------------------------
// The pipeline's gate. The variable lives on the GitHub environment the deploy job declares
// (ADR 0044, D-6). Until that environment exists the pipeline does not either, so a missing
// environment is reported and is not a failure.
// ---------------------------------------------------------------------------------------------

function gate(value) {
    const r = gh(['variable', 'set', NAMES.gateVariable, '--repo', REPOSITORY, '--env', NAMES.gitHubEnvironment, '--body', String(value)]);
    if (r.ok) {
        note(`${NAMES.gateVariable} = ${value} on the GitHub environment "${NAMES.gitHubEnvironment}"`);
        return;
    }
    // Only a missing environment is the "no pipeline yet" case. Anything else - an expired gh
    // login, a wrong repository, no permission - would leave the gate saying the opposite of
    // what the environment is, which is the one thing this script exists to prevent.
    if (/HTTP 404/.test(r.error)) {
        note(`The GitHub environment "${NAMES.gitHubEnvironment}" does not exist yet, so there is no pipeline to gate.`);
        return;
    }
    fail(`Could not set ${NAMES.gateVariable} on the GitHub environment "${NAMES.gitHubEnvironment}": ${r.error || r.out}\n`
        + 'Is gh signed in, and run from a checkout of the repository? Fix that, then run this command again.');
}

function gateValue() {
    const r = gh(['variable', 'get', NAMES.gateVariable, '--repo', REPOSITORY, '--env', NAMES.gitHubEnvironment]);
    return r.ok ? r.out : null;
}

// ---------------------------------------------------------------------------------------------
// The commands.
// ---------------------------------------------------------------------------------------------

function status() {
    const app = stackStatus(NAMES.appStack);
    const waf = stackStatus(NAMES.wafStack, NAMES.edgeRegion);
    const edgeAlarms = stackStatus(NAMES.edgeAlarmsStack, NAMES.edgeRegion);
    const edgeAlerts = stackStatus(NAMES.edgeAlertsStack, NAMES.edgeRegion);
    const data = stackStatus(NAMES.dataStack);
    const db = databaseStatus();
    const running = services();
    const tag = newestCommonTag();
    const gateNow = gateValue();

    console.log(`Environment: ${ENV} (profile ${PROFILE})`);
    console.log(`  ${NAMES.dataStack}: ${data ?? 'absent'}`);
    console.log(`  ${NAMES.appStack}:  ${app ?? 'absent'}`);
    if (app !== null) console.log(`  basic auth at the edge: ${basicAuth()}`);
    console.log(`  ${NAMES.wafStack}:  ${waf ?? 'absent'} (${NAMES.edgeRegion})`);
    console.log(`  ${NAMES.edgeAlarmsStack}:  ${edgeAlarms ?? 'absent'} (${NAMES.edgeRegion})`);
    console.log(`  ${NAMES.edgeAlertsStack}:  ${edgeAlerts ?? 'absent'} (${NAMES.edgeRegion}, long-lived, deployed by hand)`);
    // Production's holding page answers by the names its application stack takes, so which of the two
    // is there is the first thing to know about it (ADR 0066 §8, 0103).
    if (WHERE.production) {
        console.log(`  ${NAMES.holdingStack}: ${stackStatus(NAMES.holdingStack, NAMES.edgeRegion) ?? 'absent'} (${NAMES.edgeRegion})`);
    }
    console.log(`  database ${NAMES.database}: ${db ?? 'absent'}`);
    console.log(`  services: ${running.length === 0 ? 'none' : running.map((s) => `${s.name} ${s.running}/${s.desired}`).join(', ')}`);
    console.log(`  newest tag in both repositories: ${tag ?? 'none pushed yet'}`);
    console.log(`  ${NAMES.gateVariable}: ${gateNow ?? 'not set (no pipeline environment yet)'}`);

    // DELETE_FAILED is still there, and still bills: up, for the cost row as for the notes below.
    const appUp = app !== null && !/DELETE_(IN_PROGRESS|COMPLETE)/.test(app);
    const wafUp = waf !== null && !/DELETE_COMPLETE/.test(waf);
    const dbUp = db === 'available';
    const row = appUp && dbUp ? COST.awake : appUp ? COST.broken : dbUp ? COST.appOnly : COST.parked;
    console.log(`  cost row: ${row}`);
    if (wafUp && app === null) console.log(`  note: ${COST.aclLeft}.`);
    if (edgeAlarms !== null && !/DELETE_COMPLETE/.test(edgeAlarms) && app === null) {
        console.log(`  note: ${NAMES.edgeAlarmsStack} outlived the application stack and watches a distribution that is gone. Park again to destroy it.`);
    }
    // Up with nothing watching its edge: a resume whose alarm deploy failed carries on and gates the pipeline
    // on, and the pipeline never deploys the alarms, so this note is where that stays visible (ADR 0110).
    if (appUp && !stands(edgeAlarms)) {
        console.log(`  note: ${NAMES.appStack} is up and ${NAMES.edgeAlarmsStack} is ${edgeAlarms ?? 'absent'}, so nothing watches the edge. `
            + `Deploy it: cdk deploy ${NAMES.edgeAlarmsStack} --exclusively --profile ${PROFILE} -c env=${ENV}`);
    }
    if (stands(edgeAlarms) && !stands(edgeAlerts)) {
        console.log(`  note: the edge's alarms stand, and ${NAMES.edgeAlertsStack}, whose topic they send to, does not: they tell nobody (infra/README.md, "Alarms").`);
    }
    if (app === 'DELETE_FAILED') {
        console.log(`  note: ${NAMES.appStack} failed to delete and still bills. CloudFormation's events say why; park again once that is fixed.`);
    }
    if (db === 'stopped') {
        console.log('  note: RDS restarts a stopped instance by itself after seven days; park again or schedule a stop for longer.');
    }
}

function park() {
    // Production is not parked. Its application stack is what answers at the domain, and nothing here
    // would put the holding page back in its place; taking production down is a decision made by hand,
    // stack by stack, never a default of a script whose other environment is parked every week.
    if (WHERE.production) {
        fail('Production is never parked: this would destroy the stack that answers at the domain and stop its database. '
            + 'If that is meant, do it by hand, by name.');
    }

    // The gate first: a Deploy dev run started while the stack is being destroyed must not
    // redeploy it, and if the gate cannot be set at all, nothing is torn down.
    gate(false);

    // The edge's alarms first: they read the distribution's id from App, and a destroy of App would take
    // them along anyway, since cdk destroys a stack's dependents with it. By name, so that one left over
    // from a park that stopped halfway, with App already gone, goes too (ADR 0110).
    if (stackStatus(NAMES.edgeAlarmsStack, NAMES.edgeRegion) === null) {
        note(`${NAMES.edgeAlarmsStack} is already gone.`);
    } else {
        note(`Destroying ${NAMES.edgeAlarmsStack} in ${NAMES.edgeRegion}: the edge's alarms.`);
        cdk(['destroy', NAMES.edgeAlarmsStack, '--exclusively', '-c', 'imageTag=parked', '--force']);
    }

    const app = stackStatus(NAMES.appStack);
    if (app === null) {
        note(`${NAMES.appStack} is already gone.`);
    } else {
        // Synthesised without an imageTag the application stack carries an error, and whether the
        // CLI acts on a destroy over one is not something to find out while parking; for a destroy
        // any value names it (the walkthrough's lever 3). Nothing in the data stack is touched.
        note(`Destroying ${NAMES.appStack}. The distribution goes with it, which alone takes several minutes.`);
        cdk(['destroy', NAMES.appStack, '-c', 'imageTag=parked', '--force']);
    }

    // Only now the database: /healthz checks no dependency, so with the database stopped first
    // ECS would keep both tasks running, and billing, while every page failed.
    const db = databaseStatus();
    if (db === null) {
        note(`Database ${NAMES.database}: absent.`);
    } else if (db === 'stopped' || db === 'stopping') {
        note(`Database ${NAMES.database}: already ${db}.`);
    } else {
        // Starting, backing up, modifying: a stop is refused until it is available, and a park
        // that quietly skipped it would leave the instance billing while reporting the idle floor.
        if (db !== 'available') {
            note(`Database ${NAMES.database} is "${db}". Waiting for it to be available so it can be stopped…`);
            aws(['rds', 'wait', 'db-instance-available', '--db-instance-identifier', NAMES.database]);
        }
        aws(['rds', 'stop-db-instance', '--db-instance-identifier', NAMES.database, '--query', 'DBInstance.DBInstanceStatus']);
        note(`Database ${NAMES.database}: stopping. Instance hours stop; storage and backups keep billing.`);
    }

    // Last, because it is the cheapest thing left billing, about $21 a month and less from February 2027, and a failure here must not
    // keep the database from stopping. Never before App: the distribution holds the ACL, and AWS WAF
    // refuses to delete an ACL something still uses. --exclusively, because App depends on this stack,
    // and a destroy without it selects the stacks that depend on the one named (ADR 0098).
    if (stackStatus(NAMES.wafStack, NAMES.edgeRegion) === null) {
        note(`${NAMES.wafStack} is already gone.`);
    } else {
        note(`Destroying ${NAMES.wafStack} in ${NAMES.edgeRegion}: the web ACL and the log of what it refused.`);
        cdk(['destroy', NAMES.wafStack, '--exclusively', '-c', 'imageTag=parked', '--force']);
    }

    console.log('');
    status();
}

/**
 * A stopped instance is pinned to its availability zone, and a small class can be out of
 * capacity there for a while - the first resume of this environment was refused with
 * InsufficientDBInstanceCapacity. That is AWS's problem, not a mistake, and the answer is to ask
 * again: once a minute, for up to twenty minutes, saying so each time.
 */
async function startDatabase(attempts = 20) {
    for (let i = 1; i <= attempts; i++) {
        const r = aws(['rds', 'start-db-instance', '--db-instance-identifier', NAMES.database,
            '--query', 'DBInstance.DBInstanceStatus'], { allowFailure: true });
        if (r.ok) return;
        if (!/InsufficientDBInstanceCapacity/.test(r.error)) fail(r.error);
        note(`  No capacity for the database's instance class in its availability zone right now `
            + `(attempt ${i} of ${attempts}). Asking again in a minute…`);
        if (i < attempts) await new Promise((resolve) => setTimeout(resolve, 60_000));
    }
    fail('AWS had no capacity for the database for twenty minutes. Try again later, or change the instance class in DataStack.');
}

/**
 * Migration tasks ECS still means to run: pending, starting or running. A resume that stopped waiting
 * for its own leaves one, and so can a Deploy dev run in flight.
 */
function runningMigrations() {
    const r = aws(['ecs', 'list-tasks', '--cluster', NAMES.cluster, '--family', NAMES.migrateTask,
        '--desired-status', 'RUNNING', '--query', 'taskArns']);
    return Array.isArray(r.value) ? r.value : [];
}

/**
 * Waits for a task to stop, and says how it stopped. A loop of its own rather than `aws ecs wait
 * tasks-stopped`, whose hundred checks six seconds apart give up at ten minutes - which a cold image
 * pull and a long migration can reach - and leave the task running behind an error that reads like
 * a failure to retry.
 */
async function stoppedTask(task, minutes = 30) {
    const deadline = Date.now() + minutes * 60_000;
    let last = null;
    for (;;) {
        const now = aws(['ecs', 'describe-tasks', '--cluster', NAMES.cluster, '--tasks', task,
            '--query', 'tasks[0].{status: lastStatus, exit: containers[0].exitCode, reason: stoppedReason}']).value;
        if (now?.status === 'STOPPED') return now;
        if (now?.status !== last) note(`  ${now?.status ?? 'not found yet'}…`);
        last = now?.status;
        if (Date.now() >= deadline) {
            fail(`Migration task ${task} has not stopped after ${minutes} minutes, and is still running. Nothing was `
                + `deployed and the gate stays off. Do not resume again until it has stopped - a second migration `
                + `would race it through the same migrations. Its log is in ${NAMES.migrateLogGroup}.`);
        }
        await new Promise((resolve) => setTimeout(resolve, 15_000));
    }
}

/**
 * The migrations, at the tag about to be deployed, before anything serves it - the same three steps
 * Deploy dev runs before every release. A run of that job while parked pushes images and skips its
 * migrations along with its deploy, so the newest tag can need migrations the database has never
 * had; and outside Development the application never migrates itself, so an API
 * against the old schema passes /healthz and fails on its first query.
 *
 * The task definition is deployed first, because it names its image by tag. The task runs where the
 * API's would, on the Data stack's subnets and security group, and its log is printed whatever it
 * answers. A failure stops the resume here: nothing is deployed, and the gate stays off. One already
 * running stops it before it starts, since two would race each other through the same migrations -
 * the reason migrating is a step of its own (CLAUDE.md).
 */
async function migrate(tag) {
    const running = runningMigrations();
    if (running.length > 0) {
        fail(`A migration task is already running (${running.join(', ')}): from a resume that stopped waiting `
            + `for it, or from ${PIPELINE}. Two at once would race through the same migrations. Wait for it to stop, `
            + 'then resume again.');
    }

    note(`Deploying ${NAMES.migrateStack} at image tag ${tag}.`);
    // --exclusively: the Data stack is not redeployed as a dependency.
    cdk(['deploy', NAMES.migrateStack, '--exclusively', '-c', `imageTag=${tag}`, '--require-approval', 'never']);

    const outputs = aws(['cloudformation', 'describe-stacks', '--stack-name', NAMES.dataStack,
        '--query', 'Stacks[0].Outputs']).value ?? [];
    const output = (key) => outputs.find((o) => o.OutputKey === key)?.OutputValue
        ?? fail(`${NAMES.dataStack} has no ${key} output.`);
    const network = `awsvpcConfiguration={subnets=[${output('TaskSubnetIds')}],`
        + `securityGroups=[${output('ApiSecurityGroupId')}],assignPublicIp=ENABLED}`;

    const started = aws(['ecs', 'run-task', '--cluster', NAMES.cluster, '--task-definition', NAMES.migrateTask,
        '--launch-type', 'FARGATE', '--network-configuration', network,
        '--query', '{task: tasks[0].taskArn, failures: failures}']).value;
    if (!started?.task) fail(`The migration task did not start: ${JSON.stringify(started?.failures ?? [])}`);

    note(`Migration task ${started.task}. Waiting for it to finish…`);
    const stopped = await stoppedTask(started.task);

    // Best effort, as the pipeline's is: the log says what happened, and its absence changes nothing.
    // This task's stream alone - MigrateStack's stream prefix, its container's name, the task's id -
    // and not the group's last half hour, which holds an earlier resume's run or the pipeline's too,
    // printed as though they were this one's.
    const stream = `migrate/migrate/${started.task.split('/').pop()}`;
    const log = aws(['logs', 'tail', NAMES.migrateLogGroup, '--log-stream-names', stream,
        '--since', '1h', '--format', 'short'], { allowFailure: true, raw: true });
    if (log.ok && log.value) note(log.value);

    // An exit code of null is a container that never ran - an image it could not pull, say.
    if (stopped?.exit !== 0) {
        fail(`The migration task exited with ${stopped?.exit ?? 'no exit code'} (${stopped?.reason ?? 'no reason given'}). `
            + `${NAMES.appStack} was not deployed and the gate stays off; fix the cause and resume again.`);
    }
    note('Migrated.');
}

/**
 * The App stack does not deploy in an account where a parameter it reads was never set by hand: the admin's,
 * IGDB's pair or Turnstile's. CloudFormation looks for each as it builds the change set (ADR 0102, 0121).
 * Asked here first, so that a resume says so before it has waited for the database, migrated it and made the
 * web ACL, and so that production's first says so while the holding page still answers. Their names alone are
 * read, never a value.
 */
function requireHandSetParameters() {
    const found = aws(['ssm', 'get-parameters', '--names', ...WHERE.handSetParameters, '--query', 'Parameters[].Name']).value ?? [];
    const missing = WHERE.handSetParameters.filter((name) => !found.includes(name));
    if (missing.length === 0) return;
    fail(`${NAMES.appStack} does not deploy without these parameters, which nobody has set in this account:\n`
        + missing.map((name) => `  ${name}\n`).join('')
        + 'infra/README.md says how, under "Who the admin is", "IGDB\'s keys" and "Turnstile, for sign-up".'
        + (missing.includes(WHERE.adminParameter)
            ? ` Until an account is the admin:\n  aws ssm put-parameter --profile ${PROFILE} --name ${WHERE.adminParameter} --type String --value none`
            : ''));
}

/**
 * Production's application stack answers by the names the holding page's stack holds, and CloudFront
 * gives a name to one distribution at a time: deployed over it, the stack fails on its distribution,
 * minutes in, and rolls back (ADR 0066 §8). So a resume stops here while that stack exists, just
 * before the application stack and after everything that has no use for those names: the migration
 * and the web ACL are made while the holding page still answers, where whatever goes wrong in either
 * costs the domain nothing. Destroying it is the moment the domain stops answering, which is the
 * owner's to choose, and so is never done here.
 */
function requireNoHoldingPage() {
    const holding = holdingPage();
    if (!holding) return;
    fail(`Everything before ${NAMES.appStack} is done. ${NAMES.holdingStack} is ${holding} in ${NAMES.edgeRegion}, and it holds the names ${NAMES.appStack} answers by. `
        + 'Destroy it, when the domain may stop answering for the minutes that follow (ADR 0066 §8, 0103), and run this again:\n'
        + `  cdk destroy ${NAMES.holdingStack} --profile ${PROFILE} -c env=${ENV}`);
}

/** The holding page's stack's status while it stands; null once it is gone, or where there never was one. */
function holdingPage() {
    const holding = stackStatus(NAMES.holdingStack, NAMES.edgeRegion);
    return holding === null || holding === 'DELETE_COMPLETE' ? null : holding;
}

async function resume() {
    requireHandSetParameters();
    const holding = holdingPage();
    if (holding) {
        note(`${NAMES.holdingStack} is ${holding}, so this run stops before ${NAMES.appStack}: it migrates the database and deploys ${NAMES.wafStack}, which the holding page has no part in.`);
    }
    const db = databaseStatus();
    if (db === null) fail(`Database ${NAMES.database} does not exist. Deploy ${NAMES.dataStack} first.`);
    if (db === 'stopped') {
        await startDatabase();
        note('Database starting — AWS says this can take from minutes to hours. Waiting…');
    } else if (db === 'stopping') {
        fail('The database is still stopping. Wait until it reports "stopped", then run this again.');
    } else if (db !== 'available') {
        note(`Database is "${db}". Waiting for it to become available…`);
    }
    if (db !== 'available') {
        aws(['rds', 'wait', 'db-instance-available', '--db-instance-identifier', NAMES.database]);
    }

    const chosen = option('--tag', null);
    if (chosen && (!hasTag(NAMES.apiRepository, chosen) || !hasTag(NAMES.ssrRepository, chosen))) {
        fail(`Tag ${chosen} is not in both ${NAMES.apiRepository} and ${NAMES.ssrRepository}.`);
    }
    const tag = chosen ?? newestCommonTag();
    if (!tag) fail(`No tag is present in both ${NAMES.apiRepository} and ${NAMES.ssrRepository}. Run ${PIPELINE} to build and push one first (ADR 0099).`);

    // Before the application: the database is available now, and the tag is the one about to serve.
    await migrate(tag);

    // The web ACL before the distribution that names it: App reads the ACL's ARN from this stack's
    // outputs when it deploys, and fails if there is none (ADR 0098). --exclusively, as every deploy
    // here is, though this stack depends on nothing.
    note(`Deploying ${NAMES.wafStack} in ${NAMES.edgeRegion}: the edge's web ACL and its rules.`);
    cdk(['deploy', NAMES.wafStack, '--exclusively', '-c', `imageTag=${tag}`, '--require-approval', 'never']);

    // Here, and not at the top: only the application stack takes the holding page's names.
    requireNoHoldingPage();

    note(`Deploying ${NAMES.appStack} at image tag ${tag}.`);

    // --exclusively: the Data stack is not redeployed as a dependency. The stack includes the
    // distribution and its private way in to the balancer, so this takes many minutes longer than
    // the service alone would.
    cdk(['deploy', NAMES.appStack, '--exclusively', '-c', `imageTag=${tag}`, '--require-approval', 'never']);

    // The edge's alarms, which read the new distribution's id from App, so after it, and before the checks
    // below: an environment that is up is watched (ADR 0110). They send to a topic another stack makes, by
    // its name, and alarm into nothing until it stands: said, not refused, so that deploying that stack
    // later needs no second resume. And a failure here is said, not fatal either: App is up and billing by
    // now, and stopping would leave it so with the gate off, for want of alarms one command restores.
    const edgeAlerts = stackStatus(NAMES.edgeAlertsStack, NAMES.edgeRegion);
    if (!stands(edgeAlerts)) {
        note(`${NAMES.edgeAlertsStack} is ${edgeAlerts ?? 'not deployed'} in ${NAMES.edgeRegion}, so the edge's alarms will tell nobody until it stands `
            + '(infra/README.md, "Alarms").');
    }
    note(`Deploying ${NAMES.edgeAlarmsStack} in ${NAMES.edgeRegion}: the edge's alarms, on the new distribution.`);
    const watched = cdk(['deploy', NAMES.edgeAlarmsStack, '--exclusively', '-c', `imageTag=${tag}`, '--require-approval', 'never'],
        { allowFailure: true });
    if (!watched) note(`${NAMES.edgeAlarmsStack} did not deploy; the resume carries on, and says so again at the end.`);

    note('Waiting for the service to be stable…');
    aws(['ecs', 'wait', 'services-stable', '--cluster', NAMES.cluster, '--services', 'web']);

    const door = basicAuth();
    note(`Checking https://${NAMES.host}/healthz through the distribution — a new one can take a few minutes to answer by its alias.`);
    if (!(await healthy(door))) {
        // The gate stays off: an environment that cannot be shown to answer is not one Deploy dev
        // should deploy to. This command is safe to repeat once the cause is fixed.
        fail(`https://${NAMES.host}/healthz did not answer as expected, so the gate stays off. `
            + (door === 'off'
                ? `${NAMES.appStack} was deployed open, so a 401 means the viewer-request function still asks for the pair.`
                : 'A function error rather than a 401 means the basic-auth key is not in the store: set it, then `resume` again.'));
    }
    note(door === 'off'
        ? 'Healthy, through the distribution, to anybody: the site is deployed without basic auth (ADR 0101).'
        : process.env[WHERE.basicAuthVariable]
            ? 'Healthy, through the distribution.'
            : `The door is on: a 401 without credentials. Set ${WHERE.basicAuthVariable} to user:password for the stronger check.`);

    // What answers is what was deployed: an image built from another commit, or without the commit at all
    // ("unknown"), is a release this run did not make, and the gate stays off as it does for an unhealthy site.
    note(`Checking that /version and /api/version answer the commit ${tag} names.`);
    const deployed = await answersTag(door, tag);
    if (deployed === false) {
        fail(`The site does not answer the commit ${tag} names at /version and /api/version, so the gate stays off. `
            + `${NAMES.appStack} was deployed at ${tag}: the images under that tag were built from another commit, or `
            + 'without one. Their build arguments are in the deploy workflow; resume again at a tag it pushed.');
    }
    if (deployed === null) note(`Which commit answers was not asked: it is behind the door, and ${WHERE.basicAuthVariable} is not set.`);

    gate(true);
    if (!watched) {
        note('');
        note(`The environment is up and gated on, and nothing watches its edge: ${NAMES.edgeAlarmsStack} failed to deploy, `
            + 'and its output above says why. Once that is fixed:');
        note(`  cdk deploy ${NAMES.edgeAlarmsStack} --exclusively --profile ${PROFILE} -c env=${ENV} -c imageTag=${tag}`);
    }
    console.log('');
    status();
}

const COMMANDS = { status, park, resume };

if (!COMMANDS[COMMAND]) {
    console.error('Usage: node scripts/dev-env.mjs <status|park|resume> [--env dev|prod] [--profile mvgl-<env>] [--tag <sha>]');
    process.exit(1);
}

await COMMANDS[COMMAND]();
