import { afterEach, describe, expect, it } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import { RouterContextProvider, createRoutesStub, type LoaderFunction } from 'react-router';
import { CustomListsContext, type CustomListsContextValue } from '@/contexts/CustomListsContext';
import { CustomListPage, ErrorBoundary, loader, meta } from '@/pages/CustomListPage';
import { CACHE_NOT_FOUND, CACHE_PROFILE, PRIVATE_NO_STORE } from '@/lib/cache';
import { json, stubApi, tearDownApi } from '@/test/api';
import { cachePolicyOf, onTheServer, thrownBy } from '@/test/loader';
import type { PublicList } from '@/types/customList';
import type { Route } from './+types/CustomListPage';

const OWNER = 'b4kz9q2mxw7c';
const LIST = 'q9bdkhz2mx7c';

function published(overrides: Partial<PublicList> = {}): PublicList {
    return {
        listId: LIST,
        name: 'Co-op worth finishing',
        description: 'For two.\nOr three.',
        isRanked: true,
        publishedAt: '2026-12-01T12:00:00Z',
        updatedAt: '2026-12-07T12:00:00Z',
        owner: { publicId: OWNER, userName: 'ChronosSF', displayName: null, avatarUrl: null },
        total: 2,
        games: [
            { id: 2, title: 'It Takes Two', coverImageUrl: null, releaseDate: '2021-03-26', note: null },
            { id: 1, title: 'Portal 2', coverImageUrl: null, releaseDate: '2011-04-18', note: 'The one to start with.' },
        ],
        ...overrides,
    };
}

const args = (params: Record<string, string | undefined>) => ({
    params: { publicId: OWNER, userName: 'ChronosSF', listId: LIST, listName: 'co-op-worth-finishing', ...params },
    request: new Request(`https://myvideogamelist.net/u/${OWNER}/ChronosSF/lists/${LIST}/co-op-worth-finishing`),
    context: new RouterContextProvider(),
}) as unknown as Route.LoaderArgs;

afterEach(tearDownApi);

describe('CustomListPage loader', () => {
    it('reads the list anonymously and lets the edge keep it as a profile is kept', async () => {
        const api = stubApi({ [`GET /api/published-lists/${LIST}`]: () => json(published()) });

        const result = await onTheServer(() => loader(args({})));

        expect(cachePolicyOf(result)).toBe(CACHE_PROFILE);
        expect(api.calls[0].credentials).not.toBe('include');
    });

    it.each([
        ['an old name', { listName: 'old-name' }],
        ['the name in other letter case', { listName: 'Co-op-Worth-Finishing' }],
        ['no name at all', { listName: undefined }],
    ])('redirects %s to the address it has now, kept by nobody', async (_, params) => {
        stubApi({ [`GET /api/published-lists/${LIST}`]: () => json(published()) });

        const redirect = await thrownBy(onTheServer(() => loader(args(params))));

        expect(redirect.status).toBe(301);
        expect(redirect.headers.get('Location')).toBe(`/list/${LIST}/co-op-worth-finishing`);
        expect(redirect.headers.get('Cache-Control')).toBe(PRIVATE_NO_STORE);
    });

    it.each([
        ['an id in capitals', { listId: 'Q9BDKHZ2MX7C' }],
        ['a name where the id should be', { listId: 'co-op' }],
    ])('answers %s with the 404, without asking the API', async (_, params) => {
        const api = stubApi({});

        const notFound = await thrownBy(onTheServer(() => loader(args(params))));

        expect(notFound.status).toBe(404);
        expect(notFound.headers.get('Cache-Control')).toBe(CACHE_NOT_FOUND);
        expect(api.calls).toHaveLength(0);
    });

    it('answers what the API will not show — private, hidden, unknown — as the same 404, before any redirect', async () => {
        stubApi({});

        const notFound = await thrownBy(onTheServer(() => loader(args({ listName: 'old-name' }))));

        expect(notFound.status).toBe(404);
        expect(notFound.headers.get('Location')).toBeNull();
    });

    it('keeps nothing at the edge when no game on the list could be described', async () => {
        stubApi({ [`GET /api/published-lists/${LIST}`]: () => json(published({ games: [] })) });

        expect(cachePolicyOf(await onTheServer(() => loader(args({}))))).toBe(PRIVATE_NO_STORE);
    });
});

