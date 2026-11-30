import { CACHE_PROFILE } from '@/lib/cache';
import {
    type SitemapSummary,
    sitemapFeed,
    sitemapFileNames,
    sitemapIndex,
    sitemapOrigin,
    sitemapUnavailable,
    sitemapXml,
} from '@/lib/sitemap';
import type { Route } from './+types/sitemapIndex';

/**
 * `/sitemap.xml` — the index, naming one file of static pages and as many files of games and of
 * profiles as there are games and profiles to fill.
 *
 * An index from the first day, though one file would hold everything for a long while yet: the
 * address a search console is given, and the one robots.txt names, should not have to change on
 * the day the list outgrows a single file.
 *
 * Served here rather than by the API because a sitemap belongs at the site's root and the API
 * serves `/api/*` and nothing else (ADR 0003). The API supplies the counts; see
 * `SitemapController`.
 *
 * **Held at the edge for a profile file's window, not a game file's hour**, though it names nobody.
 * It names the profile files, and the last of them stops existing when the last listed profile
 * leaves: made private, which takes the file off the edge at once (ADR 0058), or emptied, which does
 * not. Held for an hour, the index went on naming that file as a 404 for most of one. Held as long as
 * the files are, it names a file no longer than the file itself could have been served, and the
 * withdrawal spends no invalidation path on an index that names nobody (ADR 0081).
 */
export async function loader({ request, context }: Route.LoaderArgs) {
    const summary = await sitemapFeed<SitemapSummary>(context, '/api/sitemap');
    if (summary === null) return sitemapUnavailable();

    const origin = sitemapOrigin(request);
    const files = sitemapFileNames(summary).map(name => `${origin}/sitemaps/${name}`);

    return sitemapXml(sitemapIndex(files), CACHE_PROFILE);
}
