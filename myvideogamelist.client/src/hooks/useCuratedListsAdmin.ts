import { useCallback } from 'react';
import { PermanentFetchError, useAccountResource } from '@/hooks/useAccountResource';
import { apiFetch, bodyOf, messageIn } from '@/lib/api';
import type { CuratedList } from '@/types/customList';

/** A hide or a show: done, or the sentence that says why not. */
export type CuratedListResult = { ok: true } | { ok: false; error: string };

/**
 * The site's own lists for the admin page's card, whichever account each sits under, and the hide and show of
 * one (`specs/custom-lists.md` §13.2, ADR 0118).
 *
 * Account-scoped, as the page's other data is: whose account a curated list is under is an admin's to read
 * and nobody else's. The hide is the moderation card's own endpoint, which asks for no report of a curated
 * list. Not optimistic: a list that looked taken down and was not is the mistake this must not make.
 */
export function useCuratedListsAdmin(accountId: string | null) {
    const load = useCallback(async (signal: AbortSignal): Promise<CuratedList[]> => {
        const response = await apiFetch('/api/admin/curated-lists', { signal });
        // Not something retrying fixes: the account is not, or is no longer, an admin.
        if (response.status === 403) throw new PermanentFetchError('Only an admin can use this page.');
        if (!response.ok) throw new Error(`The curated lists could not be loaded (${response.status}).`);
        return (await response.json()) as CuratedList[];
    }, []);

    const resource = useAccountResource<CuratedList[]>(accountId, 'curated-lists', load);
    const { patch, reload } = resource;

    const setHidden = useCallback(async (listId: string, hidden: boolean): Promise<CuratedListResult> => {
        let response: Response;
        try {
            response = await apiFetch(`/api/admin/moderation/lists/${listId}/hidden`, { method: hidden ? 'PUT' : 'DELETE' });
        } catch {
            return { ok: false, error: 'The server could not be reached. Nothing was changed.' };
        }

        if (response.ok) {
            patch(lists => lists.map(list => (list.listId === listId ? { ...list, hidden } : list)));
            return { ok: true };
        }
        if (response.status === 404) {
            // Deleted by its holder, or shown again in another tab: what is on screen is out of date either way.
            reload();
            return { ok: false, error: 'That list was deleted or changed since this was read. Here is how it stands now.' };
        }
        if (response.status === 403) return { ok: false, error: 'Only an admin can do this.' };
        return { ok: false, error: messageIn(await bodyOf(response), `That did not work (${response.status}). Nothing was changed.`) };
    }, [patch, reload]);

    return { ...resource, setHidden };
}

export type UseCuratedListsAdminResult = ReturnType<typeof useCuratedListsAdmin>;
