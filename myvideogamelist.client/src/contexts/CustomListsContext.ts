import { createContext } from 'react';
import type { ListDetails, ListItemAdded, OwnList } from '@/types/customList';

/**
 * Where the reader's own lists stand. `idle` is nobody signed in; `failed` is a read that did not arrive,
 * which is not the same as having none — a panel offered over it would tick nothing and let a game be put
 * on a list it is already on.
 */
export type CustomListsStatus = 'idle' | 'loading' | 'ready' | 'failed';

/** How a write to a list's words or visibility ended: the list as it now stands, or the sentence to show. */
export type ListWriteResult = { ok: true; list: OwnList } | { ok: false; error: string; gone?: boolean };

/**
 * How putting a game on a list, or taking it off, ended. A game put on carries the moment and place the
 * server gave it; one taken off, nothing.
 */
export type GameOnListResult = { ok: true; item: ListItemAdded | null } | { ok: false; error: string };

/** What makes a new list: its name, and optionally its first game, put on in the same write. */
export interface NewList {
    name: string;
    description?: string | null;
    isRanked?: boolean;
    gameId?: number;
}

export interface CustomListsContextValue {
    /** The reader's lists, oldest first. Empty until they arrive, and for nobody signed in. */
    lists: OwnList[];
    /** How many lists the reader may have, or null for no cap (an admin's account). */
    cap: number | null;
    status: CustomListsStatus;
    /** The read's failure, apart from a write's, which leaves the lists as they were. */
    error: string | null;
    /** A game put on or taken off that did not save, already undone. Cleared by the next that does. */
    mutationError: string | null;
    reload: () => void;
    /** Whether the reader may make another list now: the lists are known and under the cap. */
    canCreate: boolean;
    listFor: (listId: string) => OwnList | undefined;
    /** True while this game has a write out on this list. */
    isPending: (listId: string, gameId: number) => boolean;
    /** Takes and releases the lock a write of one game on one list holds: the order's moves take it too. */
    lock: (listId: string, gameId: number) => void;
    unlock: (listId: string, gameId: number) => void;
    /** Makes a private list. Not optimistic: it has no id until the server gives it one. */
    createList: (input: NewList) => Promise<ListWriteResult>;
    /** Writes a list's name, description, ranking and visibility. */
    updateList: (listId: string, details: ListDetails) => Promise<ListWriteResult>;
    /** Deletes a list and every game on it. False when it did not happen. */
    deleteList: (listId: string) => Promise<boolean>;
    /**
     * Puts a game on a list, or takes it off, optimistically, under the game's lock on that list; a failure
     * is undone for that one game and said in `mutationError` as well as answered.
     */
    setGame: (listId: string, gameId: number, on: boolean) => Promise<GameOnListResult>;
}

export const CustomListsContext = createContext<CustomListsContextValue | null>(null);
