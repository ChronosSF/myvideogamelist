import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { CuratedListCard } from '@/components/CuratedListCard';
import { CustomListsContext, type CustomListsContextValue } from '@/contexts/CustomListsContext';
import { expectSentThroughApiFetch, json, stubApi, tearDownApi } from '@/test/api';

const PATH = '/api/admin/curated-lists';
const BLOCK = 'name: Short games\nranked: no\n7';

const reload = vi.fn();

function drawn() {
    render(
        <CustomListsContext.Provider value={{ reload } as unknown as CustomListsContextValue}>
            <MemoryRouter><CuratedListCard /></MemoryRouter>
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
        const api = stubApi({ [`POST ${PATH}`]: () => json({ listId: 'q9bdkhz2mx7c', name: 'Short games', gameIds: [7] }, 201) });
        const box = drawn();

        await make(box);

        expect(await screen.findByRole('link', { name: 'Look it over and publish it' })).toHaveAttribute('href', '/lists/own/q9bdkhz2mx7c');
        expect(screen.getByRole('status')).toHaveTextContent('Made “Short games”, private, with 1 game.');
        expect(box).toHaveValue('');
        const [sent] = api.callsTo('POST', PATH);
        expectSentThroughApiFetch(sent);
        // The lists' own provider holds what it read before this one was made.
        expect(reload).toHaveBeenCalledOnce();
    });

    it('lists every problem of a refused block, and keeps the block to be mended', async () => {
        stubApi({
            [`POST ${PATH}`]: () => json({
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
        stubApi({ [`POST ${PATH}`]: () => { throw new TypeError('Failed to fetch'); } });
        const box = drawn();

        await make(box);

        expect(await screen.findByRole('alert')).toHaveTextContent('Look in your own lists before trying again.');
        expect(box).toHaveValue(BLOCK);
    });
});
