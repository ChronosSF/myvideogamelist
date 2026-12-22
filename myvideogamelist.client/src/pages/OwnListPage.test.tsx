import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createRoutesStub } from 'react-router';
import { CustomListsProvider } from '@/contexts/CustomListsProvider';
import { OwnListPage } from '@/pages/OwnListPage';
import { empty, expectSentThroughApiFetch, held, json, stubApi, tearDownApi } from '@/test/api';
import { game, userProfile } from '@/test/factories';
import type { OwnList, OwnListDetail } from '@/types/customList';

const LIST = 'q9bdkhz2mx7c';

// Module-level and handed back whole on every call, as the providers' tests keep theirs.
const auth = {
    user: userProfile({ id: 'u1', userName: 'alex', publicId: 'b4kz9q2mxw7c', profileVisibility: 'private' }),
    loading: false,
    updateProfileVisibility: vi.fn(async () => {}),
};
vi.mock('@/hooks/useAuth', () => ({ useAuth: () => auth }));

function summary(overrides: Partial<OwnList> = {}): OwnList {
    return {
        listId: LIST, name: 'Co-op', description: null, visibility: 'private', isRanked: false,
        createdAt: '2026-12-07T12:00:00Z', updatedAt: '2026-12-07T12:00:00Z', publishedAt: null, hidden: false,
        gameIds: [1, 2], isCurated: false, ...overrides,
    };
}

function detail(list: OwnList = summary()): OwnListDetail {
    return {
        list,
        games: [
            // Out of order on purpose: the page draws the placed first, then the rest oldest first.
            { game: game({ id: 2, title: 'It Takes Two' }), note: null, addedAt: '2026-12-07T12:01:00Z', position: null },
            { game: game({ id: 1, title: 'Portal 2' }), note: 'Start here.', addedAt: '2026-12-07T12:02:00Z', position: 1024 },
        ],
    };
}

function drawn() {
    const Stub = createRoutesStub([{ path: '/lists/own/:listId', Component: OwnListPage }]);
    render(<CustomListsProvider><Stub initialEntries={[`/lists/own/${LIST}`]} /></CustomListsProvider>);
}

afterEach(() => {
    tearDownApi();
    auth.user = { ...auth.user, profileVisibility: 'private', isAdmin: false };
});

