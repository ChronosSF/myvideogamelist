import { useCallback, useMemo, useState } from 'react';
import { PermanentFetchError, useAccountResource } from '@/hooks/useAccountResource';
import { useCustomLists } from '@/hooks/useCustomLists';
import { apiFetch, bodyOf, messageIn } from '@/lib/api';
import { moveInHandOrder } from '@/lib/handOrderMove';
import type { GameDto } from '@/types/game';
import { type OwnListDetail, type OwnListItem, inListOrder } from '@/types/customList';

/** A note as the server stores it: on one line, trimmed, and null for nothing (`CustomListPolicy.NormaliseNote`). */
function normaliseNote(note: string): string | null {
    const line = note.normalize('NFC').trim().replace(/\s+/g, ' ');
    return line === '' ? null : line;
}

/** How a note's save ended. */
export type NoteResult = { ok: true } | { ok: false; error: string };

/**
 * One of the reader's own lists with its games, for its editor at `/lists/own/{listId}` (ADR 0117).
 *
 * The games are an account resource of their own, keyed on the list, so a second list or a second account
 * never renders under the first one's games (ADR 0022). A game put on or taken off goes through the lists
 * provider, which holds the lock and the summary the game page reads, and is shown here at once and undone
 * here, for that game alone, when it fails. A move is `moveInHandOrder`, the third caller after the backlog
 * and the favourites, under the same locks. A note is not optimistic: it is a form that may be refused.
 */
export function useOwnList(accountId: string | null, listId: string) {
    const lists = useCustomLists();

    const load = useCallback(async (signal: AbortSignal): Promise<OwnListDetail> => {
        const res = await fetch(`/api/custom-lists/${listId}`, { credentials: 'include', signal });
        // Not one of this account's, or deleted: asking again gives the same answer.
        if (res.status === 404) throw new PermanentFetchError('This list is not one of yours, or it has been deleted.');
        if (!res.ok) throw new Error(`The list could not be loaded (${res.status}).`);
        return (await res.json()) as OwnListDetail;
    }, [listId]);

    const resource = useAccountResource<OwnListDetail>(accountId, `custom-list:${listId}`, load);
    const { data, patch } = resource;

    // A move refused or not saved, in a field of its own, for the reason `useGameAxis` keeps one: it belongs
    // to the order, not to a game put on or taken off. Cleared when the list or the account changes.
    const identity = `${accountId}|${listId}`;
    const [order, setOrder] = useState<{ identity: string; error: string | null }>({ identity, error: null });
    if (order.identity !== identity) setOrder({ identity, error: null });
    const orderError = order.identity === identity ? order.error : null;

    const items = useMemo(() => (data === null ? [] : inListOrder(data.games)), [data]);

    const withItems = (apply: (games: OwnListItem[]) => OwnListItem[]) =>
        patch(detail => ({ ...detail, games: apply(detail.games) }));

    const addGame = async (game: GameDto) => {
        if (data === null || data.games.some(item => item.game.id === game.id)) return;

        withItems(games => [...games, { game, note: null, addedAt: new Date().toISOString(), position: null }]);
        const result = await lists.setGame(listId, game.id, true);

        if (result.ok && result.item !== null) {
            // The moment and the place the server kept, which for a game another tab put on first are its own.
            const { addedAt, position, note } = result.item;
            withItems(games => games.map(item => (item.game.id === game.id ? { ...item, addedAt, position, note } : item)));
        } else if (!result.ok) {
            withItems(games => games.filter(item => item.game.id !== game.id));
        }
    };

    const removeGame = async (gameId: number) => {
        const removed = data?.games.find(item => item.game.id === gameId);
        if (removed === undefined) return;

        withItems(games => games.filter(item => item.game.id !== gameId));
        const result = await lists.setGame(listId, gameId, false);

        // Membership and values back, never an index: the order is drawn from the position and the moment.
        if (!result.ok) withItems(games => (games.some(item => item.game.id === gameId) ? games : [...games, removed]));
    };

    const saveNote = async (gameId: number, note: string): Promise<NoteResult> => {
        const failed = 'The note could not be saved. Please try again.';
        try {
            const res = await apiFetch(`/api/custom-lists/${listId}/games/${gameId}/note`, {
                method: 'PUT',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ note }),
            });
            if (res.status === 404) return { ok: false, error: 'That game is no longer on this list.' };
            if (!res.ok) return { ok: false, error: messageIn(await bodyOf(res), failed) };
        } catch {
            return { ok: false, error: failed };
        }

        const stored = normaliseNote(note);
        withItems(games => games.map(item => (item.game.id === gameId ? { ...item, note: stored } : item)));
        return { ok: true };
    };

    const move = (gameId: number, afterGameId: number | null) =>
        moveInHandOrder({
            ordered: items.map(item => ({ id: item.game.id, position: item.position })),
            gameId,
            afterGameId,
            endpoint: `/api/custom-lists/${listId}/positions`,
            saving: id => lists.isPending(listId, id),
            lock: id => lists.lock(listId, id),
            unlock: id => lists.unlock(listId, id),
            show: positions => {
                const next = new Map(positions.map(p => [p.gameId, p.position]));
                withItems(games => games.map(item => (next.has(item.game.id) ? { ...item, position: next.get(item.game.id) ?? null } : item)));
            },
            fail: message => setOrder({ identity, error: message }),
            saved: () => setOrder({ identity, error: null }),
            failed: 'The new order could not be saved. Please try again.',
        });

    /** Puts a list's new words and visibility into what the editor holds, once the provider has saved them. */
    const setList = (list: OwnListDetail['list']) => patch(detail => ({ ...detail, list: { ...list, gameIds: detail.list.gameIds } }));

    return { ...resource, items, orderError, addGame, removeGame, saveNote, move, setList };
}
