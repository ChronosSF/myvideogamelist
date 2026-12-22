import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { CuratedListCard } from '@/components/CuratedListCard';
import { CustomListsContext, type CustomListsContextValue } from '@/contexts/CustomListsContext';
import { useCuratedListsAdmin } from '@/hooks/useCuratedListsAdmin';
import { empty, expectSentThroughApiFetch, json, stubApi, tearDownApi } from '@/test/api';
import type { CuratedList } from '@/types/customList';

const BLOCK = 'name: Short games\nranked: no\n7';

const LISTS = '/api/admin/curated-lists';

const reload = vi.fn();

/** The card with its own hook behind it, as the page draws it, for one admin holding the first list. */
function Card() {
    return <CuratedListCard curated={useCuratedListsAdmin('admin-1')} />;
}

function drawn() {
    const mine = { reload, listFor: (id: string) => (id === 'q9bdkhz2mx7c' ? {} : undefined) };
    render(
        <CustomListsContext.Provider value={mine as unknown as CustomListsContextValue}>
            <MemoryRouter><Card /></MemoryRouter>
        </CustomListsContext.Provider>,
    );
    return screen.getByRole('textbox', { name: 'The list’s block' });
}

async function make(box: HTMLElement) {
    await userEvent.click(box);
    await userEvent.paste(BLOCK);
    await userEvent.click(screen.getByRole('button', { name: 'Make the list' }));
}

afterEach(() => {
    tearDownApi();
    reload.mockClear();
});

describe('CuratedListCard', () => {
    it('sends the block as it was pasted, links to the new list\'s editor and empties the box', async () => {
        const api = stubApi({
            [`GET ${LISTS}`]: () => json([]),
            [`POST ${LISTS}`]: () => json({ listId: 'q9bdkhz2mx7c', name: 'Short games', gameIds: [7] }, 201),
        });
        const box = drawn();
        await screen.findByText('None yet. One made above shows here.');

        await make(box);

        expect(await screen.findByRole('link', { name: 'Look it over and publish it' })).toHaveAttribute('href', '/lists/own/q9bdkhz2mx7c');
        expect(screen.getByRole('status')).toHaveTextContent('Made “Short games”, private, with 1 game.');
        expect(box).toHaveValue('');
        const [sent] = api.callsTo('POST', LISTS);
        expectSentThroughApiFetch(sent);
        // The lists' own provider holds what it read before this one was made.
        expect(reload).toHaveBeenCalledOnce();
        // And the card's own list is read again, with the new one on it.
        await waitFor(() => expect(api.callsTo('GET', LISTS)).toHaveLength(2));
    });

    it('lists every problem of a refused block, and keeps the block to be mended', async () => {
        stubApi({
            [`GET ${LISTS}`]: () => json([]),
            [`POST ${LISTS}`]: () => json({
                title: 'One or more validation errors occurred.',
                errors: { block: ['Line 3: IGDB has no game with the id 7.', 'Line 4: This is not a game.'] },
            }, 400),
        });
        const box = drawn();

        await make(box);

        const problems = within(await screen.findByRole('alert')).getAllByRole('listitem');
        expect(problems.map(p => p.textContent)).toEqual(['Line 3: IGDB has no game with the id 7.', 'Line 4: This is not a game.']);
        expect(box).toHaveValue(BLOCK);
        expect(box).toBeInvalid();
        expect(reload).not.toHaveBeenCalled();
    });

    it('does not say nothing was made when no answer came', async () => {
        stubApi({ [`GET ${LISTS}`]: () => json([]), [`POST ${LISTS}`]: () => { throw new TypeError('Failed to fetch'); } });
        const box = drawn();

        await make(box);

        expect(await screen.findByRole('alert')).toHaveTextContent('Look in your own lists before trying again.');
        expect(box).toHaveValue(BLOCK);
    });

    const listed = (overrides: Partial<CuratedList> = {}): CuratedList => ({
        listId: 'q9bdkhz2mx7c', name: 'Short games', visibility: 'public', hidden: false, games: 3, userName: 'alex', ...overrides,
    });

    it('names every list and whose account it is under, linked to its page only while it has one', async () => {
        stubApi({
            [`GET ${LISTS}`]: () => json([
                listed(),
                listed({ listId: 'x7cq9bdkhz2m', name: 'Long games', visibility: 'private', games: 1, userName: 'former' }),
                listed({ listId: 'hz2mx7cq9bdk', name: 'Odd games', hidden: true }),
            ]),
        });
        drawn();

        const rows = within(await screen.findByRole('list', { name: 'Curated lists' })).getAllByRole('listitem');
        expect(within(rows[0]).getByRole('link', { name: 'See Short games’s page' })).toHaveAttribute('href', '/list/q9bdkhz2mx7c/short-games');
        expect(rows[1]).toHaveTextContent('Private · 1 game · under @former');
        expect(rows[2]).toHaveTextContent('Hidden · 3 games');
        expect(within(rows[1]).queryByRole('link')).not.toBeInTheDocument();
        expect(within(rows[2]).queryByRole('link')).not.toBeInTheDocument();
    });

    it('hides a list and shows it again, once the server has, and reads the admin\'s own lists again for one of theirs', async () => {
        const path = '/api/admin/moderation/lists/q9bdkhz2mx7c/hidden';
        const api = stubApi({
            [`GET ${LISTS}`]: () => json([listed()]),
            [`PUT ${path}`]: () => empty(),
            [`DELETE ${path}`]: () => empty(),
        });
        drawn();

        await userEvent.click(await screen.findByRole('button', { name: 'Hide Short games' }));
        const show = await screen.findByRole('button', { name: 'Show Short games again' });
        expectSentThroughApiFetch(api.callsTo('PUT', path)[0]);
        expect(reload).toHaveBeenCalledOnce();

        await userEvent.click(show);
        expect(await screen.findByRole('link', { name: 'See Short games’s page' })).toBeInTheDocument();
        expect(api.callsTo('DELETE', path)).toHaveLength(1);
    });

    it('leaves a list as it was and says so when a hide fails', async () => {
        stubApi({
            [`GET ${LISTS}`]: () => json([listed()]),
            'PUT /api/admin/moderation/lists/q9bdkhz2mx7c/hidden': () => empty(500),
        });
        drawn();

        await userEvent.click(await screen.findByRole('button', { name: 'Hide Short games' }));

        expect(await screen.findByRole('alert')).toHaveTextContent('Nothing was changed.');
        expect(screen.getByRole('button', { name: 'Hide Short games' })).toBeEnabled();
    });

    it('keeps the box usable when the lists could not be read', async () => {
        stubApi({ [`GET ${LISTS}`]: () => empty(500) });
        const box = drawn();

        expect(await screen.findByText('The curated lists could not be loaded.')).toBeInTheDocument();
        expect(box).toBeEnabled();
    });
});