describe('OwnListPage', () => {
    it('draws the games placed by hand first, then the rest, each with its note', async () => {
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [summary()], cap: 3 }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail()),
        });
        drawn();

        const rows = await screen.findAllByRole('listitem');
        expect(within(rows[0]).getByRole('link', { name: 'Portal 2' })).toBeInTheDocument();
        expect(within(rows[0]).getByText('Start here.')).toBeInTheDocument();
        expect(within(rows[1]).getByRole('link', { name: 'It Takes Two' })).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Move Portal 2' })).toBeInTheDocument();
    });

    it('takes a game off at once, and puts it back with its note when the server refuses', async () => {
        const answer = held();
        const api = stubApi({
            'GET /api/custom-lists': () => json({ lists: [summary()], cap: 3 }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail()),
            [`DELETE /api/custom-lists/${LIST}/games/1`]: () => answer.answer,
        });
        drawn();

        await userEvent.click(await screen.findByRole('button', { name: 'Take Portal 2 off the list' }));

        expect(screen.queryByRole('link', { name: 'Portal 2' })).not.toBeInTheDocument();
        expectSentThroughApiFetch(api.callsTo('DELETE', `/api/custom-lists/${LIST}/games/1`)[0]);

        await act(async () => answer.release(empty(500)));

        await waitFor(() => expect(screen.getByRole('link', { name: 'Portal 2' })).toBeInTheDocument());
        expect(screen.getByText('Start here.')).toBeInTheDocument();
        expect(screen.getByRole('alert')).toHaveTextContent('could not be taken off');
    });

    it('takes back the words as the server tidied them, so a save says it saved and leaves nothing to save', async () => {
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [summary()], cap: 3 }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail()),
            [`PUT /api/custom-lists/${LIST}`]: () => json(summary({ name: 'Co-op games' })),
        });
        drawn();

        const name = await screen.findByLabelText('Name');
        await userEvent.clear(name);
        await userEvent.type(name, 'Co-op games ');
        await userEvent.click(screen.getByRole('button', { name: 'Save' }));

        expect(await screen.findByText('Saved.')).toBeInTheDocument();
        expect(name).toHaveValue('Co-op games');
        expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    });

    it('draws the list\'s name under the lists\' own title, the page\'s one first-level heading', async () => {
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [summary()], cap: 3 }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail()),
        });
        drawn();

        expect(await screen.findByRole('heading', { level: 2, name: 'Co-op' })).toBeInTheDocument();
        expect(screen.queryByRole('heading', { level: 1 })).not.toBeInTheDocument();
        expect(screen.getByRole('heading', { level: 3, name: 'About it' })).toBeInTheDocument();
    });

    it('says, where a list is made public, that nobody can see it while the profile is private, and offers the change', async () => {
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [summary({ visibility: 'public' })], cap: 3 }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail(summary({ visibility: 'public' }))),
        });
        drawn();

        expect(await screen.findByText('Nobody can see this until your profile is public.')).toBeInTheDocument();
        await userEvent.click(screen.getByRole('button', { name: 'Make my profile public' }));

        expect(auth.updateProfileVisibility).toHaveBeenCalledWith('public');
    });

    it('offers the link to a public list on a public profile', async () => {
        auth.user = { ...auth.user, profileVisibility: 'public' };
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [summary({ visibility: 'public' })], cap: 3 }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail(summary({ visibility: 'public' }))),
        });
        drawn();

        expect(await screen.findByRole('link', { name: 'See it as others do' }))
            .toHaveAttribute('href', `/list/${LIST}/co-op`);
        expect(screen.queryByText('Nobody can see this until your profile is public.')).not.toBeInTheDocument();
    });

    it('says a list that is not the reader\'s is not theirs, with nothing to try again', async () => {
        stubApi({ 'GET /api/custom-lists': () => json({ lists: [], cap: 3 }) });
        drawn();

        expect(await screen.findByText('There is no such list of yours')).toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    });

    it('offers a public curated list its page under a private profile, and asks nothing of the profile', async () => {
        const list = summary({ visibility: 'public', isCurated: true });
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [list], cap: null }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail(list)),
        });
        drawn();

        expect(await screen.findByRole('link', { name: 'See it as others do' })).toHaveAttribute('href', `/list/${LIST}/co-op`);
        expect(screen.queryByText('Nobody can see this until your profile is public.')).not.toBeInTheDocument();
    });

    it('tells a holder who is no admin why a curated list cannot be changed, and leaves them the two ways out of it', async () => {
        const list = summary({ visibility: 'public', isCurated: true });
        const api = stubApi({
            'GET /api/custom-lists': () => json({ lists: [list], cap: 3 }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail(list)),
            [`PUT /api/custom-lists/${LIST}`]: () => json({ ...list, visibility: 'private' }),
        });
        drawn();

        expect(await screen.findByText(/only an admin can change it/)).toBeInTheDocument();
        // What is on it, to look at and nothing more.
        expect(screen.getByRole('link', { name: 'Portal 2' })).toBeInTheDocument();
        for (const control of ['Move Portal 2', 'Take Portal 2 off the list', 'Change the note beside Portal 2', 'Save', 'Add a game']) {
            expect(screen.queryByRole('button', { name: control })).not.toBeInTheDocument();
        }
        expect(screen.getByRole('button', { name: 'Delete this list' })).toBeInTheDocument();

        await userEvent.click(screen.getByRole('radio', { name: /^Private/ }));

        expect(api.callsTo('PUT', `/api/custom-lists/${LIST}`)).toHaveLength(1);
        // Private now, and publishing it again is an admin's.
        await waitFor(() => expect(screen.getByRole('radio', { name: /^Public/ })).toBeDisabled());
    });

    it('leaves an admin every control on a curated list', async () => {
        auth.user = { ...auth.user, isAdmin: true };
        const list = summary({ isCurated: true });
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [list], cap: null }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail(list)),
        });
        drawn();

        expect(await screen.findByRole('button', { name: 'Move Portal 2' })).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Save' })).toBeInTheDocument();
        expect(screen.queryByText(/only an admin can change it/)).not.toBeInTheDocument();
    });

    it('shows the server\'s reason for a move refused, when the account stopped being an admin with the page open', async () => {
        auth.user = { ...auth.user, isAdmin: true };
        const list = summary({ isCurated: true });
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [list], cap: null }),
            [`GET /api/custom-lists/${LIST}`]: () => json(detail(list)),
            [`PATCH /api/custom-lists/${LIST}/positions`]: () => json({ title: 'No.', detail: 'Only an admin can change it.' }, 403),
        });
        drawn();

        // A press on one handle and then on another puts the first in the second's place.
        await userEvent.click(await screen.findByRole('button', { name: 'Move It Takes Two' }));
        await userEvent.click(screen.getByRole('button', { name: 'Move Portal 2' }));

        expect(await screen.findByText('Only an admin can change it.')).toBeInTheDocument();
    });
});
