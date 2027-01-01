/*
 * check-site.mjs — that site.mjs still says what infra/src/Infra/Site.cs decides.
 *
 *   node scripts/check-site.mjs <env> [<cdk.out>]
 *
 * site.mjs restates members of Site.cs for dev-env.mjs and dev-check.mjs, and the acceptance
 * test expects of a site what it says: the names that redirect, whether a crawler may index it, and
 * whether a game page is behind the web ACL's challenge.
 * A change to Site.cs that missed it would leave that test checking the old rules. So this compares
 * it with what the CDK app synthesised for the environment, which is Site.cs at work: the names on
 * the distribution, on the certificate and in the zone, where the App stack says the site answers,
 * whether the SSR server is told it is indexable, which rules the web ACL holds, and which parameters
 * set by hand the App stack looks for, since dev-env.mjs's resume asks for the same ones before it starts.
 *
 * And one number no script reads, held the same way so that neither environment's changes unsaid:
 * how many days of backups the database keeps (ADR 0107).
 *
 * CI's Infrastructure job runs it after each synthesis. By hand, synthesise first, from infra/:
 * `cdk synth -c env=<env> -c imageTag=<any>`. It reads files and asks nothing of anybody.
 */

import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import { site } from './site.mjs';

const [env, out] = process.argv.slice(2);
if (!env) {
    console.error('usage: node scripts/check-site.mjs <env> [<cdk.out>]');
    process.exit(2);
}
const dir = resolve(out ?? join(dirname(fileURLToPath(import.meta.url)), '..', 'infra', 'cdk.out'));
const where = site(env);

function template(stack) {
    const path = join(dir, `Mvgl-${env}-${stack}.template.json`);
    try {
        return JSON.parse(readFileSync(path, 'utf8'));
    } catch (error) {
        console.error(`${path} could not be read (${error.code ?? error.message}). Synthesise ${env} first.`);
        process.exit(2);
    }
}

/** The properties of every resource of a type in a template. */
const resources = (from, type) => Object.values(from.Resources ?? {}).filter((r) => r.Type === type).map((r) => r.Properties);

let failed = 0;
function same(what, synthesised, restated) {
    const [a, b] = [JSON.stringify(synthesised), JSON.stringify(restated)];
    if (a !== b) failed++;
    console.log(a === b ? `ok   ${what}: ${a}` : `FAIL ${what}: synthesised ${a}, and site.mjs says ${b}`);
}

const app = template('App');
const certificate = template('EdgeCert');
const data = template('Data');
const waf = template('Waf');
const names = [where.host, ...where.redirectedHosts];

console.log(`scripts/site.mjs against what was synthesised for ${env}, in ${dir}`);
same("the distribution's names",
    resources(app, 'AWS::CloudFront::Distribution').map((d) => d.DistributionConfig.Aliases ?? []), [names]);
same("the certificate's names",
    resources(certificate, 'AWS::CertificateManager::Certificate').map((c) => [c.DomainName, ...(c.SubjectAlternativeNames ?? [])]), [names]);
// Each name whole and once, with its closing dot: a record named for the host inside a zone of the
// same name is that name, not the name twice over.
same('the records that point each name at the distribution',
    resources(app, 'AWS::Route53::RecordSet').map((record) => `${record.Type} ${record.Name}`).sort(),
    names.flatMap((name) => [`A ${name}.`, `AAAA ${name}.`]).sort());
same('where the App stack says the site answers', app.Outputs?.SiteUrl?.Value, `https://${where.host}`);
same('whether the SSR server is told the site is indexable',
    resources(app, 'AWS::ECS::TaskDefinition')
        .flatMap((task) => task.ContainerDefinitions ?? [])
        .some((container) => (container.Environment ?? []).some((e) => e.Name === 'SITE_INDEXABLE' && e.Value === 'true')),
    where.indexable);
// CloudFormation refuses a change set where one of these does not exist. One the stack asked for and resume did
// not would stop production's first deploy after its holding page was gone.
same('the parameters set by hand that the App stack does not deploy without',
    Object.values(app.Parameters ?? {})
        .filter((parameter) => parameter.Type.startsWith('AWS::SSM::Parameter::'))
        .map((parameter) => parameter.Default)
        // Ours alone: the CDK has every stack look for its bootstrap's version, which `cdk bootstrap` sets.
        .filter((name) => name.startsWith('/mvgl/'))
        .sort(),
    [...where.handSetParameters].sort());
// The one rule that decides who gets a game page: found by its name, so that its going is a failure too.
same("whether the challenge on game pages lets a crawler by on its User-Agent",
    resources(waf, 'AWS::WAFv2::WebACL').flatMap((acl) => acl.Rules)
        .filter((rule) => rule.Name === 'challenge-game-pages' && rule.Action?.Challenge !== undefined)
        .map((rule) => JSON.stringify(rule.Statement).includes('"user-agent"')),
    [where.trustsCrawlerNames]);
// Read with no default: a template that stopped saying how long fails here, where a missing number
// read as RDS's own default would pass as nothing having changed.
same('how many days of backups the database keeps',
    resources(data, 'AWS::RDS::DBInstance').map((database) => database.BackupRetentionPeriod), [where.backupRetentionDays]);

if (failed > 0) {
    console.log(`\n${failed} difference(s). infra/src/Infra/Site.cs decides each of these, and scripts/site.mjs restates it: change it there.`);
    process.exit(1);
}
console.log('\nscripts/site.mjs agrees with Site.cs.');
