import { useReducer, useState, type ReactNode } from 'react';
import { useAuth } from '@/hooks/useAuth';
import { useAccountResource } from '@/hooks/useAccountResource';
import { apiFetch, bodyOf, messageIn } from '@/lib/api';
import type { ListDetails, ListItemAdded, OwnList, OwnLists } from '@/types/customList';
import {
    CustomListsContext,
    type CustomListsStatus,
    type GameOnListResult,
    type ListWriteResult,
    type NewList,
} from './CustomListsContext';

const NONE: OwnList[] = [];

/** Module-level, so it is the stable function `useAccountResource` asks for. */
async function loadLists(signal: AbortSignal): Promise<OwnLists> {
    const res = await fetch('/api/custom-lists', { credentials: 'include', signal });
    if (!res.ok) throw new Error(`Your lists could not be loaded (${res.status}).`);
    return (await res.json()) as OwnLists;
}

/** The sentence a refused write's body gives, or the fallback for one that gives none. */
async function refusal(res: Response, fallback: string): Promise<string> {
    return messageIn(await bodyOf(res), fallback);
}

const key = (listId: string, gameId: number) => `${listId}:${gameId}`;

/**
 * The account's writes in flight and the last one that failed, held in a reducer beside the account they
 * belong to, as `ListsProvider` holds its pending set (ADR 0022): every action is stamped with the account
 * it was raised under and dropped on a mismatch, and the state is cleared the moment the account changes,
 * so a game one account had in flight is never locked for the next.
 */
interface WritesState {
    account: string | null;
    locks: readonly string[];
    mutationError: string | null;
}

type WritesAction =
    | { type: 'reset'; account: string | null }
    | { type: 'lock' | 'unlock'; account: string; key: string }
    | { type: 'failed'; account: string; error: string }
    | { type: 'saved'; account: string };

function writesReducer(state: WritesState, action: WritesAction): WritesState {
    if (action.type === 'reset') return { account: action.account, locks: [], mutationError: null };
    if (action.account !== state.account) return state;

    switch (action.type) {
        case 'lock':
            return state.locks.includes(action.key) ? state : { ...state, locks: [...state.locks, action.key] };
        case 'unlock':
            return { ...state, locks: state.locks.filter(k => k !== action.key) };
        case 'failed':
            return { ...state, mutationError: action.error };
        case 'saved':
            return state.mutationError === null ? state : { ...state, mutationError: null };
    }
}

/** The lists with one game put on or taken off one of them, computed from what is held now. */
function withGame(data: OwnLists, listId: string, gameId: number, on: boolean): OwnLists {
    return {
        ...data,
        lists: data.lists.map(list => {
            if (list.listId !== listId) return list;
            const has = list.gameIds.includes(gameId);
            if (on === has) return list;
            return { ...list, gameIds: on ? [...list.gameIds, gameId] : list.gameIds.filter(id => id !== gameId) };
        }),
    };
}

/**
 * The signed-in reader's own lists (`specs/custom-lists.md` §8): their names and visibility, and which games
 * are on each, for the owner's pages and for the "Lists" control on every game page.
 *
 * Built on `useAccountResource`, the account guard ADR 0022 settled on written once, so the lists are held
 * with the account they belong to and every write's answer lands through its stamped `patch`. The locks and
 * the last failure are a reducer of their own, stamped the same way (`writesReducer`).
 *
 * A game put on or taken off is optimistic, under that game's lock on that list, and a failure is undone for
 * that game alone, computed from what is held when it lands. A list made, renamed, published or deleted is
 * not: it is answered in a moment by a form that has to show a refusal beside the field, as a tag is.
 */
