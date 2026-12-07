/*
 * changelog.mjs — what a release brought players, posted to the Discord server (ADR 0115).
 *
 *   node scripts/changelog.mjs --from <the commit the site ran> --to <the commit just deployed>
 *
 * Deploy runs it once a release has passed its smoke test. It asks GitHub which pull requests merged
 * between the two commits carry the `changelog` label, takes the `## Changelog` section of each one's
 * description, and posts them as one list to the webhook in DISCORD_WEBHOOK. With no webhook it prints
 * what it would have posted and posts nothing, which is also how to read a range's changelog by hand:
 *
 *   GITHUB_TOKEN=$(gh auth token) GITHUB_REPOSITORY=ChronosSF/myvideogamelist \
 *     node scripts/changelog.mjs --from <sha> --to <sha>
 *
 * Nothing it finds wrong fails anything, because the release is already out: each problem is a
 * warning in the run, and the text is in the run's summary, to post by hand.
 */

import { appendFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { parseArgs } from 'node:util';

/** The label that puts a pull request in the changelog. Its words are its description's section. */
export const LABEL = 'changelog';

const SECTION = /^#{1,6}[ \t]+changelog[ \t#]*$/i;
const HEADING = /^#{1,6}[ \t]/;
/**
 * The line a tool signs a description with, such as "🤖 Generated with [Claude Code](…)", which follows
 * the last section with no heading between them.
 */
const SIGNATURE = /^(?:\p{Extended_Pictographic}️?[ \t]*)?generated (?:with|by)[ \t]/iu;
const BULLET = /^[ \t]*(?:[-*+•]|\d+[.)])[ \t]+/;
const COMMIT = /^[0-9a-f]{40}$/;
/** How long a request to GitHub or Discord may take, so a stalled one cannot hold the deploy's job. */
const REQUEST_TIMEOUT_MS = 15_000;
/**
 * Who may edit a description after its merge and still be posted: whoever opened it with write access
 * to the repository. Anyone else can change their own description after it was reviewed.
 */
const TRUSTED_AUTHORS = new Set(['OWNER', 'MEMBER', 'COLLABORATOR']);

/** Discord's limit on a message's content, in characters. */
const MESSAGE_LIMIT = 2000;
/** Discord's SUPPRESS_EMBEDS, so that a link in a line does not unfurl into a card under the list. */
const SUPPRESS_EMBEDS = 1 << 2;
const TITLE = "**What's new**";

/**
 * The lines a player reads, from a pull request's description: what its `## Changelog` section says,
 * to the next heading or a tool's signature, one line per bullet. Prose with no bullet is one line per paragraph, and a
 * bullet's wrapped lines are joined to it. HTML comments are dropped first, so a placeholder left in
 * a comment says nothing.
 */
export function changelogLines(body) {
    const lines = (body ?? '')
        .replace(/\r\n?/g, '\n')
        .replace(/<!--[\s\S]*?(?:-->|$)/g, '')
        .split('\n');
    const start = lines.findIndex((line) => SECTION.test(line.trim()));
    if (start < 0) return [];

    const items = [];
    let open = false;
    for (const line of lines.slice(start + 1)) {
        const text = line.trim();
        if (HEADING.test(text) || SIGNATURE.test(text)) break;
        if (!text) {
            open = false;
        } else if (BULLET.test(line)) {
            items.push(line.replace(BULLET, '').trim());
            open = true;
        } else if (open) {
            items[items.length - 1] += ` ${text}`;
        } else {
            items.push(text);
            open = true;
        }
    }
    return items.filter(Boolean);
}

/** The lines as Discord messages: a title and a bulleted list, over as many messages as its limit needs. */
export function messages(lines) {
    if (!lines.length) return [];
    const out = [];
    let current = TITLE;
    for (const line of lines) {
        let bullet = `- ${line}`;
        // Short enough to sit under the title, so no message is ever the title alone.
        const room = MESSAGE_LIMIT - TITLE.length - 1;
        if (bullet.length > room) bullet = `${bullet.slice(0, room - 1)}…`;
        if (current.length + 1 + bullet.length > MESSAGE_LIMIT) {
            out.push(current);
            current = bullet;
        } else {
            current += `\n${bullet}`;
        }
    }
    out.push(current);
    return out;
}

