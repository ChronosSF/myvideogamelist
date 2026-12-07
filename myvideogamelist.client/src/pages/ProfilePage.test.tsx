import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, RouterContextProvider, createRoutesStub, type LoaderFunction } from 'react-router';
import { ErrorBoundary, ProfilePage, headers, loader, meta } from '@/pages/ProfilePage';
import { RATE_LIMITED } from '@/lib/api';
import { CACHE_NOT_FOUND, CACHE_PROFILE, PRIVATE_NO_STORE } from '@/lib/cache';
import type { PublicActivity, PublicProfile } from '@/types/profile';
import type { Route } from './+types/ProfilePage';

type Tag = Partial<Record<'title' | 'name' | 'property' | 'content' | 'rel' | 'href', string>>;

const SITE = { siteUrl: 'https://myvideogamelist.net', indexable: true };

/**
 * The tags for a profile, given only the figures `meta` reads. The rest of the document is the
 * component's business and is left out, which is what the cast is for.
 */
function tagsFor({
    publicId = 'b4kz9q2mxw7c',
    userName = 'AliceInChains',
    displayName = null as string | null,
    page = 1,
    recorded = 12,
    favourites = 0,
    // `'absent'` leaves the field out, as an API a release behind does. Not `undefined`, which a
    // destructuring default would quietly turn back into `true`.
    listed = true as boolean | 'absent',
} = {}): Tag[] {
    const profile = {
        publicId,
        userName,
        displayName,
        favourites,
        library: { tracked: recorded, recorded, byStatus: { finished: 3 } },
        ...(listed === 'absent' ? {} : { listed }),
    };

    return meta({ loaderData: { profile, page, site: SITE } } as unknown as Route.MetaArgs) as Tag[];
}

const canonical = (tags: Tag[]) => tags.find(tag => tag.rel === 'canonical')?.href;
const title = (tags: Tag[]) => tags.find(tag => tag.title !== undefined)?.title;
const noindex = (tags: Tag[]) => tags.some(tag => tag.name === 'robots' && tag.content?.includes('noindex'));

describe('ProfilePage meta', () => {
    it('calls itself by its id and the name as its owner wrote it, from the data and never the URL', () => {
        // ADR 0096: the id is what is looked up, and the name is the API's answer, the spelling the
        // sitemap lists too. Any other name was redirected here before this runs.
        expect(canonical(tagsFor())).toBe('https://myvideogamelist.net/u/b4kz9q2mxw7c/AliceInChains');
    });

    it('gives each page of reviews its own canonical URL, and the first page none of the query', () => {
        expect(canonical(tagsFor({ page: 3 }))).toBe('https://myvideogamelist.net/u/b4kz9q2mxw7c/AliceInChains?page=3');
        expect(canonical(tagsFor({ page: 1 }))).toBe('https://myvideogamelist.net/u/b4kz9q2mxw7c/AliceInChains');
    });

    it('says whose profile it is in Open Graph terms', () => {
        const tags = tagsFor();

        expect(tags).toContainEqual({ property: 'og:type', content: 'profile' });
        expect(tags).toContainEqual({ property: 'profile:username', content: 'AliceInChains' });
    });

    it('keeps a published profile the sitemap does not list out of the index', () => {
        // `listed` is the answer of the query the sitemap runs. A page listed in the sitemap and marked
        // noindex is reported as an error, so the page takes the sitemap's word for it.
        const empty = tagsFor({ recorded: 0, favourites: 0, listed: false });

        expect(noindex(empty)).toBe(true);
        expect(canonical(empty)).toBeUndefined();
    });

    it('decides by `listed` alone, never by the figures beside it', () => {
        // One definition of an empty profile, the server's (issue 346): what counts towards it — a
        // favourite with nothing recorded, say — is the server's to say, and restating it here is how
        // the two drift.
        expect(noindex(tagsFor({ recorded: 0, favourites: 4, listed: true }))).toBe(false);
        expect(noindex(tagsFor({ recorded: 0, favourites: 0, listed: true }))).toBe(false);
        expect(noindex(tagsFor({ recorded: 12, favourites: 4, listed: false }))).toBe(true);
    });

    it('indexes the page when the API is a release behind and sends no `listed`', () => {
        // That release's sitemap may still list the profile, and the edge keeps what is drawn now for an
        // hour: a page marked noindex while listed is the error the whole rule exists to prevent.
        const tags = tagsFor({ recorded: 0, favourites: 0, listed: 'absent' });

        expect(noindex(tags)).toBe(false);
        expect(canonical(tags)).toBe('https://myvideogamelist.net/u/b4kz9q2mxw7c/AliceInChains');
    });

    it('is titled by the handle when there is no display name', () => {
        expect(title(tagsFor())).toBe('AliceInChains - MyVideoGameList');
    });

    it('leads its title with the handle, and puts the display name after it', () => {
        // A search result or a tab is somewhere the handle identifies the account, and a title cut
        // short must not cut the handle off in favour of a name anybody may choose.
        const tags = tagsFor({ displayName: 'Alice Cooper' });

        expect(title(tags)).toBe('AliceInChains (Alice Cooper) - MyVideoGameList');
        expect(title(tagsFor({ displayName: 'Alice Cooper', page: 2 })))
            .toBe('AliceInChains (Alice Cooper), reviews page 2 - MyVideoGameList');
    });

    it('is titled by the handle when the API is a release behind and sends no display name', () => {
        // A rolling deploy pairs a new front end with an old API for a few minutes, and what is drawn
        // then is shared at the edge for an hour: "undefined (@…)" must not be what is kept.
        const profile = { userName: 'AliceInChains', favourites: 0, library: { tracked: 12, recorded: 12, byStatus: { finished: 3 } } };
        const tags = meta({ loaderData: { profile, page: 1, site: SITE } } as unknown as Route.MetaArgs) as Tag[];

        expect(title(tags)).toBe('AliceInChains - MyVideoGameList');
    });

    it('keeps the handle as its address and its username, whatever the display name', () => {
        // The display name is in no URL and belongs to nobody exclusively (ADR 0027).
        const tags = tagsFor({ displayName: 'Alice Cooper' });

        expect(canonical(tags)).toBe('https://myvideogamelist.net/u/b4kz9q2mxw7c/AliceInChains');
        expect(tags).toContainEqual({ property: 'profile:username', content: 'AliceInChains' });
    });
});

