import { RouterContextProvider } from 'react-router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { loader as robotsLoader } from '@/resources/robotsTxt';
import { loader as indexLoader } from '@/resources/sitemapIndex';
import { loader as fileLoader } from '@/resources/sitemapFile';
import { loader as versionLoader } from '@/resources/version';
import { CACHE_NOT_FOUND, CACHE_PROFILE, CACHE_SITEMAP, CACHE_SITEMAP_INDEX, PRIVATE_NO_STORE } from '@/lib/cache';
import type { Route as IndexRoute } from './+types/sitemapIndex';
import type { Route as FileRoute } from './+types/sitemapFile';

/** The feeds `SitemapController` serves, by path. Anything not listed answers 500. */
function stubApi(feeds: Record<string, unknown>) {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
        const path = String(input);
        return path in feeds
            ? new Response(JSON.stringify(feeds[path]), { status: 200 })
            : new Response('nope', { status: 500 });
    });
    vi.stubGlobal('fetch', fetchMock);
    return fetchMock;
}

// The context is where the request's trace lives, which every call to the API carries.
const index = () =>
    indexLoader({
        request: new Request('https://internal.example/sitemap.xml'),
        context: new RouterContextProvider(),
    } as unknown as IndexRoute.LoaderArgs);

const file = (name: string) =>
    fileLoader({
        request: new Request(`https://internal.example/sitemaps/${name}`),
        params: { file: name },
        context: new RouterContextProvider(),
    } as unknown as FileRoute.LoaderArgs);

function asProduction() {
    vi.stubEnv('SITE_URL', 'https://myvideogamelist.net');
    vi.stubEnv('SITE_INDEXABLE', 'true');
}

afterEach(() => {
    vi.unstubAllEnvs();
    vi.unstubAllGlobals();
});

describe('/robots.txt', () => {
    it('names the sitemap in production and is not itself marked noindex', async () => {
        asProduction();

        const response = robotsLoader();

        expect(response.headers.get('Content-Type')).toBe('text/plain; charset=utf-8');
        expect(response.headers.has('X-Robots-Tag')).toBe(false);
        expect(await response.text()).toContain('Sitemap: https://myvideogamelist.net/sitemap.xml');
    });

    it('carries the noindex header anywhere else, and states a cache policy either way', async () => {
        const response = robotsLoader();

        expect(response.headers.get('X-Robots-Tag')).toBe('noindex, nofollow');
        expect(response.headers.get('Cache-Control')).toContain('s-maxage=');
        expect(await response.text()).not.toContain('Sitemap:');
    });
});

describe('/sitemap.xml', () => {
    it('names every file at the configured origin, never at the address the request arrived on', async () => {
        asProduction();
        stubApi({ '/api/sitemap': { games: 10_001, profiles: 1, pageSize: 10_000 } });

        const response = await index();
        const xml = await response.text();

        expect(response.headers.get('Content-Type')).toBe('application/xml; charset=utf-8');
        for (const name of ['pages.xml', 'games-1.xml', 'games-2.xml', 'profiles-1.xml']) {
            expect(xml).toContain(`<loc>https://myvideogamelist.net/sitemaps/${name}</loc>`);
        }
        expect(xml).not.toContain('internal.example');
    });

    it('names no profile file once the last listed profile has gone', async () => {
        asProduction();
        stubApi({ '/api/sitemap': { games: 1, profiles: 0, pageSize: 10_000 } });

        const xml = await (await index()).text();

        expect(xml).toContain('<loc>https://myvideogamelist.net/sitemaps/games-1.xml</loc>');
        expect(xml).not.toContain('profiles-');
    });

    it('is held five minutes and never served stale, since a profile file it names can stop existing', async () => {
        // The last profile made private takes profiles-1.xml off the edge at once, and an index held for
        // the game files' hour went on naming it, a 404 by then, for most of that hour. Servable stale,
        // the first request after the five minutes could still have been answered with that old copy.
        asProduction();
        stubApi({ '/api/sitemap': { games: 1, profiles: 1, pageSize: 10_000 } });

        const policy = (await index()).headers.get('Cache-Control') ?? '';

        expect(policy).toBe(CACHE_SITEMAP_INDEX);
        expect(policy).toContain('s-maxage=300');
        expect(policy).not.toContain('stale-while-revalidate');
        expect(policy).toContain('stale-if-error=0');
    });

    it('is an uncached error when the API does not answer, not a sitemap with nothing in it', async () => {
        // An empty list is an answer, and the answer would be that the site has no pages.
        vi.stubGlobal('fetch', vi.fn(async () => { throw new TypeError('fetch failed'); }));

        const response = await index();

        expect(response.status).toBe(502);
        expect(response.headers.get('Cache-Control')).toBe(PRIVATE_NO_STORE);
    });
});

