import { type ProfileAddress, profilePath } from '@/lib/profilePath';

/**
 * A custom list's addresses (`specs/custom-lists.md` §7, `docs/decisions/0117-*`).
 *
 * The published page lives under its owner's profile, `/u/{publicId}/{userName}/lists/{listId}/{name}`, so
 * that every withdrawal a profile already makes takes the list off the edge with it. Only the two ids are
 * looked up; both names are for people, and the page redirects any other spelling of either to the one it
 * has now, as a profile does (ADR 0096). The owner edits at `/lists/own/{listId}`, which no cache keeps.
 */

/** The longest the name part of an address gets: enough to read, short enough to share. */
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

    return words.length <= SLUG_MAX ? words : words.slice(0, SLUG_MAX).replace(/-+$/, '');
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
export function customListPath(owner: ProfileAddress, list: ListAddress): string {
    const slug = listSlug(list.name);
    return `${profilePath(owner)}/lists/${list.listId}${slug === '' ? '' : `/${encodeURIComponent(slug)}`}`;
}

/** Where the owner edits a list. */
export function ownListPath(listId: string): string {
    return `/lists/own/${listId}`;
}