/** The imported profile's public id, the half of its address that is looked up (ADR 0096). */
const CHRONOS = 'k3f9x2m7bq4z';

/**
 * A published profile whose library came by import and has never been moved here: games on every
 * shelf, a chart drawn from the dates on their playthroughs, and no status change at all — so no
 * `trackingSince`. Each test narrows it to what it is about.
 */
function importedProfile(activity: Partial<PublicActivity> = {}, recorded = 606): PublicProfile {
    return {
        publicId: CHRONOS,
        userName: 'ChronosSF',
        displayName: null,
        avatarUrl: null,
        bio: null,
        activity: {
            trackingSince: null,
            months: [{ month: '2026-09', started: 2, finished: 2, dropped: 0 }],
            currentStreakMonths: 5,
            longestStreakMonths: 8,
            ...activity,
        },
        library: {
            tracked: recorded,
            recorded,
            wishlisted: 0,
            byStatus: { backlog: 0, playing: 0, on_hold: 0, finished: recorded, dropped: 0 },
            completionRate: recorded === 0 ? null : 1,
        },
        scores: { scored: 0, mean: null, distribution: Array(10).fill(0) },
        playtime: { playthroughs: 0, totalMinutes: 0, withHours: 0 },
        reviews: 0,
        favourites: 0,
        listed: recorded !== 0,
    };
}

function renderProfile(profile: PublicProfile) {
    const loaderData = { profile, reviews: null, favourites: null, page: 1, site: SITE };
    return render(
        <MemoryRouter>
            <ProfilePage {...({ loaderData } as unknown as Route.ComponentProps)} />
        </MemoryRouter>,
    );
}