describe('/sitemaps/:file', () => {
    it('lists the static pages without asking the API for anything', async () => {
        asProduction();
        const fetchMock = stubApi({});

        const xml = await (await file('pages.xml')).text();

        expect(xml).toContain('<loc>https://myvideogamelist.net/</loc>');
        expect(xml).toContain('<loc>https://myvideogamelist.net/games</loc>');
        expect(fetchMock).not.toHaveBeenCalled();
    });

    it('lists a game by the URL its own page gives as canonical', async () => {
        asProduction();
        stubApi({ '/api/sitemap/games?page=2': [7346, 26226] });

        const response = await file('games-2.xml');
        const xml = await response.text();

        expect(response.headers.get('Cache-Control')).toBe(CACHE_SITEMAP);
        expect(xml).toContain('<loc>https://myvideogamelist.net/games/7346</loc>');
        expect(xml).toContain('<loc>https://myvideogamelist.net/games/26226</loc>');
    });

    it('holds a file of profiles no longer than a profile page is held', async () => {
        // A profile switched back to private has to leave this file as soon as it leaves the edge.
        asProduction();
        stubApi({ '/api/sitemap/profiles?page=1': [{ publicId: 'b4kz9q2mxw7c', userName: 'AliceInChains' }] });

        const response = await file('profiles-1.xml');

        expect(response.headers.get('Cache-Control')).toBe(CACHE_PROFILE);
        // The id and the name as its owner wrote it: the string the page gives as canonical (ADR 0096).
        expect(await response.text()).toContain('<loc>https://myvideogamelist.net/u/b4kz9q2mxw7c/AliceInChains</loc>');
    });

    it('falls back to the request origin on a machine with no SITE_URL', async () => {
        stubApi({ '/api/sitemap/games?page=1': [1] });

        expect(await (await file('games-1.xml')).text()).toContain('<loc>https://internal.example/games/1</loc>');
    });

    it('is a 404 for a name that is no file, and for a file past the last', async () => {
        stubApi({ '/api/sitemap/games?page=9': [] });

        for (const name of ['games-01.xml', 'reviews-1.xml', 'games-9.xml']) {
            const response = await file(name);

            expect(response.status, name).toBe(404);
            expect(response.headers.get('Cache-Control'), name).toBe(CACHE_NOT_FOUND);
        }
    });

    it('is an uncached 502 when the API fails', async () => {
        stubApi({});

        const response = await file('profiles-1.xml');

        expect(response.status).toBe(502);
        expect(response.headers.get('Cache-Control')).toBe(PRIVATE_NO_STORE);
    });

    it('is an uncached 502 rather than a file of undefined addresses from an API a release behind', async () => {
        // Mid-deploy, the API before ADR 0096 answers with names alone.
        stubApi({ '/api/sitemap/profiles?page=1': ['AliceInChains'] });

        const response = await file('profiles-1.xml');

        expect(response.status).toBe(502);
        expect(response.headers.get('Cache-Control')).toBe(PRIVATE_NO_STORE);
    });
});

describe('/version', () => {
    it('answers what the image says it was built from, uncached', async () => {
        vi.stubEnv('BUILD_SHA', '6f84a2ed08be4a3e5fd1b8b777dd3a5fdff7f9a5');
        vi.stubEnv('BUILD_TIME', '2026-10-15T09:00:00Z');

        const response = versionLoader();

        expect(response.headers.get('Content-Type')).toBe('application/json; charset=utf-8');
        expect(response.headers.get('Cache-Control')).toBe(PRIVATE_NO_STORE);
        expect(response.headers.get('X-Content-Type-Options')).toBe('nosniff');
        expect(await response.json()).toEqual({
            sha: '6f84a2ed08be4a3e5fd1b8b777dd3a5fdff7f9a5',
            builtAt: '2026-10-15T09:00:00Z',
        });
    });

    it('says unknown where the build did not say, as on a developer machine', async () => {
        vi.stubEnv('BUILD_SHA', '');
        vi.stubEnv('BUILD_TIME', undefined);

        expect(await versionLoader().json()).toEqual({ sha: 'unknown', builtAt: 'unknown' });
    });

    it('stays out of an index on a deployment that is indexed', () => {
        asProduction();

        expect(versionLoader().headers.get('X-Robots-Tag')).toBe('noindex');
    });
});