async function github(fetchFn, token, path, init = {}) {
    const response = await fetchFn(`https://api.github.com${path}`, {
        ...init,
        signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS),
        headers: {
            accept: 'application/vnd.github+json',
            authorization: `Bearer ${token}`,
            'user-agent': 'mvgl-changelog',
            'x-github-api-version': '2022-11-28',
        },
    });
    if (!response.ok) throw new Error(`GitHub answered ${response.status} to ${path.split('?')[0]}`);
    return response.json();
}

/**
 * Every commit `to` has that `from` has not, by GitHub's compare, a page at a time. `status` is how the
 * two relate: only `ahead` is a release that moved forward.
 */
export async function commitsBetween({ fetch, token, repo, from, to }) {
    const shas = new Set();
    let status;
    let since;
    for (let page = 1; page <= 100; page++) {
        const compare = await github(fetch, token, `/repos/${repo}/compare/${from}...${to}?per_page=100&page=${page}`);
        status = compare.status;
        since = compare.base_commit?.commit?.committer?.date;
        for (const commit of compare.commits ?? []) shas.add(commit.sha);
        if ((compare.commits ?? []).length < 100 || shas.size >= compare.total_commits) break;
    }
    return { status, since, shas };
}

const SEARCH = `query($q: String!, $after: String) {
  search(query: $q, type: ISSUE, first: 100, after: $after) {
    issueCount
    pageInfo { hasNextPage endCursor }
    nodes {
      ... on PullRequest {
        number body mergedAt mergeCommit { oid }
        authorAssociation author { login } lastEditedAt editor { login }
      }
    }
  }
}`;

/**
 * The labelled pull requests merged since a week before `since`, a page of a hundred at a time. Which
 * of them the release carries is decided by their merge commits, not by the date, so the week only
 * bounds the search; it is there for a commit dated earlier than it reached master. GitHub's search
 * hands back a thousand at most, which `total` lets the caller see.
 */
export async function labelledPullRequests({ fetch, token, repo, since }) {
    if (Number.isNaN(Date.parse(since))) throw new Error(`GitHub's compare gave no date for the site's commit (${since})`);
    const day = new Date(Date.parse(since) - 7 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10);
    const q = `repo:${repo} is:pr is:merged label:${LABEL} merged:>=${day}`;
    const pulls = [];
    let total = 0;
    let after = null;
    do {
        const answer = await github(fetch, token, '/graphql', {
            method: 'POST',
            body: JSON.stringify({ query: SEARCH, variables: { q, after } }),
        });
        if (answer.errors?.length) throw new Error(`GitHub's search failed: ${answer.errors.map((e) => e.message).join('; ')}`);
        const { issueCount, pageInfo, nodes } = answer.data.search;
        total = issueCount;
        pulls.push(...nodes.filter((node) => node.number));
        after = pageInfo?.hasNextPage && nodes.length ? pageInfo.endCursor : null;
    } while (after);
    return { total, pulls };
}

/**
 * Whether a pull request's description was changed after its merge by somebody who could not have
 * written to the repository, which is to say after its review, by its outside author.
 */
export function editedAfterReview(pull) {
    if (TRUSTED_AUTHORS.has(pull.authorAssociation)) return false;
    if (!pull.lastEditedAt || pull.lastEditedAt <= pull.mergedAt) return false;
    return !pull.editor || pull.editor.login === pull.author?.login;
}

async function post({ fetch, webhook, content, wait }) {
    const url = new URL(webhook);
    url.searchParams.set('wait', 'true');
    for (let attempt = 1; ; attempt++) {
        const response = await fetch(url, {
            method: 'POST',
            signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS),
            headers: { 'content-type': 'application/json' },
            // Nobody is mentioned, whatever a line says: an @everyone in a description is text.
            body: JSON.stringify({ content, allowed_mentions: { parse: [] }, flags: SUPPRESS_EMBEDS }),
        });
        if (response.ok) return;
        if (response.status === 429 && attempt < 3) {
            const { retry_after: after } = await response.json().catch(() => ({}));
            await wait(Math.min(Number(after) || 1, 10) * 1000);
            continue;
        }
        throw new Error(`Discord answered ${response.status}`);
    }
}

/**
 * Finds what the release from `from` to `to` brought players and posts it. Returns the messages and how
 * many were posted. A failure to read GitHub throws; a failure to post is a warning, so that the
 * messages still reach the run's summary.
 */
