import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { GameListsControl } from '@/components/GameListsControl';
import { CustomListsContext, type CustomListsContextValue } from '@/contexts/CustomListsContext';
import type { OwnList } from '@/types/customList';

function list(listId: string, name: string, gameIds: number[] = [], visibility: OwnList['visibility'] = 'private'): OwnList {
    return {
        listId, name, description: null, visibility, isRanked: false, createdAt: '2026-12-07T12:00:00Z',
        updatedAt: '2026-12-07T12:00:00Z', publishedAt: null, hidden: false, isCurated: false, gameIds,
    };
}

function lists(overrides: Partial<CustomListsContextValue> = {}): CustomListsContextValue {
    return {
        lists: [], cap: 3, status: 'ready', error: null, mutationError: null, reload: vi.fn(), canCreate: true,
        listFor: () => undefined, isPending: () => false, lock: vi.fn(), unlock: vi.fn(),
        createList: vi.fn(async () => ({ ok: true as const, list: list('x7cq9bdkhz2m', 'New') })),
        updateList: vi.fn(), deleteList: vi.fn(), setGame: vi.fn(async () => ({ ok: true as const, item: null })),
        ...overrides,
    };
}

function draw(value: CustomListsContextValue | null, props: Partial<Parameters<typeof GameListsControl>[0]> = {}) {
    const onSignIn = vi.fn();
    render(
        <MemoryRouter>
            <CustomListsContext.Provider value={value}>
                <GameListsControl gameId={7} gameTitle="Portal 2" authLoading={false} signedOut={false} onSignIn={onSignIn} {...props} />
            </CustomListsContext.Provider>
        </MemoryRouter>,
    );
    return { onSignIn };
}

describe('GameListsControl', () => {
    it('is drawn and inert before auth answers, so the row is the same in the server\'s render', () => {
        draw(null, { authLoading: true });

        expect(screen.getByRole('button', { name: 'Put on a list of your own' })).toBeDisabled();
    });

    it('asks a signed-out reader to sign in, and opens nothing', async () => {
        const { onSignIn } = draw(lists(), { signedOut: true });

        await userEvent.click(screen.getByRole('button', { name: 'Put on a list of your own' }));

        expect(onSignIn).toHaveBeenCalledTimes(1);
        expect(screen.queryByRole('group', { name: 'Lists of your own' })).not.toBeInTheDocument();
    });

    it('ticks the lists the game is on, and puts it on another or takes it off with a press', async () => {
        const value = lists({ lists: [list('q9bdkhz2mx7c', 'Co-op', [7], 'public'), list('x7cq9bdkhz2m', 'Long evenings')] });
        draw(value);

        await userEvent.click(screen.getByRole('button', { name: 'On one list of your own' }));
        const panel = screen.getByRole('group', { name: 'Lists of your own' });
        expect(panel).toBeInTheDocument();
        expect(screen.getByRole('checkbox', { name: /Co-op/ })).toBeChecked();
        expect(screen.getByRole('checkbox', { name: /Long evenings/ })).not.toBeChecked();

        await userEvent.click(screen.getByRole('checkbox', { name: /Long evenings/ }));
        expect(value.setGame).toHaveBeenCalledWith('x7cq9bdkhz2m', 7, true);

        await userEvent.click(screen.getByRole('checkbox', { name: /Co-op/ }));
        expect(value.setGame).toHaveBeenCalledWith('q9bdkhz2mx7c', 7, false);
    });

    it('makes a new list with this game on it in one write', async () => {
        const value = lists();
        draw(value);

        await userEvent.click(screen.getByRole('button', { name: 'Put on a list of your own' }));
        await userEvent.click(screen.getByRole('button', { name: 'New list' }));
        await userEvent.type(screen.getByLabelText('A new list, with Portal 2 on it'), 'Co-op{Enter}');

        expect(value.createList).toHaveBeenCalledWith({ name: 'Co-op', gameId: 7 });
    });

    it('says the cap rather than offering a fourth list', async () => {
        draw(lists({ canCreate: false, lists: [list('a', 'One'), list('b', 'Two'), list('c', 'Three')] }));

        await userEvent.click(screen.getByRole('button', { name: 'Put on a list of your own' }));

        expect(screen.queryByRole('button', { name: 'New list' })).not.toBeInTheDocument();
        expect(screen.getByText('You have 3 lists, as many as an account can hold.')).toBeInTheDocument();
    });

    it('says a list an admin hid is hidden, not public', async () => {
        draw(lists({ lists: [{ ...list('q9bdkhz2mx7c', 'Co-op', [], 'public'), hidden: true }] }));

        await userEvent.click(screen.getByRole('button', { name: 'Put on a list of your own' }));

        expect(screen.getByRole('checkbox', { name: /Co-op/ }).closest('label')).toHaveTextContent('Hidden');
    });

    it('stays open as the page scrolls or resizes under it, as a phone does when its field takes the focus', async () => {
        draw(lists());

        await userEvent.click(screen.getByRole('button', { name: 'Put on a list of your own' }));
        await userEvent.click(screen.getByRole('button', { name: 'New list' }));
        fireEvent.scroll(window);
        fireEvent(window, new Event('resize'));

        expect(screen.getByLabelText('A new list, with Portal 2 on it')).toHaveFocus();
    });

    it('closes on Escape and gives the focus back to its button', async () => {
        draw(lists());

        const button = screen.getByRole('button', { name: 'Put on a list of your own' });
        await userEvent.click(button);
        await userEvent.keyboard('{Escape}');

        expect(screen.queryByRole('group', { name: 'Lists of your own' })).not.toBeInTheDocument();
        expect(button).toHaveFocus();
    });
});
