/*
 * audit.test.mjs — node --test scripts/audit.test.mjs. CI's Dependency audit runs it.
 *
 * What the two audits, audit-nuget.mjs and the client's scripts/audit.mjs, make of a pull request's
 * base (ADR 0061 §2). That comparison runs only on a day when something is already vulnerable, so
 * nothing else would notice it break. npm and dotnet are stand-ins that answer for the checkout or for
 * its base; dotnet's is a shell script, so this does not run on Windows.
 */

import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { chmodSync, copyFileSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';
import { after, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const temp = mkdtempSync(join(tmpdir(), 'mvgl-audit-'));
after(() => rmSync(temp, { recursive: true, force: true }));

const base = join(temp, 'base');
mkdirSync(join(base, 'myvideogamelist.client'), { recursive: true });
writeFileSync(join(base, 'MyVideoGameList.slnx'), '');

function run(script, args, env) {
    const { AUDIT_BASE, GITHUB_ACTIONS, ...rest } = process.env;
    const result = spawnSync(process.execPath, [resolve(root, script), ...args], {
        encoding: 'utf8',
        env: { ...rest, ...env },
    });
    return { code: result.status, text: result.stdout + result.stderr };
}

describe('the npm audit', () => {
    const npm = join(temp, 'npm.mjs');
    writeFileSync(npm, `
        const directory = process.argv[process.argv.indexOf('--prefix') + 1];
        console.log(directory.startsWith(${JSON.stringify(base)}) ? process.env.IN_BASE : process.env.HERE);
    `);
    // The script runs from a checkout of its own, beside a lock file that says which copies are for development.
    const client = join(temp, 'here', 'myvideogamelist.client');
    const script = join(client, 'scripts', 'audit.mjs');
    mkdirSync(join(client, 'scripts'), { recursive: true });
    copyFileSync(join(root, 'myvideogamelist.client', 'scripts', 'audit.mjs'), script);
    const lock = JSON.stringify({
        packages: { 'node_modules/one': {}, 'node_modules/two': {}, 'node_modules/tool/node_modules/one': { dev: true } },
    });
    for (const directory of [client, join(base, 'myvideogamelist.client')]) {
        writeFileSync(join(directory, 'package-lock.json'), lock);
    }
    const report = (...names) => reportAt('node_modules', ...names);
    const reportAt = (folder, ...names) => JSON.stringify({
        vulnerabilities: Object.fromEntries(names.map(name => [name, {
            nodes: [`${folder}/${name}`],
            via: [{ name, title: 'is bad', severity: 'high', range: '<2', url: `https://github.com/advisories/${name}` }],
        }])),
    });
    const audit = env => run(script, [], { npm_execpath: npm, ...env });

    it('fails on a high advisory with no base to compare with', () => {
        const { code, text } = audit({ HERE: report('one') });
        assert.equal(code, 1);
        // Its own line and not how many there are: an entry in ACCEPTED, which this report lacks, is one more.
        assert.match(text, /^ {2}one: is bad is rated high/m);
    });

    it('warns of one the base has too', () => {
        const { code, text } = audit({ HERE: report('one'), IN_BASE: report('one', 'two'), AUDIT_BASE: base });
        assert.equal(code, 0, text);
        assert.match(text, /warning: one: .*The base branch has it too/);
    });

    it('fails on the one the base does not have, and only on that', () => {
        const { code, text } = audit({ HERE: report('one', 'two'), IN_BASE: report('one'), AUDIT_BASE: base });
        assert.equal(code, 1);
        assert.match(text, /1 to fix before this passes:\n {2}two: /);
    });

    it('fails on one the base has for development alone, and not the other way round', () => {
        const tool = reportAt('node_modules/tool/node_modules', 'one');
        const { code, text } = audit({ HERE: report('one'), IN_BASE: tool, AUDIT_BASE: base });
        assert.equal(code, 1);
        assert.match(text, /^ {2}one: is bad is rated high/m);
        assert.equal(audit({ HERE: tool, IN_BASE: report('one'), AUDIT_BASE: base }).code, 0);
    });

    it('fails when the base cannot be audited', () => {
        assert.equal(audit({ HERE: report('one'), IN_BASE: 'no report', AUDIT_BASE: base }).code, 1);
        assert.equal(audit({ HERE: report('one'), AUDIT_BASE: join(temp, 'missing') }).code, 1);
    });
});

describe('the NuGet audit', { skip: process.platform === 'win32' }, () => {
    const bin = join(temp, 'bin');
    mkdirSync(bin);
    writeFileSync(join(bin, 'dotnet'), `#!/bin/sh
case "$PWD" in */base) said=$IN_BASE ;; *) said=$HERE ;; esac
[ -z "$said" ] || { printf '%s\\n' "$said" | sed "s#/repo/#$PWD/#g"; exit 1; }
`);
    chmodSync(join(bin, 'dotnet'), 0o755);
    // dotnet names each project by its full path, so the stand-in puts the checkout it runs in for /repo.
    const line = (code, text, project = 'A') => `/repo/${project}.csproj : error ${code}: ${text} [/repo/MyVideoGameList.slnx]`;
    const finding = (name, version = '1.0.0', project = 'A') => line('NU1902',
        `Package '${name}' ${version} has a known moderate severity vulnerability, https://github.com/advisories/${name}`, project);
    const audit = env => run('scripts/audit-nuget.mjs', ['MyVideoGameList.slnx'], {
        PATH: `${bin}${delimiter}${process.env.PATH}`, HERE: '', IN_BASE: '', ...env,
    });

    it('passes a clean restore, and fails on a finding with no base to compare with', () => {
        assert.equal(audit({}).code, 0);
        assert.equal(audit({ HERE: finding('One') }).code, 1);
    });

    it('warns of a finding the base has too, whatever version it is at', () => {
        const { code, text } = audit({ HERE: finding('One', '1.0.1'), IN_BASE: finding('One'), AUDIT_BASE: base });
        assert.equal(code, 0, text);
        assert.match(text, /warning: One 1\.0\.1 .*The base branch has it too/);
    });

    it('fails on the one the base does not have, and only on that', () => {
        const { code, text } = audit({
            HERE: `${finding('One')}\n${finding('Two')}`, IN_BASE: finding('One'), AUDIT_BASE: base,
        });
        assert.equal(code, 1);
        assert.match(text, /1 to fix before this passes:\n {2}Two /);
    });

    it('fails on a package the base has in another project alone', () => {
        const { code, text } = audit({
            HERE: `${finding('One')}\n${finding('One', '1.0.0', 'B')}`, IN_BASE: finding('One'), AUDIT_BASE: base,
        });
        assert.equal(code, 1);
        assert.match(text, /1 to fix before this passes:\n {2}One 1\.0\.0 in B\.csproj /);
    });

    it('fails on advisory data it could not read, here or in the base, beside a finding or alone', () => {
        const unread = line('NU1900', 'Error occurred while getting package vulnerability data');
        assert.equal(audit({ HERE: unread, IN_BASE: unread, AUDIT_BASE: base }).code, 1);
        assert.equal(audit({ HERE: `${finding('One')}\n${unread}`, IN_BASE: finding('One'), AUDIT_BASE: base }).code, 1);
        assert.equal(audit({ HERE: finding('One'), IN_BASE: unread, AUDIT_BASE: base }).code, 1);
        assert.equal(audit({ HERE: finding('One'), AUDIT_BASE: join(temp, 'missing') }).code, 1);
    });
});
