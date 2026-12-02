/*
 * changelog.test.mjs — node --test scripts/changelog.test.mjs. CI's Infrastructure job runs it.
 *
 * GitHub and Discord are a stand-in here: a fetch that answers by URL and records what it was sent.
 */

import assert from 'node:assert/strict';
import { describe, it } from 'node:test';

import { announce, changelogLines, LABEL, messages } from './changelog.mjs';

const FROM = 'a'.repeat(40);
const TO = 'b'.repeat(40);
const IN_RANGE = ['c'.repeat(40), 'd'.repeat(40), TO];
const WEBHOOK = 'https://discord.example/api/webhooks/1/token';

describe('changelogLines', () => {
    it('reads the bullets under the heading, to the next heading', () => {
        const body = [
            'Why this changed.',
            '',
            '## Changelog',
            '',
            '- You can reorder your backlog by hand.',
            '* Scores show their count.',
            '',
            '## Testing',
            '- not this',
        ].join('\n');
        assert.deepEqual(changelogLines(body), ['You can reorder your backlog by hand.', 'Scores show their count.']);
    });

    it('joins a wrapped bullet, and takes a paragraph of prose as one line', () => {
        const body = '### changelog\r\nThe lists page remembers\r\nwhich list you had open.\r\n\r\n- A fix that\r\n  wraps.\r\n';
        assert.deepEqual(changelogLines(body), ['The lists page remembers which list you had open.', 'A fix that wraps.']);
    });

    it('says nothing for a missing section, an empty one, or a placeholder left in a comment', () => {
        assert.deepEqual(changelogLines('## Summary\n- a change'), []);
        assert.deepEqual(changelogLines(null), []);
        assert.deepEqual(changelogLines('## Changelog\n\n<!-- One line for players.\n- like this -->\n\n## Next'), []);
        assert.deepEqual(changelogLines('<!-- ## Changelog -->\n- hidden'), []);
    });
});

describe('messages', () => {
    it('is nothing for no lines, and a titled list otherwise', () => {
        assert.deepEqual(messages([]), []);
        assert.deepEqual(messages(['One.', 'Two.']), ["**What's new**\n- One.\n- Two."]);
    });

    it("never passes Discord's two thousand characters", () => {
        const line = 'x'.repeat(600);
        const out = messages([line, line, line, line]);
        assert.equal(out.length, 2);
        for (const text of out) assert.ok(text.length <= 2000, `${text.length} characters`);
        assert.equal(out.join('\n').match(/^- x+$/gm).length, 4);
        assert.ok(messages(['y'.repeat(2500)]).every((text) => text.length <= 2000));
    });
});

/** A fetch that is GitHub and Discord at once, answering from the arguments, and keeping every request. */
function standIn({ status = 'ahead', pulls = [], discord = [204] } = {}) {
    const requests = [];
    const answers = [...discord];
    const json = (body, code = 200) => new Response(JSON.stringify(body), { status: code, headers: { 'content-type': 'application/json' } });
    const fetch = async (input, init = {}) => {
        const url = String(input);
        requests.push({ url, init });
        if (url.startsWith('https://api.github.com/repos/')) {
            return json({
                status,
                total_commits: IN_RANGE.length,
                base_commit: { commit: { committer: { date: '2026-12-01T10:00:00Z' } } },
                commits: IN_RANGE.map((sha) => ({ sha })),
            });
        }
        if (url === 'https://api.github.com/graphql') return json({ data: { search: { issueCount: pulls.length, nodes: pulls } } });
        if (url.startsWith(WEBHOOK)) {
            const code = answers.shift() ?? 204;
            return code === 429 ? json({ retry_after: 0.25 }, 429) : new Response(null, { status: code });
        }
        throw new Error(`unexpected request to ${url}`);
    };
    return { fetch, requests };
}

function pull(number, mergeCommit, body, mergedAt = `2026-12-01T1${number % 10}:00:00Z`) {
    return { number, body, mergedAt, mergeCommit: { oid: mergeCommit } };
}

async function run(options, stand) {
    const logs = [];
    const warnings = [];
    const waits = [];
    const result = await announce({
        from: FROM,
        to: TO,
        repo: 'owner/name',
        token: 'token',
        webhook: WEBHOOK,
        fetch: stand.fetch,
        log: (m) => logs.push(m),
        warn: (m) => warnings.push(m),
        wait: async (ms) => waits.push(ms),
        ...options,
    });
    return { result, logs, warnings, waits };
}