describe('CustomListPage meta', () => {
    const site = { siteUrl: 'https://myvideogamelist.net', indexable: true };
    const metaOf = (list: PublicList) =>
        meta({ loaderData: { list, site }, error: undefined } as unknown as Route.MetaArgs);

    it('names the list and its owner, with its own address as canonical', () => {
        const tags = metaOf(published());

        expect(tags).toContainEqual({ title: 'Co-op worth finishing, a list by ChronosSF - MyVideoGameList' });
        expect(tags).toContainEqual({
            tagName: 'link',
            rel: 'canonical',
            href: `https://myvideogamelist.net/list/${LIST}/co-op-worth-finishing`,
        });
    });

    it('gives one of the site\'s own lists the site\'s name, and describes it by that too', () => {
        const tags = metaOf(published({ owner: null, description: null }));

        expect(tags).toContainEqual({ title: 'Co-op worth finishing - Curated by MyVideoGameList' });
        expect(tags).toContainEqual({ name: 'description', content: '2 games chosen by MyVideoGameList.' });
    });

    it('marks a list with nothing on it noindex, as the sitemap leaves it out', () => {
        expect(metaOf(published({ total: 0, games: [] }))).toContainEqual({ name: 'robots', content: 'noindex' });
    });
});

describe('CustomListPage', () => {
    function drawn(list: PublicList, held: string[] = []) {
        const Stub = createRoutesStub([{
            path: '/list/:listId/:listName?',
            Component: CustomListPage as unknown as React.ComponentType,
            ErrorBoundary: ErrorBoundary as unknown as React.ComponentType,
            loader: (() => ({ list, site: { siteUrl: null, indexable: false } })) as LoaderFunction,
        }]);
        // Only what the page asks of the reader's own lists: which ones they hold.
        const mine = { listFor: (id: string) => (held.includes(id) ? {} : undefined) } as unknown as CustomListsContextValue;
        render(
            <CustomListsContext.Provider value={mine}>
                <Stub initialEntries={[`/list/${LIST}/co-op-worth-finishing`]} />
            </CustomListsContext.Provider>,
        );
    }

    it('draws a ranked list\'s games in its order, numbered, with what its owner said beside each', async () => {
        drawn(published());

        expect(await screen.findByRole('heading', { level: 1, name: 'Co-op worth finishing' })).toBeInTheDocument();
        const games = screen.getAllByRole('listitem');
        expect(within(games[0]).getByRole('heading', { name: '1. It Takes Two 2021' })).toBeInTheDocument();
        expect(within(games[1]).getByText('The one to start with.')).toBeInTheDocument();
        expect(screen.getByRole('link', { name: '@ChronosSF' })).toHaveAttribute('href', `/u/${OWNER}/ChronosSF`);
        expect(screen.getByRole('button', { name: 'Copy the link to Co-op worth finishing' })).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Report the list Co-op worth finishing' })).toBeInTheDocument();
    });

    it('says the site curated a list with no owner, links to no profile, and offers no report and no edit', async () => {
        drawn(published({ owner: null }));

        expect(await screen.findByText('Curated by MyVideoGameList')).toBeInTheDocument();
        const links = screen.getAllByRole('link').map(link => link.getAttribute('href'));
        expect(links.filter(href => href?.startsWith('/u/') || href?.startsWith('/lists/own'))).toEqual([]);
        expect(screen.queryByRole('button', { name: /^Report/ })).not.toBeInTheDocument();
    });

    it('offers the edit of a curated list to the account that holds it', async () => {
        drawn(published({ owner: null }), [LIST]);

        expect(await screen.findByRole('link', { name: 'Edit' })).toHaveAttribute('href', `/lists/own/${LIST}`);
    });

    it('draws no numbers on a list that is not ranked', async () => {
        drawn(published({ isRanked: false }));

        expect(await screen.findByRole('heading', { name: 'It Takes Two 2021' })).toBeInTheDocument();
    });

    it('says what will fill a list with nothing on it, and asks the reader for nothing', async () => {
        drawn(published({ total: 0, games: [] }));

        expect(await screen.findByText('Nothing on this list yet.')).toBeInTheDocument();
    });
});