export function CustomListsProvider({ children }: { children: ReactNode }) {
    const { user } = useAuth();
    const accountId = user?.id ?? null;
    const resource = useAccountResource<OwnLists>(accountId, 'custom-lists', loadLists);
    const { data, error, loading, reload, patch } = resource;

    const [writes, dispatch] = useReducer(writesReducer, accountId, account => ({ account, locks: [], mutationError: null }));
    if (writes.account !== accountId) dispatch({ type: 'reset', account: accountId });

    /*
     * A read already out when a write landed answers with what it found before the write and replaces what
     * is held, so the game just put on would vanish until the next load. The writes are counted, and a read
     * that ends with the count moved is followed by another, as `TagsProvider` does.
     */
    const [landedWrites, setLandedWrites] = useState(0);
    const [writesAtRead, setWritesAtRead] = useState<number | null>(null);
    if (loading && writesAtRead === null) setWritesAtRead(landedWrites);
    if (!loading && writesAtRead !== null) {
        setWritesAtRead(null);
        if (landedWrites !== writesAtRead) reload();
    }

    const landed = (apply: (current: OwnLists) => OwnLists) => {
        patch(apply);
        setLandedWrites(count => count + 1);
    };

    const lists = data?.lists ?? NONE;
    const cap = data?.cap ?? null;
    const status: CustomListsStatus = accountId === null
        ? 'idle'
        : data !== null ? 'ready' : error !== null ? 'failed' : 'loading';

    const upsert = (list: OwnList) => landed(current => ({
        ...current,
        lists: current.lists.some(l => l.listId === list.listId)
            ? current.lists.map(l => (l.listId === list.listId ? list : l))
            : [...current.lists, list],
    }));
    const drop = (listId: string) => landed(current => ({
        ...current,
        lists: current.lists.filter(l => l.listId !== listId),
    }));

    const createList = async (input: NewList): Promise<ListWriteResult> => {
        const failed = 'That list could not be made. Please try again.';
        try {
            const res = await apiFetch('/api/custom-lists', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                    name: input.name,
                    description: input.description ?? null,
                    isRanked: input.isRanked ?? false,
                    gameId: input.gameId ?? null,
                }),
            });
            if (!res.ok) return { ok: false, error: await refusal(res, failed) };

            const list = (await res.json()) as OwnList;
            upsert(list);
            return { ok: true, list };
        } catch {
            // Unreachable, or a body that was not the JSON it claimed to be.
            return { ok: false, error: failed };
        }
    };

    const updateList = async (listId: string, details: ListDetails): Promise<ListWriteResult> => {
        const failed = 'That could not be saved. Please try again.';
        try {
            const res = await apiFetch(`/api/custom-lists/${listId}`, {
                method: 'PUT',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(details),
            });
            if (res.status === 404) {
                // Deleted somewhere else since this was read. It is not coming back, so it goes.
                drop(listId);
                return { ok: false, error: 'That list no longer exists.', gone: true };
            }
            if (!res.ok) return { ok: false, error: await refusal(res, failed) };

            const list = (await res.json()) as OwnList;
            upsert(list);
            return { ok: true, list };
        } catch {
            return { ok: false, error: failed };
        }
    };

    const deleteList = async (listId: string): Promise<boolean> => {
        try {
            const res = await apiFetch(`/api/custom-lists/${listId}`, { method: 'DELETE' });
            // A 404 is a list already gone, which is what was asked.
            if (!res.ok && res.status !== 404) return false;
            drop(listId);
            return true;
        } catch {
            return false;
        }
    };

    const setGame = async (listId: string, gameId: number, on: boolean): Promise<GameOnListResult> => {
        const account = accountId;
        const lockKey = key(listId, gameId);
        if (account === null) return { ok: false, error: 'Sign in to keep lists.' };
        if (writes.locks.includes(lockKey)) return { ok: false, error: 'That game is still being saved on this list.' };

        dispatch({ type: 'lock', account, key: lockKey });
        patch(current => withGame(current, listId, gameId, on));

        const failed = on ? 'That game could not be put on the list. Please try again.' : 'That game could not be taken off the list. Please try again.';
        let result: GameOnListResult;
        try {
            const res = await apiFetch(`/api/custom-lists/${listId}/games/${gameId}`, { method: on ? 'PUT' : 'DELETE' });

            if (res.ok || (!on && res.status === 404)) {
                // Taken off a list it was not on is off it, which is what was asked.
                const item = on ? (await res.json()) as ListItemAdded : null;
                result = { ok: true, item };
            } else if (on && res.status === 404) {
                // The list went in another tab: it is not coming back.
                drop(listId);
                result = { ok: false, error: 'That list no longer exists.' };
            } else {
                result = { ok: false, error: await refusal(res, failed) };
            }
        } catch {
            result = { ok: false, error: failed };
        }

        if (result.ok) {
            setLandedWrites(count => count + 1);
            dispatch({ type: 'saved', account });
        } else {
            // This one game on this one list, from what is held now: another game's write that saved
            // meanwhile stays saved.
            patch(current => withGame(current, listId, gameId, !on));
            dispatch({ type: 'failed', account, error: result.error });
        }
        dispatch({ type: 'unlock', account, key: lockKey });
        return result;
    };

    return (
        <CustomListsContext.Provider value={{
            lists,
            cap,
            status,
            error,
            mutationError: writes.mutationError,
            reload,
            canCreate: status === 'ready' && (cap === null || lists.length < cap),
            listFor: listId => lists.find(list => list.listId === listId),
            isPending: (listId, gameId) => writes.locks.includes(key(listId, gameId)),
            lock: (listId, gameId) => {
                if (accountId !== null) dispatch({ type: 'lock', account: accountId, key: key(listId, gameId) });
            },
            unlock: (listId, gameId) => {
                if (accountId !== null) dispatch({ type: 'unlock', account: accountId, key: key(listId, gameId) });
            },
            createList,
            updateList,
            deleteList,
            setGame,
        }}>
            {children}
        </CustomListsContext.Provider>
    );
}
