/*
 * document-nonce.mjs — whether a document's scripts are the ones its own Content-Security-Policy admits,
 * for dev-check.mjs to ask of a copy the edge served (ADR 0053, #437).
 *
 * A document's script-src names the nonce its render drew, and the render puts that nonce on every
 * script it writes but one: the look script, which runs before anything else and is admitted by its
 * hash. A shared copy keeps the header and the body together only because the cache stores them
 * together. Anything at the edge that sets, rewrites or removes the header, or a validator that lets a
 * 304 freshen the stored header over the stored body, parts them, and the page then runs none of its
 * scripts, with nothing in any log of ours. This is the check that would see it.
 */

import { createHash } from 'node:crypto';

/**
 * Holds every script in `body` to the `script-src` of `policy`: each carries the policy's nonce, or its
 * text is one the policy names by its SHA-256. A JSON-LD block is data, which no policy runs, and is
 * passed over. A script with neither, such as one by `src` alone, fails, since no render of ours writes
 * one. At least one script must carry the nonce, so that a page with none to check does not pass.
 *
 * @param {string | null} policy The document's Content-Security-Policy header.
 * @param {string} body The document.
 * @returns {{ ok: boolean, detail: string }} Whether every script is admitted, and what was found.
 */
export function scriptsAdmitted(policy, body) {
    const scriptSrc = /(?:^|;)\s*script-src\s+([^;]*)/.exec(policy ?? '')?.[1] ?? null;
    if (scriptSrc === null) return { ok: false, detail: 'no script-src in the policy' };

    const nonce = /'nonce-([^']+)'/.exec(scriptSrc)?.[1] ?? null;
    const hashes = new Set([...scriptSrc.matchAll(/'(sha256-[^']+)'/g)].map((m) => m[1]));
    if (nonce === null) return { ok: false, detail: 'no nonce in the policy' };

    let byNonce = 0;
    let byHash = 0;
    let data = 0;
    const refused = [];
    // An end tag may carry anything between its name and its `>`, which a browser ignores.
    for (const [, attributes, text] of body.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script\b[^>]*>/gi)) {
        if (/\btype\s*=\s*["']?application\/ld\+json\b/i.test(attributes)) {
            data++;
            continue;
        }
        const carried = /\bnonce\s*=\s*["']([^"']*)["']/i.exec(attributes)?.[1];
        if (carried === nonce) {
            byNonce++;
        } else if (carried !== undefined) {
            refused.push(`nonce ${carried ? `${carried.slice(0, 6)}…` : '(empty)'}`);
        } else if (hashes.has(`sha256-${createHash('sha256').update(text, 'utf8').digest('base64')}`)) {
            byHash++;
        } else {
            refused.push(/\bsrc\s*=/i.test(attributes) ? 'a script by src with no nonce' : 'an inline script neither carrying the nonce nor named by its hash');
        }
    }

    const found = `${byNonce} by the nonce ${nonce.slice(0, 6)}…, ${byHash} by hash, ${data} data`;
    if (refused.length > 0) return { ok: false, detail: `${found}; ${refused.length} refused: ${refused.join(', ')}` };
    if (byNonce === 0) return { ok: false, detail: `${found}; no script carries the nonce` };
    return { ok: true, detail: found };
}