describe('ProfilePage header', () => {
    it('dates the tracking from the first status change', () => {
        renderProfile(importedProfile({ trackingSince: '2026-08-25T14:16:17+00:00' }));

        expect(screen.getByText('Tracking games here since 25 August 2026.')).toBeInTheDocument();
    });

    it('gives no date for an imported library with no status change, and does not call it empty', () => {
        // An import writes no events (ADR 0026 §2) and an imported date is not when tracking began
        // here (ADR 0047), so there is no date to give — and with 606 games on the page,
        // "has not tracked anything here yet" would be untrue.
        renderProfile(importedProfile());

        expect(screen.queryByText(/tracking games here since/i)).not.toBeInTheDocument();
        expect(screen.queryByText(/has not tracked anything here yet/i)).not.toBeInTheDocument();
        // The chart below still shows what the dates say.
        expect(screen.getByText('2026-09: started 2, finished 2, dropped 0')).toBeInTheDocument();
    });

    it('says once that there is nothing yet, and what will be here, when there is nothing at all', () => {
        // A page of dashes and empty bars says the same thing less clearly, as the owner's own
        // profile already judges.
        renderProfile(importedProfile({ months: [], currentStreakMonths: 0, longestStreakMonths: 0 }, 0));

        expect(screen.getByText('ChronosSF has not tracked anything here yet.')).toBeInTheDocument();
        expect(screen.getByText(
            'Once they add games to their lists, this page will show what they play and finish, how they '
                + 'score games, and the reviews they publish.',
        )).toBeInTheDocument();
        expect(screen.queryByText('Has not tracked anything here yet.')).not.toBeInTheDocument();
        expect(screen.queryByText('games tracked')).not.toBeInTheDocument();
    });

    it('keeps its sections for a profile whose only content is a wishlist, which they report', () => {
        const wishing = importedProfile({ months: [], currentStreakMonths: 0, longestStreakMonths: 0 }, 0);
        renderProfile({ ...wishing, library: { ...wishing.library, wishlisted: 3 } });

        expect(screen.getByText('Has not tracked anything here yet.')).toBeInTheDocument();
        expect(screen.getByText(/^Plus 3 on their wishlist/)).toBeInTheDocument();
    });

    it('keeps its sections for a profile whose only content is a shelf of favourites', () => {
        // A favourite needs no entry (ADR 0029), and `meta` indexes such a profile, so it must not
        // read as one with nothing on it.
        const choosing = importedProfile({ months: [], currentStreakMonths: 0, longestStreakMonths: 0 }, 0);
        renderProfile({ ...choosing, favourites: 2 });

        expect(screen.queryByText('ChronosSF has not tracked anything here yet.')).not.toBeInTheDocument();
        expect(screen.getByRole('heading', { name: 'Favourites' })).toBeInTheDocument();
    });

    it('keeps its sections for a profile whose only record is a month of activity', () => {
        renderProfile(importedProfile({}, 0));

        expect(screen.queryByText('ChronosSF has not tracked anything here yet.')).not.toBeInTheDocument();
        expect(screen.getByText('2026-09: started 2, finished 2, dropped 0')).toBeInTheDocument();
    });
});

describe('ProfilePage empty sections', () => {
    /** Something recorded, so the sections are drawn, and nothing in any of them. */
    const quiet = () => {
        const profile = importedProfile({ months: [], currentStreakMonths: 0, longestStreakMonths: 0 }, 0);
        return { ...profile, library: { ...profile.library, wishlisted: 1 } };
    };

    it('say what will fill them, without asking a visitor to do anything', () => {
        // The reader is usually not the owner, so each says what goes there and never "rate a game".
        renderProfile(quiet());

        expect(screen.getByText(
            'No status changes or playthrough dates recorded yet. The games they start, finish and drop will show here, month by month.',
        )).toBeInTheDocument();
        expect(screen.getByText(
            'ChronosSF has not scored anything yet. Their scores will show here, from 1 to 10, as they rate games.',
        )).toBeInTheDocument();
        expect(screen.getByText('ChronosSF has not published any reviews yet. Reviews they publish will show here.'))
            .toBeInTheDocument();
        expect(screen.queryByText(/rate a game/i)).not.toBeInTheDocument();
    });
});

/** A profile document's three requests, answered from a table of how each should go. */
function stubProfileApi(answers: { profile: Array<number | 'unreachable'>; reviews?: number; total?: number }) {
    let call = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.includes('/reviews')) {
            return new Response(
                JSON.stringify({ userName: 'ChronosSF', reviews: [], total: answers.total ?? 0, page: 1, pageSize: 20 }),
                { status: answers.reviews ?? 200 },
            );
        }
        if (url.includes('/favourites')) {
            return new Response(JSON.stringify({ userName: 'ChronosSF', games: [] }), { status: 200 });
        }
        if (url.includes('/lists')) {
            return new Response(JSON.stringify({ userName: 'ChronosSF', lists: [] }), { status: 200 });
        }
        // The profile itself, answered in turn with each of these, repeating the last.
        const answer = answers.profile[Math.min(call++, answers.profile.length - 1)];
        if (answer === 'unreachable') throw new TypeError('Failed to fetch');
        return answer === 200
            ? new Response(JSON.stringify(importedProfile()), { status: 200 })
            : new Response('nope', { status: answer });
    });
    vi.stubGlobal('fetch', fetchMock);
    return fetchMock;
}

