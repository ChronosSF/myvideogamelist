import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { AdminPage } from '@/pages/AdminPage';
import type { AuthContextValue } from '@/contexts/AuthContext';
import type { ComingSoonPick, CuratedEvent, ShowcaseName } from '@/types/calendarAdmin';
import type { ModerationQueue } from '@/types/moderation';
import { adminStats, userProfile } from '@/test/factories';

/**
 * Auth, mocked: the real provider fetches, and the page only reads who is signed in. One
 * module-level object handed back on every call — a fresh literal per render re-runs every effect
 * that depends on it, which ends in a heap crash rather than a failed assertion.
 */
const auth: AuthContextValue = {
    user: null,
    loading: false,
    login: vi.fn(async () => {}),
    register: vi.fn(async () => ({ emailSent: true })),
    resendConfirmation: vi.fn(async () => {}),
    confirmEmail: vi.fn(async () => {}),
    requestPasswordReset: vi.fn(async () => {}),
    resetPassword: vi.fn(async () => {}),
    logout: vi.fn(async () => {}),
    updateUserName: vi.fn(async () => {}),
    updateProfileVisibility: vi.fn(async () => {}),
    updateProfileDetails: vi.fn(async () => {}),
    updateLook: vi.fn(async () => {}),
    deleteAccount: vi.fn(async () => {}),
};

vi.mock('@/hooks/useAuth', () => ({ useAuth: () => auth }));

const ADMIN = userProfile({ id: 'admin-1', userName: 'stamen', isAdmin: true });

function event(overrides: Partial<CuratedEvent> = {}): CuratedEvent {
    return {
        id: 1,
        kind: 'sale',
        store: 'steam',
        name: 'Steam Autumn Sale',
        startsOn: '2026-10-01',
        endsOn: '2026-10-08',
        url: 'https://partner.steamgames.com/doc/marketing/upcoming_events',
        updatedAt: '2026-09-28T12:00:00Z',
        ...overrides,
    };
}

/** The games the fake API's IGDB knows, by id: what a pick is named by. */
const IGDB_TITLES: Record<number, string> = { 52189: 'Grand Theft Auto VI', 67195: 'Witchbrook' };

/**
 * The admin API, in memory: it answers the page's reads from what it holds and applies its writes,
 * refusing a showcase name it already has, and a pick of a game IGDB does not know, in the shapes the
 * real one does.
 */
function fakeApi(initial: {
    events?: CuratedEvent[];
    names?: ShowcaseName[];
    picks?: ComingSoonPick[];
    /** The status the picks' own read answers with, held by the test so that it can change it mid-test. */
    picksRead?: { status: number };
    refuse?: number;
    statsFail?: number;
    /** What the moderation card reads; nothing reported and nothing hidden unless a test says otherwise. */
    queue?: ModerationQueue;
} = {}) {
    const events = [...(initial.events ?? [])];
    const names = [...(initial.names ?? [])];
    let picks = [...(initial.picks ?? [])];
    let nextId = 100;

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (initial.refuse) return new Response(null, { status: initial.refuse });

        if (url === '/api/admin/stats' && method === 'GET') {
            return initial.statsFail ? new Response(null, { status: initial.statsFail }) : Response.json(adminStats());
        }
        if (url === '/api/admin/moderation' && method === 'GET') {
            return Response.json(initial.queue ?? {
                reviews: [], reviewsTotal: 0, profiles: [], profilesTotal: 0, hidden: [], hiddenTotal: 0,
            });
        }
        if (url === '/api/admin/curated-lists' && method === 'GET') return Response.json([]);
        if (url === '/api/admin/calendar/events' && method === 'GET') return Response.json(events);
        if (url === '/api/admin/calendar/showcase-names' && method === 'GET') return Response.json(names);
        if (url === '/api/admin/coming-soon' && method === 'GET') {
            const status = initial.picksRead?.status ?? 200;
            return status === 200 ? Response.json(picks) : new Response(null, { status });
        }

        if (url.startsWith('/api/admin/coming-soon/') && method === 'PUT') {
            const gameId = Number(url.split('/').pop());
            const title = IGDB_TITLES[gameId];
            if (title === undefined) {
                return Response.json(
                    { title: 'One or more validation errors occurred.', errors: { gameId: ['IGDB has no game with that id.'] } },
                    { status: 400 });
            }
            const { kind } = JSON.parse(String(init?.body)) as Pick<ComingSoonPick, 'kind'>;
            const saved: ComingSoonPick = { gameId, title, kind, pickedAt: '2026-10-25T12:00:00Z' };
            picks = [...picks.filter(p => p.gameId !== gameId), saved];
            return Response.json(saved);
        }

        if (url.startsWith('/api/admin/coming-soon/') && method === 'DELETE') {
            const gameId = Number(url.split('/').pop());
            picks = picks.filter(p => p.gameId !== gameId);
            return new Response(null, { status: 204 });
        }

        if (url === '/api/admin/calendar/events' && method === 'POST') {
            const added = { ...JSON.parse(String(init?.body)), id: nextId++, updatedAt: '2026-09-29T12:00:00Z' };
            events.push(added);
            return Response.json(added);
        }

        if (url.startsWith('/api/admin/calendar/events/') && method === 'DELETE') {
            const id = Number(url.split('/').pop());
            events.splice(events.findIndex(e => e.id === id), 1);
            return new Response(null, { status: 204 });
        }

        if (url === '/api/admin/calendar/showcase-names' && method === 'POST') {
            const { prefix } = JSON.parse(String(init?.body)) as { prefix: string };
            if (names.some(n => n.prefix.toLowerCase() === prefix.toLowerCase())) {
                return Response.json(
                    { title: 'One or more validation errors occurred.', errors: { Prefix: ['That name is already on the list.'] } },
                    { status: 400 });
            }
            const added = { id: nextId++, prefix };
            names.push(added);
            return Response.json(added);
        }

        throw new Error(`unexpected fetch: ${method} ${url}`);
    });

    vi.stubGlobal('fetch', fetchMock);
    return fetchMock;
}

