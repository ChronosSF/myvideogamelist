import { useId, useState, type FormEvent } from 'react';
import { Link, useNavigate } from 'react-router';
import { EmptyState } from '@/components/EmptyState';
import { ErrorState } from '@/components/ErrorState';
import { LoadingState } from '@/components/LoadingState';
import { SkeletonLine } from '@/components/SkeletonLine';
import { useAuth } from '@/hooks/useAuth';
import { useCustomLists } from '@/hooks/useCustomLists';
import { customListPath, ownListPath } from '@/lib/customListPath';
import { formatCountOf } from '@/lib/format';
import { PRIVATE_NO_STORE } from '@/lib/cache';
import { NOINDEX } from '@/lib/seo';
import { CURATED_BY, LIST_NAME_MAX, type OwnList } from '@/types/customList';

/** A heroicon's path: a padlock, for a page that needs somebody signed in. */
const LOCK_ICON = 'M12 15v2m-6 4h12a2 2 0 002-2v-6a2 2 0 00-2-2H6a2 2 0 00-2 2v6a2 2 0 002 2zm10-10V7a4 4 0 00-8 0v4h8z';

/** A heroicon's path: a list of lines, for no list yet. */
const LIST_ICON = 'M4 6h16M4 12h16M4 18h10';

export function headers() {
    return { 'Cache-Control': PRIVATE_NO_STORE };
}

export function meta() {
    return [
        { title: 'Your own lists - MyVideoGameList' },
        { name: 'description', content: 'Lists of games you make yourself, in your own order, with a note beside each.' },
        NOINDEX,
    ];
}

/** Who can see a list, in a word or two, as its row says it. */
function visibilityWords(list: OwnList, profilePublic: boolean): string {
    // One of the site's own lists is shown whatever its owner's profile is (spec §13).
    if (list.hidden) return 'Hidden by an admin';
    if (list.visibility === 'private') return 'Private';
    return profilePublic || list.isCurated ? 'Public' : 'Public, once your profile is';
}

/** The form that makes a list, at the foot of the page or as the empty page's one action. */
function NewListForm() {
    const { createList } = useCustomLists();
    const navigate = useNavigate();
    const [name, setName] = useState('');
    const [making, setMaking] = useState(false);
    const [error, setError] = useState<string | null>(null);
    const nameId = useId();

    const make = async (event: FormEvent) => {
        event.preventDefault();
        if (making) return;
        setMaking(true);
        setError(null);
        const result = await createList({ name });
        setMaking(false);
        if (result.ok) navigate(ownListPath(result.list.listId));
        else setError(result.error);
    };

    return (
        <form onSubmit={event => void make(event)} className="max-w-xl">
            <label htmlFor={nameId} className="block type-kicker text-fg-faint mb-2">A new list</label>
            <div className="flex gap-2">
                <input
                    id={nameId}
                    value={name}
                    onChange={event => setName(event.target.value)}
                    maxLength={LIST_NAME_MAX}
                    required
                    placeholder="Co-op games worth finishing together"
                    aria-invalid={error !== null}
                    aria-describedby={error !== null ? `${nameId}-error` : undefined}
                    className="min-w-0 flex-1 px-3 py-2 bg-page border border-line-strong rounded text-base sm:text-sm text-fg placeholder-fg-muted focus:outline-hidden focus:ring-2 focus:ring-focus"
                />
                <button type="submit" disabled={making} className="btn-primary px-4 py-2 text-sm disabled:opacity-60">
                    {making ? 'Making…' : 'Make it'}
                </button>
            </div>
            {error !== null && <p id={`${nameId}-error`} className="mt-2 text-sm text-danger-300" role="alert">{error}</p>}
            <p className="mt-2 text-xs text-fg-muted">It starts private. You can publish it once it holds what you mean it to.</p>
        </form>
    );
}

/**
 * `/lists/own`: the reader's own lists, and the way to make another (`specs/custom-lists.md` §7). Read in the
 * browser, signed in; nothing here is kept anywhere but the reader's own provider.
 */
export function OwnListsPage() {
    const { user, loading: authLoading } = useAuth();
    const { lists, cap, status, error, reload, canCreate } = useCustomLists();
    const signedOut = !authLoading && user === null;
    const profilePublic = user?.profileVisibility === 'public';

    return (
        <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-8">
            {signedOut && <EmptyState icon={LOCK_ICON} message="Sign in to keep lists of your own." />}

            {(authLoading || status === 'loading') && (
                <LoadingState label="Loading your lists…">
                    <ul className="divide-y divide-line border-y border-line">
                        {[0, 1].map(row => (
                            <li key={row} className="py-4 text-base">
                                <SkeletonLine width="w-64" />
                                <span className="block text-sm"><SkeletonLine width="w-40" /></span>
                            </li>
                        ))}
                    </ul>
                </LoadingState>
            )}

            {status === 'failed' && (
                <ErrorState title="Your lists could not be loaded" onRetry={reload}>{error}</ErrorState>
            )}

            {status === 'ready' && lists.length === 0 && (
                <EmptyState
                    icon={LIST_ICON}
                    message="You have no lists of your own yet."
                    detail="A list holds games in the order you choose, ranked if you like, with a sentence beside each. Make one here, or from any game's page."
                >
                    <div className="mt-6 flex justify-center text-left"><NewListForm /></div>
                </EmptyState>
            )}

            {status === 'ready' && lists.length > 0 && (
                <>
                    <ul className="divide-y divide-line border-y border-line">
                        {lists.map(list => (
                            <li key={list.listId} className="py-4 flex flex-wrap items-baseline gap-x-4 gap-y-1">
                                <Link to={ownListPath(list.listId)} className="type-title text-lg text-fg-strong hover:underline-quiet">
                                    {list.name}
                                </Link>
                                <span className="type-meta text-sm text-fg-faint">
                                    {formatCountOf(list.gameIds.length, 'game', 'games')}
                                    {' · '}
                                    {visibilityWords(list, profilePublic)}
                                    {list.isRanked && ' · Ranked'}
                                    {list.isCurated && ` · ${CURATED_BY}`}
                                </span>
                                {list.visibility === 'public' && !list.hidden && (profilePublic || list.isCurated) && (
                                    <Link to={customListPath(list)} className="text-link text-sm">See it as others do</Link>
                                )}
                            </li>
                        ))}
                    </ul>

                    <div className="mt-10">
                        {canCreate ? (
                            <NewListForm />
                        ) : (
                            <p className="text-sm text-fg-muted">
                                You have {cap} lists, which is as many as an account can hold. Delete one to make room for another.
                            </p>
                        )}
                    </div>
                </>
            )}
        </div>
    );
}

export default OwnListsPage;