describe('ProfilePage when there is no profile to show', () => {
    afterEach(() => vi.unstubAllGlobals());

    function renderRoute(path = `/u/${CHRONOS}/ChronosSF`) {
        const Stub = createRoutesStub([{
            id: 'profile',
            path: '/u/:publicId/:userName?',
            Component: ProfilePage as unknown as React.ComponentType,
            ErrorBoundary,
            loader: loader as unknown as LoaderFunction,
        }]);
        render(<Stub initialEntries={[path]} />);
    }

    it('says what would put one here, in words that fit a private profile and an id nobody holds alike', async () => {
        // The two are one 404 on purpose (ADR 0027 §7), so nothing here may tell them apart.
        stubProfileApi({ profile: [404] });
        renderRoute();

        expect(await screen.findByRole('heading', { level: 1, name: 'There is no profile to show here' })).toBeInTheDocument();
        expect(screen.getByText('A profile shows here once its owner makes it public.')).toBeInTheDocument();
        expect(screen.queryByText(/private profile|no such user|does not exist/i)).not.toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    });

    it('says a page of reviews past the last is not there, and offers the first', async () => {
        // The profile has already answered as public, so saying so gives nothing away.
        stubProfileApi({ profile: [200], total: 3 });
        renderRoute(`/u/${CHRONOS}/ChronosSF?page=7`);

        expect(await screen.findByRole('heading', { level: 1, name: 'There is no such page of reviews' })).toBeInTheDocument();
        expect(screen.getByRole('link', { name: 'Go to the first page' })).toHaveAttribute('href', `/u/${CHRONOS}/ChronosSF`);
    });

    it('says the same of a page that is not a number, before the profile is asked about at all', async () => {
        const fetchMock = stubProfileApi({ profile: [200] });
        renderRoute(`/u/${CHRONOS}/ChronosSF?page=two`);

        expect(await screen.findByRole('heading', { level: 1, name: 'There is no such page of reviews' })).toBeInTheDocument();
        expect(fetchMock).not.toHaveBeenCalled();
    });

    it('is the same 404 for a segment that could not be an id, without asking the API', async () => {
        // One segment after /u/ is always an id (ADR 0096): a name there is a string nobody holds.
        const fetchMock = stubProfileApi({ profile: [200] });
        renderRoute('/u/ChronosSF');

        expect(await screen.findByRole('heading', { level: 1, name: 'There is no profile to show here' })).toBeInTheDocument();
        expect(fetchMock).not.toHaveBeenCalled();
    });

    it('draws the profile at its own address after redirecting another name there', async () => {
        stubProfileApi({ profile: [200] });
        renderRoute(`/u/${CHRONOS}/OldName`);

        expect(await screen.findByRole('heading', { level: 1, name: 'ChronosSF' })).toBeInTheDocument();
    });

    it("says the edge refused this reader's address for the rate, and blames nobody on our side", async () => {
        // What React Router throws when the rate rule answers a navigation's .data (ADR 0098).
        const Stub = createRoutesStub([{
            id: 'profile',
            path: '/u/:publicId/:userName?',
            Component: ProfilePage as unknown as React.ComponentType,
            ErrorBoundary,
            loader: () => { throw new Response('<!doctype html><h1>Too many requests</h1>', { status: 429 }); },
        }]);
        render(<Stub initialEntries={[`/u/${CHRONOS}/ChronosSF`]} />);

        expect(await screen.findByText(RATE_LIMITED)).toBeInTheDocument();
        expect(screen.queryByText(/our side|doctype/)).not.toBeInTheDocument();
        // Asking again at once only prolongs it.
        expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    });

    it('says a failure as the lists page does, and asks again when told to', async () => {
        stubProfileApi({ profile: [502, 200] });
        renderRoute();

        expect(await screen.findByRole('heading', { level: 1, name: 'Failed to load this profile' })).toBeInTheDocument();
        await userEvent.click(screen.getByRole('button', { name: 'Try again' }));

        expect(await screen.findByRole('heading', { level: 1, name: 'ChronosSF' })).toBeInTheDocument();
    });
});

