/**
 * The client's dependency audits, run by `npm run audit`, `npm run audit:lighthouse` and
 * `npm run audit:infra` and by CI's Dependency audit job (ADR 0061).
 *
 * `npm audit` over everything a lock file installs, devDependencies included, since those run on every
 * developer's machine and in CI. An advisory rated high or critical fails. A lower one is printed and
 * passes; Dependabot's security updates propose the fix for it anyway. Three lock files are audited,
 * each on its own: the client's, by default, Lighthouse CI's (`lighthouse`, ADR 0068 §9), and the CDK
 * CLI's (`../infra`), which Deploy dev runs with the deploy role (#339). That one names a single package,
 * which bundles its own dependencies, so an advisory reaches it only when it is published against
 * aws-cdk itself.
 *
 * npm has no list of advisories to set aside, so this is that list, one for each lock file. An advisory
 * goes in `ACCEPTED` only when nothing fixes it. When a fixed version exists the answer is to take it: in
 * the client, through `overrides` in package.json if the package that depends on it has not caught up;
 * in Lighthouse CI's tree only where its dependents' ranges allow, since 0068 §9 does not override a
 * tool's dependencies under it, so there an advisory whose fix is out of range is listed. An entry says
 * why the advisory does not apply here and the day it is looked at again. An entry past its day fails,
 * and so does one that matches nothing the audit found, so the list cannot outlive its reasons.
 *
 * Reads the lock file only, so it needs no `npm ci` first. Prints every advisory it finds, and exits
 * non-zero if one at high or above is not accepted, or if npm could not produce a report at all.
 */
import { spawnSync } from 'node:child_process';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

/** @type {Record<string, { advisory: string, reason: string, until: string }[]>} */
const ACCEPTED = {
    // The client's own lock file.
    '.': [],
    // Lighthouse CI's. The audit runs `lhci collect`, `assert` and `upload` to the filesystem, in
    // Playwright's Chromium, launched by its path; nothing else of LHCI's runs, here or in CI. Empty since
    // @lhci/cli 0.16.1 (2026-11-30), whose tree has none of the five highs listed here before: basic-ftp
    // is 6.2.6 under proxy-agent 8, zod is 4 under chromium-bidi, and neither extract-zip nor tmp is in it.
    // A bump that clears an entry has to remove it in the same pull request, which Dependabot cannot do,
    // so its update to this tree fails here until somebody does (ADR 0068 §9).
    lighthouse: [],
    // The CDK CLI's, beside the CDK app (#339). A fix is taken by moving the pin in infra/package.json.
    '../infra': [],
};

const folder = process.argv[2] ?? '.';
if (!Object.hasOwn(ACCEPTED, folder)) {
    console.error(`No lock file is audited as '${folder}': name one of ${Object.keys(ACCEPTED).join(', ')}.`);
    process.exit(1);
}
const accepted = ACCEPTED[folder];

const FAILS = new Set(['high', 'critical']);

// The npm running this script when it is run through `npm run`; any npm on the path otherwise. Told
// the folder by --prefix, which a non-global command takes as the project to work in, rather than by
// the working directory, which the npm running this script may have recorded in the environment.
const prefix = resolve(fileURLToPath(new URL('..', import.meta.url)), folder);
const options = { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 };
const run = process.env.npm_execpath
    ? spawnSync(process.execPath, [process.env.npm_execpath, 'audit', '--json', '--prefix', prefix], options)
    : spawnSync(`npm audit --json --prefix "${prefix}"`, { ...options, shell: true });

let report;
try {
    report = JSON.parse(run.stdout);
} catch {
    report = undefined;
}
// An audit that could not ask the registry is not a clean one.
if (!report || typeof report.vulnerabilities !== 'object' || report.vulnerabilities === null) {
    console.error('npm audit produced no report, so nothing was checked.');
    console.error(report?.error?.summary ?? run.error?.message ?? run.stderr ?? run.stdout);
    process.exit(1);
}

// Each advisory once, however many packages it reaches. A package listed only because it depends on
// another vulnerable one names that package in `via` rather than an advisory.
const found = new Map();
for (const vulnerability of Object.values(report.vulnerabilities)) {
    for (const via of vulnerability.via) {
        if (typeof via === 'object' && via.url && !found.has(via.url)) found.set(via.url, via);
    }
}

const today = new Date().toISOString().slice(0, 10);
const problems = [];

for (const advisory of found.values()) {
    const entry = accepted.find(candidate => candidate.advisory === advisory.url);
    const note = entry ? `, accepted until ${entry.until}` : '';
    console.log(`${advisory.severity}: ${advisory.name} ${advisory.range}, ${advisory.title} (${advisory.url}${note})`);
    if (FAILS.has(advisory.severity) && !entry) {
        problems.push(`${advisory.name}: ${advisory.title} is rated ${advisory.severity} (${advisory.url}).`);
    }
}

for (const entry of accepted) {
    // Days are compared as text, which is right only for a day written in full: '2026-9-30' would sort
    // after today and a missing day would never expire, so either is refused.
    const day = typeof entry.until === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(entry.until)
        && !Number.isNaN(Date.parse(entry.until));
    if (!day || typeof entry.reason !== 'string' || entry.reason.trim() === '') {
        problems.push(`${entry.advisory} is accepted without a reason and a day written YYYY-MM-DD.`);
    } else if (!found.has(entry.advisory)) {
        problems.push(`${entry.advisory} is accepted but the audit no longer finds it; remove the entry.`);
    } else if (entry.until < today) {
        problems.push(`${entry.advisory} was accepted until ${entry.until}; look at it again.`);
    }
}

const packages = report.metadata?.dependencies?.total ?? 'the';
if (found.size === 0) console.log(`No known vulnerabilities in ${packages} packages.`);

if (problems.length > 0) {
    console.error(`\n${problems.length} to fix before this passes:`);
    for (const problem of problems) console.error(`  ${problem}`);
    process.exit(1);
}
