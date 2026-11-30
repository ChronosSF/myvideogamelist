/*
 * document-nonce.mjs — whether a document's scripts are the ones its own Content-Security-Policy admits,
 * for dev-check.mjs to ask of a copy the edge served (ADR 0053, #437).
 *
 * A document's script-src names the nonce its render drew, and the render puts that nonce on every
 * script it writes but one: the look script, which runs before anything else and is admitted by its
 * hash. A shared copy keeps the header and the body together only because the cache stores them
 * together. Anything at the edge that sets, rewrites, adds or removes a policy, or a validator that
 * lets a 304 freshen the stored header over the stored body, parts them, and the page then runs none
 * of its scripts, with nothing in any log of ours. This is the check that would see it, so wherever
 * it cannot tell, it fails.
 */

import { createHash } from 'node:crypto';

/**
 * Holds every script in `body` to every policy in `policy`. A script is admitted by a policy when it
 * carries a nonce the policy names, or its text hashes to a SHA-256 the policy names. A JSON-LD block
 * is data, which no policy runs, and is passed over. A script by `src` alone, or one with no end, fails,
 * since no render of ours writes either. At least one script must carry the nonce, so that a page with
 * nothing to check does not pass.
 *
 * @param {string | null} policy The document's Content-Security-Policy, as `Headers.get` gives it.
 * @param {string} body The document.
 * @returns {{ ok: boolean, detail: string }} Whether every script is admitted, and what was found.
 */
export function scriptsAdmitted(policy, body) {
    // Each policy's sources for a script element. Several Content-Security-Policy headers reach
    // `Headers.get` as one value, joined by commas, and MDN on several policies: "Adding additional
    // policies can only further restrict". So a script has to be admitted by every one of them. A
    // policy naming none of the three directives says nothing about scripts and is passed over.
    const policies = (policy ?? '').split(',').map(scriptSources).filter((sources) => sources !== null);
    if (policies.length === 0) return { ok: false, detail: 'no policy names script-src-elem, script-src or default-src' };

    const nonce = policies.flatMap((p) => p.nonces)[0] ?? null;
    if (nonce === null) return { ok: false, detail: 'no nonce in the policy' };

    let byNonce = 0;
    let byHash = 0;
    let data = 0;
    const refused = [];
    for (const script of scriptsIn(body)) {
        if (script.unfinished) {
            refused.push(script.unfinished);
            continue;
        }
        if (/\btype\s*=\s*["']?application\/ld\+json\b/i.test(script.attributes)) {
            data++;
            continue;
        }
        const carried = /\bnonce\s*=\s*["']([^"']*)["']/i.exec(script.attributes)?.[1];
        const hash = `sha256-${createHash('sha256').update(script.text, 'utf8').digest('base64')}`;
        const refusedBy = policies.findIndex((p) => !(p.nonces.includes(carried) || p.hashes.includes(hash)));
        if (refusedBy >= 0) {
            const which = policies.length > 1 ? ` by policy ${refusedBy + 1} of ${policies.length}` : '';
            refused.push(carried !== undefined
                ? `nonce ${carried ? `${carried.slice(0, 6)}…` : '(empty)'}${which}`
                : /\bsrc\s*=/i.test(script.attributes)
                    ? `a script by src with no nonce${which}`
                    : `an inline script neither carrying the nonce nor named by its hash${which}`);
        } else if (policies.every((p) => p.nonces.includes(carried))) {
            byNonce++;
        } else {
            byHash++;
        }
    }

    const found = `${byNonce} by the nonce ${nonce.slice(0, 6)}…, ${byHash} by hash, ${data} data`
        + (policies.length > 1 ? `, under ${policies.length} policies` : '');
    if (refused.length > 0) return { ok: false, detail: `${found}; ${refused.length} refused: ${refused.join(', ')}` };
    if (byNonce === 0) return { ok: false, detail: `${found}; no script carries the nonce` };
    return { ok: true, detail: found };
}

/**
 * The nonces and hashes of the directive that governs a script element in one policy: script-src-elem,
 * or script-src without it, or default-src without both, the order MDN gives. Null for a policy that
 * names none of them.
 */
function scriptSources(onePolicy) {
    const directives = new Map(onePolicy.split(';')
        .map((directive) => directive.trim().split(/\s+/))
        .filter(([name]) => name)
        .map(([name, ...sources]) => [name.toLowerCase(), sources]));
    const sources = directives.get('script-src-elem') ?? directives.get('script-src') ?? directives.get('default-src');
    if (sources === undefined) return null;

    const quoted = (prefix) => sources
        .filter((source) => source.startsWith(`'${prefix}`) && source.endsWith("'"))
        .map((source) => source.slice(1, -1));
    return {
        nonces: quoted('nonce-').map((source) => source.slice('nonce-'.length)),
        hashes: quoted('sha256-'),
    };
}

/**
 * Every script element in `body`, in order, as the parser reads one: from its start tag to the first end
 * tag after it, whatever comes between. A start with no end, or a start tag never closed, is reported
 * rather than skipped, since everything after it would be that script's.
 */
function* scriptsIn(body) {
    const start = /<script\b/gi;
    for (let opened = start.exec(body); opened !== null; opened = start.exec(body)) {
        const closed = body.indexOf('>', opened.index);
        if (closed < 0) {
            yield { unfinished: 'a script start tag with no end' };
            return;
        }
        // An end tag may carry anything between its name and its `>`, which a browser ignores.
        const end = /<\/script\b[^>]*>/gi;
        end.lastIndex = closed + 1;
        const ended = end.exec(body);
        if (ended === null) {
            yield { unfinished: 'a script with no end tag' };
            return;
        }
        yield { attributes: body.slice(opened.index + '<script'.length, closed), text: body.slice(closed + 1, ended.index) };
        start.lastIndex = end.lastIndex;
    }
}