describe('ProfilePage caching', () => {
    afterEach(() => vi.unstubAllGlobals());

    // With a context, which the loader's calls are traced through (ADR 0059).
    // `null` for an address with no name after the id, since `undefined` would take the default.
    const args = (search = '', userName: string | null = 'ChronosSF', publicId = CHRONOS) => ({
        params: { publicId, userName: userName ?? undefined },
        request: new Request(`https://myvideogamelist.net/u/${publicId}${userName === null ? '' : `/${userName}`}${search}`),
        context: new RouterContextProvider(),
    }) as unknown as Route.LoaderArgs;

    /** The redirect the loader threw, or a failure saying it threw something else. */
    async function redirectFor(search: string, userName: string | null) {
        const outcome = await loader(args(search, userName)).catch((error: unknown) => error);
        if (!(outcome instanceof Response)) throw new Error('The loader answered rather than redirecting.');
        return outcome;
    }

    it.each([
        ['an old name', 'OldName'],
        ['the name in other letter case', 'chronossf'],
        ['no name at all', null],
    ])('redirects %s to the address the profile has now, for good', async (_, userName) => {
        // Only the id was looked up; the name is the owner's to change (ADR 0096).
        stubProfileApi({ profile: [200] });

        const redirect = await redirectFor('', userName);

        expect(redirect.status).toBe(301);
        expect(redirect.headers.get('Location')).toBe(`/u/${CHRONOS}/ChronosSF`);
    });

    it('keeps the page of reviews it was asked for when it redirects', async () => {
        stubProfileApi({ profile: [200], total: 45 });

        expect((await redirectFor('?page=2', 'OldName')).headers.get('Location')).toBe(`/u/${CHRONOS}/ChronosSF?page=2`);
    });

    it('lets nobody keep the redirect, neither a browser nor the edge', async () => {
        // A 301 kept anywhere could meet a page rendered under the other name after a rename, and the
        // two would send a reader round in a loop (ADR 0096 §4).
        stubProfileApi({ profile: [200] });

        const redirect = await redirectFor('', 'OldName');

        expect(redirect.headers.get('Cache-Control')).toBe(PRIVATE_NO_STORE);
        expect(redirect.headers.get('X-Content-Type-Options')).toBe('nosniff');
    });

    it('calls off the reviews and favourites when it redirects, so the API does no work for nobody', async () => {
        const fetchMock = stubProfileApi({ profile: [200] });

        await redirectFor('', 'OldName');

        const signals = fetchMock.mock.calls
            .filter(([input]) => /\/(reviews|favourites)/.test(String(input)))
            // The stub is typed with one parameter; the loader passes the init beside it.
            .map(call => ((call as unknown[])[1] as RequestInit | undefined)?.signal);
        expect(signals).toHaveLength(2);
        expect(signals.every(signal => signal?.aborted)).toBe(true);
    });

    it('does not redirect the name the profile has, as its owner spells it', async () => {
        stubProfileApi({ profile: [200] });

        const outcome = await loader(args('', 'ChronosSF')).catch((error: unknown) => error);

        expect(outcome).not.toBeInstanceOf(Response);
    });

    it('answers a private profile and an id nobody holds before any redirect, as the same 404', async () => {
        // A wrong name on a private profile must not be told where the profile is.
        stubProfileApi({ profile: [404] });

        const outcome = await loader(args('', 'OldName')).catch((error: unknown) => error) as Response;

        expect(outcome.status).toBe(404);
        expect(outcome.headers.get('Location')).toBeNull();
    });

    const policyOf = (init: { loaderHeaders?: HeadersInit; errorHeaders?: HeadersInit }) => headers({
        loaderHeaders: new Headers(init.loaderHeaders),
        errorHeaders: init.errorHeaders === undefined ? undefined : new Headers(init.errorHeaders),
        parentHeaders: new Headers(),
        actionHeaders: new Headers(),
    } as Route.HeadersArgs)['Cache-Control'];

    /** What the loader's answer, or the Response it threw, says about caching. */
    async function policyFor(search = '') {
        const outcome = await loader(args(search)).catch((error: unknown) => error);
        if (outcome instanceof Response) {
            return policyOf({ errorHeaders: outcome.headers, loaderHeaders: outcome.headers });
        }
        return policyOf({ loaderHeaders: (outcome as { init: ResponseInit }).init.headers });
    }

    it('shares a whole page, and nothing that degraded', async () => {
        stubProfileApi({ profile: [200] });
        expect(await policyFor()).toBe(CACHE_PROFILE);

        stubProfileApi({ profile: [200], reviews: 500 });
        expect(await policyFor()).toBe(PRIVATE_NO_STORE);
    });

    it("hands on a 404's short policy and a failure's refusal", async () => {
        stubProfileApi({ profile: [404] });
        expect(await policyFor()).toBe(CACHE_NOT_FOUND);

        stubProfileApi({ profile: [200] });
        expect(await policyFor('?page=two')).toBe(CACHE_NOT_FOUND);

        stubProfileApi({ profile: ['unreachable'] });
        expect(await policyFor()).toBe(PRIVATE_NO_STORE);
    });

    it('lets nothing store a failure that was not a Response, now that this route is its own boundary', () => {
        expect(policyOf({})).toBe(PRIVATE_NO_STORE);
    });

    it('does not call a profile missing when it could not be loaded', () => {
        const titleFor = (status: number) => (meta({
            loaderData: undefined,
            error: { status, statusText: '', internal: false, data: '' },
        } as unknown as Route.MetaArgs) as Tag[])[0].title;

        expect(titleFor(404)).toBe('Profile not found - MyVideoGameList');
        expect(titleFor(502)).toBe('Profile unavailable - MyVideoGameList');
    });
});