const posts = (requests) => requests.filter((r) => r.url.startsWith(WEBHOOK)).map((r) => JSON.parse(r.init.body));

describe('announce', () => {
    it('posts the lines of the labelled pull requests the release carries, oldest merge first, pinging nobody', async () => {
        const stand = standIn({
            pulls: [
                pull(12, IN_RANGE[1], '## Changelog\n- The second change.', '2026-12-02T09:00:00Z'),
                pull(11, IN_RANGE[0], '## Changelog\n- The first change, @everyone.', '2026-12-01T09:00:00Z'),
                pull(10, 'e'.repeat(40), '## Changelog\n- Shipped by an earlier release.'),
            ],
        });
        const { result, warnings } = await run({}, stand);

        assert.deepEqual(warnings, []);
        assert.equal(result.posted, 1);
        const [body] = posts(stand.requests);
        assert.equal(body.content, "**What's new**\n- The first change, @everyone.\n- The second change.");
        assert.deepEqual(body.allowed_mentions, { parse: [] });
        assert.ok(stand.requests.some((r) => r.url.endsWith('?wait=true')));

        const search = JSON.parse(stand.requests.find((r) => r.url.endsWith('/graphql')).init.body);
        assert.equal(search.variables.q, `repo:owner/name is:pr is:merged label:${LABEL} merged:>=2026-11-24`);
    });

    it('warns of a labelled pull request with nothing to say, and posts nothing when nothing is said', async () => {
        const stand = standIn({ pulls: [pull(13, IN_RANGE[0], 'No section here.')] });
        const { result, warnings } = await run({}, stand);
        assert.equal(warnings.length, 1);
        assert.match(warnings[0], /#13 is labelled changelog and has no ## Changelog section/);
        assert.deepEqual(result, { texts: [], posted: 0 });
        assert.deepEqual(posts(stand.requests), []);
    });

    it("asks nothing when the site's commit before the release is not known, or is the release", async () => {
        for (const from of ['', 'unknown', TO]) {
            const stand = standIn();
            const { result, warnings } = await run({ from }, stand);
            assert.deepEqual(result, { texts: [], posted: 0 });
            assert.deepEqual(stand.requests, []);
            assert.equal(warnings.length, from === TO ? 0 : 1);
        }
    });

    it('announces nothing for a release that went back, and warns of one off to the side', async () => {
        for (const [status, warned] of [['behind', 0], ['identical', 0], ['diverged', 1]]) {
            const stand = standIn({ status, pulls: [pull(14, IN_RANGE[0], '## Changelog\n- A change.')] });
            const { result, warnings } = await run({}, stand);
            assert.deepEqual(result, { texts: [], posted: 0 });
            assert.equal(warnings.length, warned, status);
            assert.equal(stand.requests.length, 1, status);
        }
    });

    it('posts nothing without a webhook, and still hands back what it would have said', async () => {
        const stand = standIn({ pulls: [pull(15, IN_RANGE[0], '## Changelog\n- A change.')] });
        const { result, logs } = await run({ webhook: '' }, stand);
        assert.deepEqual(result, { texts: ["**What's new**\n- A change."], posted: 0 });
        assert.deepEqual(posts(stand.requests), []);
        assert.ok(logs.some((m) => /no changelog webhook/.test(m)));
    });

    it("waits out Discord's rate limit once, and warns rather than throws when Discord refuses", async () => {
        const limited = standIn({ pulls: [pull(16, IN_RANGE[0], '## Changelog\n- A change.')], discord: [429, 204] });
        const first = await run({}, limited);
        assert.equal(first.result.posted, 1);
        assert.deepEqual(first.waits, [250]);

        const refused = standIn({ pulls: [pull(16, IN_RANGE[0], '## Changelog\n- A change.')], discord: [401] });
        const second = await run({}, refused);
        assert.equal(second.result.posted, 0);
        assert.equal(second.result.texts.length, 1);
        assert.match(second.warnings[0], /0 of 1 messages were posted to Discord before it failed \(Discord answered 401\)/);
        assert.doesNotMatch(second.warnings[0], /token/);
    });
});
