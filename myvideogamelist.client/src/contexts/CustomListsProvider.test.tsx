import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
import { CustomListsProvider } from '@/contexts/CustomListsProvider';
import { useCustomLists } from '@/hooks/useCustomLists';
import { empty, expectSentThroughApiFetch, held, json, stubApi, tearDownApi } from '@/test/api';
import type { OwnList } from '@/types/customList';

const ALICE = { id: 'u1', email: 'alice@test.local' };
const BOB = { id: 'u2', email: 'bob@test.local' };

// One module-level object handed back on every call, never a fresh literal, as the tags' test keeps it:
// `user` is reassigned by the session test on purpose.
const auth = { user: ALICE as typeof ALICE | null, loading: false };
vi.mock('@/hooks/useAuth', () => ({ useAuth: () => auth }));

function list(overrides: Partial<OwnList> = {}): OwnList {
    return {
        listId: 'q9bdkhz2mx7c',
        name: 'Co-op',
        description: null,
        visibility: 'private',
        isRanked: false,
        createdAt: '2026-12-07T12:00:00Z',
        updatedAt: '2026-12-07T12:00:00Z',
        publishedAt: null,
        hidden: false,
        gameIds: [],
        isCurated: false,
        ...overrides,
    };
}

/** What the provider holds, drawn as text, and the one write a test presses. */
function Probe({ act: press }: { act?: (lists: ReturnType<typeof useCustomLists>) => void }) {
    const lists = useCustomLists();
    return (
        <div>
            <p data-testid="status">{lists.status}</p>
            <p data-testid="games">{lists.lists.map(l => `${l.name}:${l.gameIds.join(',')}`).join('|')}</p>
            <p data-testid="locked">{String(lists.isPending('q9bdkhz2mx7c', 7))}</p>
            <p data-testid="error">{lists.mutationError ?? ''}</p>
            <p data-testid="can-create">{String(lists.canCreate)}</p>
            <button type="button" onClick={() => press?.(lists)}>press</button>
        </div>
    );
}

afterEach(() => {
    tearDownApi();
    auth.user = ALICE;
});

describe('CustomListsProvider', () => {
    it('reads the account\'s lists, and offers a new one only while the account is under its cap', async () => {
        stubApi({ 'GET /api/custom-lists': () => json({ lists: [list(), list({ listId: 'x7cq9bdkhz2m', name: 'Two' })], cap: 2 }) });
        render(<CustomListsProvider><Probe /></CustomListsProvider>);

        await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('ready'));
        expect(screen.getByTestId('games')).toHaveTextContent('Co-op:|Two:');
        expect(screen.getByTestId('can-create')).toHaveTextContent('false');
    });

    it('puts a game on a list at once, under that game\'s lock, through apiFetch', async () => {
        const answer = held();
        const api = stubApi({
            'GET /api/custom-lists': () => json({ lists: [list()], cap: 3 }),
            'PUT /api/custom-lists/q9bdkhz2mx7c/games/7': () => answer.answer,
        });
        render(<CustomListsProvider><Probe act={lists => void lists.setGame('q9bdkhz2mx7c', 7, true)} /></CustomListsProvider>);
        await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('ready'));

        act(() => screen.getByRole('button', { name: 'press' }).click());

        expect(screen.getByTestId('games')).toHaveTextContent('Co-op:7');
        expect(screen.getByTestId('locked')).toHaveTextContent('true');
        expectSentThroughApiFetch(api.callsTo('PUT', '/api/custom-lists/q9bdkhz2mx7c/games/7')[0]);

        await act(async () => answer.release(json({ addedAt: '2026-12-07T12:00:00Z', position: null, note: null })));
        await waitFor(() => expect(screen.getByTestId('locked')).toHaveTextContent('false'));
        expect(screen.getByTestId('games')).toHaveTextContent('Co-op:7');
    });

    it('undoes a refused put for that one game, says why, and leaves another game saved meanwhile', async () => {
        const refused = held();
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [list({ gameIds: [1] })], cap: 3 }),
            'PUT /api/custom-lists/q9bdkhz2mx7c/games/7': () => refused.answer,
            'PUT /api/custom-lists/q9bdkhz2mx7c/games/8': () => json({ addedAt: '2026-12-07T12:00:00Z', position: null, note: null }),
        });
        render(<CustomListsProvider><Probe act={lists => {
            void lists.setGame('q9bdkhz2mx7c', 7, true);
            void lists.setGame('q9bdkhz2mx7c', 8, true);
        }} /></CustomListsProvider>);
        await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('ready'));

        act(() => screen.getByRole('button', { name: 'press' }).click());
        await waitFor(() => expect(screen.getByTestId('games')).toHaveTextContent('Co-op:1,7,8'));

        await act(async () => refused.release(json({
            title: 'One or more validation errors occurred.',
            errors: { gameId: ['This list holds 250 games, which is as many as a list can. Take one off to make room.'] },
        }, 400)));

        await waitFor(() => expect(screen.getByTestId('games')).toHaveTextContent('Co-op:1,8'));
        expect(screen.getByTestId('error')).toHaveTextContent('This list holds 250 games');
    });

    it('takes a game off a list it turned out not to be on as done', async () => {
        stubApi({
            'GET /api/custom-lists': () => json({ lists: [list({ gameIds: [7] })], cap: 3 }),
            'DELETE /api/custom-lists/q9bdkhz2mx7c/games/7': () => empty(404),
        });
        render(<CustomListsProvider><Probe act={lists => void lists.setGame('q9bdkhz2mx7c', 7, false)} /></CustomListsProvider>);
        await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('ready'));

        act(() => screen.getByRole('button', { name: 'press' }).click());

        await waitFor(() => expect(screen.getByTestId('locked')).toHaveTextContent('false'));
        expect(screen.getByTestId('games')).toHaveTextContent('Co-op:');
        expect(screen.getByTestId('error')).toBeEmptyDOMElement();
    });

    it('drops a write that lands after the account changed, and holds no lock for the next account', async () => {
        const late = held();
        stubApi({
            'GET /api/custom-lists': () => json(auth.user === ALICE
                ? { lists: [list()], cap: 3 }
                : { lists: [list({ listId: 'x7cq9bdkhz2m', name: 'Bobs' })], cap: 3 }),
            'PUT /api/custom-lists/q9bdkhz2mx7c/games/7': () => late.answer,
        });
        const { rerender } = render(<CustomListsProvider><Probe act={lists => void lists.setGame('q9bdkhz2mx7c', 7, true)} /></CustomListsProvider>);
        await waitFor(() => expect(screen.getByTestId('status')).toHaveTextContent('ready'));
        act(() => screen.getByRole('button', { name: 'press' }).click());

        auth.user = BOB;
        rerender(<CustomListsProvider><Probe /></CustomListsProvider>);
        await waitFor(() => expect(screen.getByTestId('games')).toHaveTextContent('Bobs:'));
        expect(screen.getByTestId('locked')).toHaveTextContent('false');

        await act(async () => late.release(empty(500)));

        expect(screen.getByTestId('games')).toHaveTextContent('Bobs:');
        expect(screen.getByTestId('games')).not.toHaveTextContent('Co-op');
        expect(screen.getByTestId('error')).toBeEmptyDOMElement();
    });
});