/** The imported profile again, with what its owner wrote about themselves. */
function describedProfile(details: Partial<Pick<PublicProfile, 'displayName' | 'avatarUrl' | 'bio'>>) {
    return { ...importedProfile(), ...details };
}

describe('ProfilePage, what the owner wrote about themselves', () => {
    it('is headed by the handle alone when there is no display name', () => {
        renderProfile(importedProfile());

        expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(/^ChronosSF$/);
    });

    it('puts the display name beside the handle, never in place of it', () => {
        renderProfile(describedProfile({ displayName: 'Stamen' }));

        const heading = screen.getByRole('heading', { level: 1 });
        expect(heading).toHaveTextContent('Stamen @ChronosSF');
        // Isolated, so a name written right to left cannot reorder the handle after it.
        expect(heading.querySelector('bdi')).toHaveTextContent(/^Stamen$/);
    });

    it('shows the bio as plain text, its line breaks and markup-looking text as written', () => {
        const bio = 'Mostly RPGs.\n\n  <b>Slowly</b>, and **never** in a hurry.';
        renderProfile(describedProfile({ bio }));

        const paragraph = screen.getByText(/Mostly RPGs\./);
        // One text node holding exactly what was written: nothing parsed, nothing collapsed.
        expect(paragraph.textContent).toBe(bio);
        expect(paragraph.querySelector('b')).toBeNull();
        // Laid out in whichever direction it was written, and the element the next test looks for.
        expect(paragraph).toHaveAttribute('dir', 'auto');
        expect(paragraph).toHaveClass('public-profile-bio');
    });

    it('has no bio paragraph when there is no bio', () => {
        const { container } = renderProfile(importedProfile());

        expect(container.querySelector('.public-profile-bio')).toBeNull();
    });

    it('renders as it did before the three fields when the API does not send them', () => {
        // An API a release behind, mid-deploy: the fields are absent rather than null.
        const { displayName: _name, avatarUrl: _avatar, bio: _bio, ...older } = importedProfile();
        const { container } = renderProfile(older as PublicProfile);

        expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(/^ChronosSF$/);
        expect(container.querySelector('.public-profile-bio')).toBeNull();
        expect(container.querySelector('img')).toBeNull();
    });

    it('loads the avatar without a referrer or a cookie, lazily, and as decoration', () => {
        const { container } = renderProfile(
            describedProfile({ avatarUrl: 'https://avatars.githubusercontent.com/u/9919?v=4' }),
        );

        const image = container.querySelector('img');
        expect(image).not.toBeNull();
        expect(image).toHaveAttribute('src', 'https://avatars.githubusercontent.com/u/9919?v=4');
        expect(image).toHaveAttribute('referrerpolicy', 'no-referrer');
        expect(image).toHaveAttribute('crossorigin', 'anonymous');
        expect(image).toHaveAttribute('loading', 'lazy');
        expect(image).toHaveAttribute('alt', '');
    });

    it('shows the handle\'s initial when there is no avatar', () => {
        const { container } = renderProfile(importedProfile());

        expect(container.querySelector('img')).toBeNull();
        expect(container.querySelector('.public-profile-avatar')).toHaveTextContent('C');
    });
});
