import { CACHE_PROFILE, CACHE_SITEMAP } from '@/lib/cache';
import { customListPath } from '@/lib/customListPath';
import { type ProfileAddress, isProfileAddress, isPublicId, profilePath } from '@/lib/profilePath';
import {
    type SitemapList,
    sitemapFeed,
    sitemapFileFrom,
    sitemapNotFound,
    sitemapOrigin,
    sitemapUnavailable,
    sitemapXml,
    urlSet,
} from '@/lib/sitemap';
import type { Route } from './+types/sitemapFile';

/**
 * The pages that are the same for everybody and worth arriving at from a search. The per-user
 * routes are not here and are `noindex`; a searched or filtered `/games` is too.
 */
const STATIC_PATHS = ['/', '/games'];

/**
 * `/sitemaps/pages.xml`, `/sitemaps/games-N.xml`, `/sitemaps/profiles-N.xml` and `/sitemaps/lists-N.xml`.
 *
 * Every URL written here has to be the one the page itself gives as canonical, character for
 * character, or the two disagree about what the page is called. For a game that is the id as a
 * plain integer; for a profile it is its public id and its name as its owner capitalised it, which
 * is what the API returns and what `ProfilePage` builds its canonical URL from, through the same
 * `profilePath` (ADR 0096). For a published list it is its id and its name made into the address's last
 * segment, `/list/{listId}/{name}`, through `customListPath`, as `CustomListPage` builds it (ADR 0117).
 */
export async function loader({ params, request, context }: Route.LoaderArgs) {
    const file = sitemapFileFrom(params.file);
    if (file === null) return sitemapNotFound();

    const origin = sitemapOrigin(request);

    if (file.kind === 'pages') {
        return sitemapXml(urlSet(STATIC_PATHS.map(path => `${origin}${path}`)), CACHE_SITEMAP);
    }

    if (file.kind === 'games') {
        const ids = await sitemapFeed<number[]>(context, `/api/sitemap/games?page=${file.page}`);
        if (ids === null) return sitemapUnavailable();

        // Past the last file. The index never names one, so this is a URL somebody made up.
        if (ids.length === 0) return sitemapNotFound();

        return sitemapXml(urlSet(ids.map(id => `${origin}/games/${id}`)), CACHE_SITEMAP);
    }

    if (file.kind === 'lists') {
        const lists = await sitemapFeed<SitemapList[]>(context, `/api/sitemap/lists?page=${file.page}`);
        // An API a release behind, mid-deploy, sends the owner's halves and no id of the list's own shape: a
        // failure, uncached, rather than a file of addresses that are not the page's.
        if (lists === null || !lists.every(list => typeof list.listId === 'string' && isPublicId(list.listId) && typeof list.name === 'string')) {
            return sitemapUnavailable();
        }
        if (lists.length === 0) return sitemapNotFound();

        // The profile's window, as the profile files have: each line is a list its owner can withdraw, and
        // the API invalidates these files with its owner's three at-once events (ADR 0058, 0117).
        return sitemapXml(urlSet(lists.map(list => `${origin}${customListPath(list)}`)), CACHE_PROFILE);
    }

    const profiles = await sitemapFeed<ProfileAddress[]>(context, `/api/sitemap/profiles?page=${file.page}`);
    // An API a release behind, mid-deploy, sends names alone: a failure, uncached, rather than a file of
    // `/u/undefined/undefined` kept for the profile's window.
    if (profiles === null || !profiles.every(isProfileAddress)) return sitemapUnavailable();
    if (profiles.length === 0) return sitemapNotFound();

    // The profile page's own window rather than the sitemap's, so that this file cannot go on
    // naming a profile for longer than the profile itself could have been served. See `cache.ts`.
    return sitemapXml(
        urlSet(profiles.map(profile => `${origin}${profilePath(profile)}`)),
        CACHE_PROFILE,
    );
}
