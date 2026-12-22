/*
 * audit-nuget.mjs — NuGet's own audit of a solution or a project, failing on what it finds (ADR 0061).
 *
 *   node scripts/audit-nuget.mjs <solution or project>
 *
 * NuGet audits every package it resolves, direct and transitive, at every severity
 * (Directory.Build.props), and any restore warns of what it finds. This restores with those warnings
 * made errors: NU1901 to NU1904, from low to critical, and NU1900, an audit that could not read the
 * advisory data and would otherwise pass as clean. `dotnet list package --vulnerable` is not used: it
 * exits 0 whatever it finds.
 *
 * A pull request answers only for what it brings, as in the client's scripts/audit.mjs. CI gives it
 * AUDIT_BASE, a checkout of the commit it would merge into, and a finding is then only a warning if the
 * same restore there has it too, for the same package in the same project: one that only a test project
 * resolved is new once the API does. Without AUDIT_BASE, as on master, every day and by hand, every
 * finding fails.
 *
 * The restore's exit code decides, and its text is read only to compare a failure with the base's. A
 * failure this cannot read as findings, all of it, is a failure.
 */

import { spawnSync } from 'node:child_process';
import { existsSync, realpathSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const target = process.argv[2];
if (!target) {
    console.error('usage: node scripts/audit-nuget.mjs <solution or project, from the root>');
    process.exit(2);
}

const FINDING = /^Package '([^']+)' (\S+) has a known (\w+) severity vulnerability, (https:\/\/\S+?)\.?$/;

/** The findings of one checkout's restore, by project, package and advisory. Empty when it is clean. */
function audit(root) {
    // --force, because a restore with nothing to do audits nothing again. English, because it is read.
    const run = spawnSync(
        'dotnet',
        ['restore', target, '--force', '--tl:off', '-warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904'],
        { cwd: root, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024, env: { ...process.env, DOTNET_CLI_UI_LANGUAGE: 'en' } },
    );
    const findings = new Map();
    if (run.status === 0) return findings;

    // `<project> : error NU1903: <text> [<project or solution>]`, once for each project it reaches.
    const output = `${run.stdout ?? ''}\n${run.stderr ?? ''}`;
    const errors = [...output.matchAll(/^(.*?)\berror(?: ([A-Z]+\d+))?\s*: (.*?)(?: \[[^\]]*\])?\s*$/gm)];
    const unread = errors.filter(([, before, code, text]) => {
        const finding = /^NU190[1-4]$/.test(code) && FINDING.exec(text.trim());
        if (!finding) return true;
        const [, name, version, severity, url] = finding;
        // From the checkout's own root, which is how the same project is known in both. dotnet names the real path.
        const project = relative(realpathSync(root), before.replace(/\s*:\s*$/, '').trim());
        findings.set(
            `${project} ${name} ${url}`,
            `${name} ${version} in ${project} has a known ${severity} severity vulnerability (${url}).`,
        );
        return false;
    });
    if (findings.size === 0 || unread.length > 0) {
        console.error(`The restore of ${target} in ${root} failed for something other than a known vulnerability:`);
        console.error(run.error?.message ?? output.trim());
        process.exit(1);
    }
    return findings;
}

const found = audit(fileURLToPath(new URL('..', import.meta.url)));
if (found.size === 0) {
    console.log(`No known vulnerabilities in what ${target} restores.`);
    process.exit(0);
}

// The base is restored only once something is found here, so a clean pull request restores once. A
// project the base does not have yet had nothing in it.
let inBase = new Map();
if (process.env.AUDIT_BASE) {
    const base = resolve(process.env.AUDIT_BASE);
    if (!existsSync(base)) {
        console.error(`AUDIT_BASE names ${base}, which is not there, so there is nothing to compare with.`);
        process.exit(1);
    }
    if (existsSync(join(base, target))) inBase = audit(base);
}

const problems = [];
for (const [key, finding] of found) {
    if (!inBase.has(key)) {
        problems.push(finding);
        continue;
    }
    // On a runner, an annotation, so that what passes with a warning is still seen on the pull request.
    const mark = process.env.GITHUB_ACTIONS ? '::warning::' : 'warning: ';
    console.log(`${mark}${finding} The base branch has it too, so it is not this pull request's to fix.`);
}

if (problems.length > 0) {
    console.error(`\n${problems.length} to fix before this passes:`);
    for (const problem of problems) console.error(`  ${problem}`);
    process.exit(1);
}
