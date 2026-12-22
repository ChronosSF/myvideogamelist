/**
 * A custom list's addresses (`specs/custom-lists.md` §7, `docs/decisions/0117-*`).
 *
 * The published page has a short address of its own, `/list/{listId}/{name}`: it is the link people share, and
 * one id reads better than two. Only the id is looked up; the name is for people, and the page redirects any
 * other spelling, or none, to the one it has now, as a profile does (ADR 0096). `/list/…` is not under the
 * edge's `/lists*` pattern, so the page is kept like any other, and its withdrawals name it (spec §11). The
 * owner edits at `/lists/own/{listId}`, which no cache keeps.
 */

/** The longest the name part of an address gets, in characters: enough to read, short enough to share. */
const SLUG_MAX = 60;

/**
 * The name part of a list's address: lower case, the accents taken off, every run of anything that is not
 * a letter or a digit one hyphen, and no hyphen at either end. Letters of every script stay, so a list
 * named in Cyrillic is addressed in it. Empty for a name with no letter or digit at all — a row of emoji —
 * whose address then ends at its id.
 */
export function listSlug(name: string): string {
    const words = name
        .normalize('NFKD')
        .replace(/\p{M}+/gu, '')
        .toLowerCase()
        .replace(/[^\p{L}\p{N}]+/gu, '-')
        .replace(/^-+|-+$/g, '');

    // Cut by characters, never by UTF-16 units: half of a letter outside the basic plane is a lone surrogate,
    // which encodeURIComponent refuses with a throw, and every page that draws the list's link with it.
    const letters = Array.from(words);
    return letters.length <= SLUG_MAX ? words : letters.slice(0, SLUG_MAX).join('').replace(/-+$/, '');
}

/** The two parts of a list's own address. */
export interface ListAddress {
    listId: string;
    name: string;
}

/**
 * The published list's address. The one place it is built, so that a link, the canonical URL, the redirect
 * and the sitemap all write the same string.
 */
export function customListPath(list: ListAddress): string {
    const slug = listSlug(list.name);
    return `/list/${list.listId}${slug === '' ? '' : `/${encodeURIComponent(slug)}`}`;
}

/** Where the owner edits a list. */
export function ownListPath(listId: string): string {
    return `/lists/own/${listId}`;
}