function renderPage() {
    return render(
        <MemoryRouter>
            <AdminPage />
        </MemoryRouter>,
    );
}

beforeEach(() => {
    // Only the clock, so that what counts as past is fixed; the timers userEvent waits on stay real.
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 8, 29, 12, 0));
    auth.user = ADMIN;
    auth.loading = false;
});

afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
});

describe('AdminPage for anybody who is not an admin', () => {
    it('asks a signed-out visitor to sign in, and asks the API for nothing', () => {
        auth.user = null;
        const fetchMock = fakeApi();
        renderPage();

        expect(screen.getByText('Sign in to use this page.')).toBeInTheDocument();
        expect(fetchMock).not.toHaveBeenCalled();
    });

    it('tells a signed-in account it is not an admin, and asks the API for nothing', () => {
        auth.user = userProfile({ isAdmin: false });
        const fetchMock = fakeApi();
        renderPage();

        expect(screen.getByText('Only an admin can use this page.')).toBeInTheDocument();
        expect(fetchMock).not.toHaveBeenCalled();
    });

    it('believes the server over the navbar when the server refuses', async () => {
        // An account the client still thinks is an admin, after its id left the configuration.
        fakeApi({ refuse: 403 });
        renderPage();

        expect(await screen.findByRole('alert')).toHaveTextContent('Only an admin can use this page.');
        // Retrying cannot turn a refusal into an answer, so it is not offered.
        expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    });
});

describe('AdminPage while it loads', () => {
    it('draws its two cards as shapes, and says in words what it is waiting for', () => {
        auth.loading = true;
        renderPage();

        expect(screen.getByRole('status')).toHaveTextContent('Loading the admin page…');
        expect(document.querySelectorAll('.admin-card.skeleton-sheen')).toHaveLength(2);
        expect(document.querySelector('.animate-spin')).toBeNull();
    });

    it("keeps them until the calendar's data answers, then puts the cards in their place", async () => {
        fakeApi({ events: [event()] });
        renderPage();

        // A status of its own: the statistics card above says "Counting…" in another (ADR 0051).
        expect(screen.getByText("Loading the calendar's data…")).toHaveAttribute('role', 'status');

        expect(await screen.findByRole('list', { name: 'Current and upcoming' })).toBeInTheDocument();
        expect(screen.queryByText("Loading the calendar's data…")).not.toBeInTheDocument();
        expect(document.querySelectorAll('.skeleton-sheen')).toHaveLength(0);
    });
});