export async function announce({ from, to, repo, token, webhook, fetch, log, warn, wait }) {
    const none = { texts: [], posted: 0 };
    if (!COMMIT.test(from ?? '')) {
        warn(`What the site ran before this release is not known (${from || 'no answer'}), so nothing is announced.`);
        return none;
    }
    if (from === to) {
        log(`The site already ran ${to.slice(0, 12)}; there is nothing new to announce.`);
        return none;
    }

    const range = await commitsBetween({ fetch, token, repo, from, to });
    if (range.status !== 'ahead') {
        const why = { identical: 'is the same commit as', behind: 'is older than' }[range.status];
        (why ? log : warn)(`${to.slice(0, 12)} ${why ?? `is ${range.status} from`} ${from.slice(0, 12)}, the commit the site ran, so nothing is announced.`);
        return none;
    }

    const { total, pulls } = await labelledPullRequests({ fetch, token, repo, since: range.since });
    if (total > pulls.length) {
        warn(`GitHub found ${total} labelled pull requests and handed back ${pulls.length}; any of the rest that this release carries are left out.`);
    }
    const released = pulls
        .filter((pull) => pull.mergeCommit && range.shas.has(pull.mergeCommit.oid))
        .sort((a, b) => a.mergedAt.localeCompare(b.mergedAt));
    log(
        `${range.shas.size} commits from ${from.slice(0, 12)} to ${to.slice(0, 12)}, with ${released.length} pull ` +
            `request${released.length === 1 ? '' : 's'} labelled ${LABEL}${released.length ? `: ${released.map((p) => `#${p.number}`).join(', ')}` : ''}.`,
    );

    const lines = [];
    for (const pull of released) {
        if (editedAfterReview(pull)) {
            warn(`#${pull.number}'s description was edited by its author after the merge, which nobody has reviewed, so it says nothing.`);
            continue;
        }
        const said = changelogLines(pull.body);
        if (!said.length) warn(`#${pull.number} is labelled ${LABEL} and has no ## Changelog section, so it says nothing.`);
        lines.push(...said);
    }
    const texts = messages(lines);
    if (!texts.length) {
        log('Nothing in this release is labelled for players, so nothing is posted.');
        return none;
    }
    for (const text of texts) log(text);

    if (!webhook) {
        log('This environment has no changelog webhook, so nothing was posted.');
        return { texts, posted: 0 };
    }
    let posted = 0;
    try {
        for (const content of texts) {
            await post({ fetch, webhook, content, wait });
            posted++;
        }
        log(`Posted ${posted} message${posted === 1 ? '' : 's'} to Discord.`);
    } catch (error) {
        warn(`${posted} of ${texts.length} messages were posted to Discord before it failed (${error.message}). The rest are in the run's summary, to post by hand.`);
    }
    return { texts, posted };
}

/** The run's summary: what was posted, or what would have been, so that a missed post is a paste. */
function summarise({ texts, posted }, file) {
    if (!file || !texts.length) return;
    const heading = posted === texts.length ? 'Posted to Discord' : posted ? 'Posted to Discord in part' : 'Not posted to Discord';
    const body = texts.map((text) => `\`\`\`\`markdown\n${text}\n\`\`\`\``).join('\n\n');
    appendFileSync(file, `### ${heading}\n\n${body}\n`);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    const { values } = parseArgs({ options: { from: { type: 'string' }, to: { type: 'string' } } });
    const { GITHUB_TOKEN: token, GITHUB_REPOSITORY: repo, DISCORD_WEBHOOK: webhook, GITHUB_STEP_SUMMARY: summary } = process.env;
    if (!COMMIT.test(values.to ?? '') || !token || !repo) {
        console.error('usage: GITHUB_TOKEN=… GITHUB_REPOSITORY=owner/name [DISCORD_WEBHOOK=…] node scripts/changelog.mjs --from <sha> --to <sha>');
        process.exit(2);
    }
    try {
        const result = await announce({
            from: values.from,
            to: values.to,
            repo,
            token,
            webhook,
            fetch,
            log: (message) => console.log(message),
            warn: (message) => console.log(`::warning::${message}`),
            wait: (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
        });
        summarise(result, summary);
    } catch (error) {
        console.log(`::warning::The release was not announced: ${error.message}`);
    }
}
