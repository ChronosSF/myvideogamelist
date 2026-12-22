import { useState } from 'react';
import { Link } from 'react-router';
import type { CuratedListResult } from '@/hooks/useCuratedListsAdmin';
import { customListPath } from '@/lib/customListPath';
import { formatCountOf } from '@/lib/format';
import type { CuratedList } from '@/types/customList';

interface CuratedListRowProps {
    list: CuratedList;
    onSetHidden: (listId: string, hidden: boolean) => Promise<CuratedListResult>;
}

/**
 * One of the site's own lists on the admin page's card: its name, how it stands, whose account it sits under,
 * a link to its page while it has one, and the way to take it down or put it back.
 */
export function CuratedListRow({ list, onSetHidden }: CuratedListRowProps) {
    const [saving, setSaving] = useState(false);
    const [error, setError] = useState<string | null>(null);
    const shown = list.visibility === 'public' && !list.hidden;

    const toggle = async () => {
        setSaving(true);
        setError(null);
        const result = await onSetHidden(list.listId, !list.hidden);
        setSaving(false);
        if (!result.ok) setError(result.error);
    };

    return (
        <li>
            <div className="admin-row">
                <div>
                    <p className="admin-row-name" dir="auto">{list.name}</p>
                    <p className="admin-row-meta">
                        {list.hidden ? 'Hidden' : list.visibility === 'public' ? 'Public' : 'Private'}
                        {` · ${formatCountOf(list.games, 'game', 'games')} · under @${list.userName}`}
                        {shown && <>{' · '}<Link to={customListPath(list)} aria-label={`See ${list.name}’s page`}>See its page</Link></>}
                    </p>
                </div>
                <button
                    type="button"
                    className={list.hidden ? 'admin-btn' : 'admin-btn admin-btn-danger'}
                    onClick={() => void toggle()}
                    disabled={saving}
                    aria-label={list.hidden ? `Show ${list.name} again` : `Hide ${list.name}`}
                >
                    {saving ? 'Saving…' : list.hidden ? 'Show again' : 'Hide'}
                </button>
            </div>
            {error !== null && <p className="admin-error" role="alert">{error}</p>}
        </li>
    );
}