describe('AdminPage for an admin', () => {
    it('counts what members do, above the calendar', async () => {
        fakeApi();
        renderPage();

        const counted = await screen.findByRole('region', { name: 'Members, counted' });
        expect(await within(counted).findByText('Seen in 7 days')).toBeInTheDocument();
        expect(within(counted).getByRole('table')).toBeInTheDocument();
        expect(await screen.findByRole('form', { name: 'Add an event' })).toBeInTheDocument();
    });

    it('keeps the calendar usable when the count fails, with a retry on the count alone', async () => {
        fakeApi({ statsFail: 500 });
        renderPage();

        const counted = await screen.findByRole('region', { name: 'Members, counted' });
        expect(await within(counted).findByRole('alert')).toHaveTextContent('could not be counted (500)');
        expect(within(counted).getByRole('button', { name: 'Try again' })).toBeInTheDocument();
        expect(await screen.findByRole('form', { name: 'Add an event' })).toBeInTheDocument();
    });

    it('lists what is current or coming first, and folds away what is over', async () => {
        fakeApi({
            events: [
                event({ id: 1, name: 'Steam Summer Sale', startsOn: '2026-06-25', endsOn: '2026-07-09' }),
                event({ id: 2, name: 'Steam Autumn Sale', startsOn: '2026-09-24', endsOn: '2026-10-01' }),
                event({ id: 3, name: 'Epic Holiday Sale', store: 'epic', startsOn: '2026-12-10', endsOn: '2027-01-07' }),
            ],
        });
        renderPage();

        const coming = await screen.findByRole('list', { name: 'Current and upcoming' });
        expect(within(coming).getByText('Steam Autumn Sale')).toBeInTheDocument();
        expect(within(coming).getByText('Epic Holiday Sale')).toBeInTheDocument();
        expect(within(coming).getByText(/Dec 10, 2026 – Jan 7, 2027/)).toBeInTheDocument();
        expect(within(coming).queryByText('Steam Summer Sale')).not.toBeInTheDocument();

        expect(screen.getByText('Past events (1)')).toBeInTheDocument();
    });

    it('adds a one-day event with its first day as its last, and keeps the kind, store and link for the next', async () => {
        const fetchMock = fakeApi();
        const actor = userEvent.setup();
        renderPage();

        const form = await screen.findByRole('form', { name: 'Add an event' });
        await actor.type(within(form).getByLabelText('Name'), 'Steam Next Fest');
        await actor.selectOptions(within(form).getByLabelText('Kind'), 'Fest');
        fireEvent.change(within(form).getByLabelText('First day'), { target: { value: '2026-10-19' } });
        await actor.type(within(form).getByLabelText('Announced at'), 'https://partner.steamgames.com/doc/marketing/upcoming_events');
        await actor.click(within(form).getByRole('button', { name: 'Add event' }));

        const coming = await screen.findByRole('list', { name: 'Current and upcoming' });
        expect(within(coming).getByText('Steam Next Fest')).toBeInTheDocument();

        const [, init] = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!;
        expect(JSON.parse(String(init?.body))).toMatchObject({
            kind: 'fest',
            store: 'steam',
            startsOn: '2026-10-19',
            endsOn: '2026-10-19',
        });

        expect(within(form).getByLabelText('Name')).toHaveValue('');
        expect(within(form).getByLabelText('Kind')).toHaveValue('fest');
        expect(within(form).getByLabelText('Announced at')).toHaveValue(
            'https://partner.steamgames.com/doc/marketing/upcoming_events');
    });

    it('will not add an event without the page it was announced on', async () => {
        const fetchMock = fakeApi();
        const actor = userEvent.setup();
        renderPage();

        const form = await screen.findByRole('form', { name: 'Add an event' });
        await actor.type(within(form).getByLabelText('Name'), 'Steam Winter Sale');
        fireEvent.change(within(form).getByLabelText('First day'), { target: { value: '2026-12-17' } });
        await actor.click(within(form).getByRole('button', { name: 'Add event' }));

        expect(within(form).getByLabelText('Announced at')).toHaveAttribute('aria-invalid', 'true');
        expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false);
    });

    it('asks before removing an event', async () => {
        const fetchMock = fakeApi({ events: [event()] });
        const actor = userEvent.setup();
        renderPage();

        await actor.click(await screen.findByRole('button', { name: 'Remove Steam Autumn Sale' }));
        await actor.click(screen.getByRole('button', { name: 'Keep' }));
        expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'DELETE')).toBe(false);

        await actor.click(screen.getByRole('button', { name: 'Remove Steam Autumn Sale' }));
        await actor.click(within(screen.getByRole('group', { name: 'Remove Steam Autumn Sale?' }))
            .getByRole('button', { name: 'Remove' }));

        expect(await screen.findByText('Nothing current or coming up.')).toBeInTheDocument();
    });

    it('adds a showcase name, sending the header every write needs', async () => {
        const fetchMock = fakeApi();
        const actor = userEvent.setup();
        renderPage();

        await actor.type(await screen.findByLabelText('Name starts with'), 'State of Play');
        await actor.click(screen.getByRole('button', { name: 'Add' }));

        const listed = await screen.findByRole('list', { name: 'Showcase names' });
        expect(within(listed).getByText('State of Play')).toBeInTheDocument();
        expect(screen.getByLabelText('Name starts with')).toHaveValue('');

        const [, init] = fetchMock.mock.calls.find(([, init]) => init?.method === 'POST')!;
        expect(new Headers(init?.headers).get('X-MVGL-Request')).toBe('1');
    });

    it('pins a game by the address of its page, sending the header every write needs', async () => {
        const fetchMock = fakeApi();
        const actor = userEvent.setup();
        renderPage();

        await actor.type(await screen.findByLabelText('Game’s IGDB id, or its page’s address'), 'https://myvideogamelist.net/games/52189');
        await actor.click(screen.getByRole('button', { name: 'Save' }));

        const listed = await screen.findByRole('list', { name: 'Pinned and hidden games' });
        expect(within(listed).getByRole('link', { name: 'Grand Theft Auto VI' })).toHaveAttribute('href', '/games/52189');
        expect(within(listed).getByText(/Pinned/)).toBeInTheDocument();

        const [url, init] = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT')!;
        expect(String(url)).toBe('/api/admin/coming-soon/52189');
        expect(JSON.parse(String(init?.body))).toEqual({ kind: 'pin' });
        expect(new Headers(init?.headers).get('X-MVGL-Request')).toBe('1');
    });

    it('hides a game, and a second pick of it replaces the first', async () => {
        fakeApi({ picks: [{ gameId: 67195, title: 'Witchbrook', kind: 'pin', pickedAt: '2026-10-24T12:00:00Z' }] });
        const actor = userEvent.setup();
        renderPage();

        await actor.type(await screen.findByLabelText('Game’s IGDB id, or its page’s address'), '67195');
        await actor.selectOptions(screen.getByLabelText('Pin or hide'), 'hide');
        await actor.click(screen.getByRole('button', { name: 'Save' }));

        const listed = await screen.findByRole('list', { name: 'Pinned and hidden games' });
        expect(await within(listed).findByText(/Hidden/)).toBeInTheDocument();
        expect(within(listed).getAllByRole('listitem')).toHaveLength(1);
    });

    it('says beside the box when IGDB has no game by that id, and refuses what is no id without asking', async () => {
        const fetchMock = fakeApi();
        const actor = userEvent.setup();
        renderPage();

        const box = await screen.findByLabelText('Game’s IGDB id, or its page’s address');
        await actor.type(box, 'Grand Theft Auto');
        await actor.click(screen.getByRole('button', { name: 'Save' }));
        expect(await screen.findByText('Type a game’s IGDB id, or paste the address of its page.')).toBeInTheDocument();
        expect(fetchMock.mock.calls.some(([, init]) => init?.method === 'PUT')).toBe(false);

        await actor.clear(box);
        await actor.type(box, '1');
        await actor.click(screen.getByRole('button', { name: 'Save' }));
        expect(await screen.findByText('IGDB has no game with that id.')).toBeInTheDocument();
        expect(box).toHaveAttribute('aria-invalid', 'true');
    });

    it('keeps the calendar editable when the picks cannot be read, with a retry on the picks alone', async () => {
        const picksRead = { status: 500 };
        fakeApi({ names: [{ id: 1, prefix: 'Nintendo Direct' }], picksRead });
        const actor = userEvent.setup();
        renderPage();

        // The calendar's cards are there and usable; the picks' card says what failed, and offers no form.
        expect(await screen.findByRole('list', { name: 'Showcase names' })).toBeInTheDocument();
        expect(screen.getByLabelText('Name starts with')).toBeEnabled();
        expect(screen.getByText('The pinned and hidden games could not be loaded.')).toBeInTheDocument();
        expect(screen.queryByLabelText('Game’s IGDB id, or its page’s address')).toBeNull();

        picksRead.status = 200;
        await actor.click(screen.getByRole('button', { name: 'Try again' }));

        expect(await screen.findByLabelText('Game’s IGDB id, or its page’s address')).toBeInTheDocument();
        expect(screen.queryByText('The pinned and hidden games could not be loaded.')).toBeNull();
    });

    it('removes a pick', async () => {
        fakeApi({ picks: [{ gameId: 52189, title: 'Grand Theft Auto VI', kind: 'hide', pickedAt: '2026-10-24T12:00:00Z' }] });
        const actor = userEvent.setup();
        renderPage();

        await actor.click(await screen.findByRole('button', { name: 'Remove Grand Theft Auto VI' }));

        expect(await screen.findByText('Nothing pinned or hidden: both panels are IGDB’s counts alone.')).toBeInTheDocument();
    });

    it('says beside the box when a name is already on the list', async () => {
        fakeApi({ names: [{ id: 1, prefix: 'Nintendo Direct' }] });
        const actor = userEvent.setup();
        renderPage();

        const box = await screen.findByLabelText('Name starts with');
        await actor.type(box, 'nintendo direct');
        await actor.click(screen.getByRole('button', { name: 'Add' }));

        expect(await screen.findByText('That name is already on the list.')).toBeInTheDocument();
        expect(box).toHaveAttribute('aria-invalid', 'true');
        expect(box).toHaveValue('nintendo direct');
    });
});
