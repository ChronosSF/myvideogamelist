import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router';
import { EmptyState } from '@/components/EmptyState';
import { ErrorState } from '@/components/ErrorState';
import { GameSearchPicker } from '@/components/GameSearchPicker';
import { ListDetailsForm } from '@/components/ListDetailsForm';
import { ListEditorSection } from '@/components/ListEditorSection';
import { ListVisibilityCard } from '@/components/ListVisibilityCard';
import { LoadingState } from '@/components/LoadingState';
import { OwnListGameRow } from '@/components/OwnListGameRow';
import { ReadOnlyListGames } from '@/components/ReadOnlyListGames';
import { ReorderAnnouncer } from '@/components/ReorderAnnouncer';
import { SkeletonLine } from '@/components/SkeletonLine';
import { useAuth } from '@/hooks/useAuth';
import type { ListWriteResult } from '@/contexts/CustomListsContext';
import { useCustomLists } from '@/hooks/useCustomLists';
import { useOwnList } from '@/hooks/useOwnList';
import { useReorder } from '@/hooks/useReorder';
import { PRIVATE_NO_STORE } from '@/lib/cache';
import { formatCountOf } from '@/lib/format';
import { NOINDEX } from '@/lib/seo';
import { CURATED_BY, type CustomListVisibility, type ListDetails, MAX_GAMES_PER_LIST, type OwnList } from '@/types/customList';

/** A heroicon's path: a padlock, for a page that needs somebody signed in. */
const LOCK_ICON = 'M12 15v2m-6 4h12a2 2 0 002-2v-6a2 2 0 00-2-2H6a2 2 0 00-2 2v6a2 2 0 002 2zm10-10V7a4 4 0 00-8 0v4h8z';

/** A heroicon's path: a list of lines, for a list with nothing on it. */
const LIST_ICON = 'M4 6h16M4 12h16M4 18h10';

export function headers() {
    return { 'Cache-Control': PRIVATE_NO_STORE };
}

export function meta() {
    return [
        { title: 'Your list - MyVideoGameList' },
        NOINDEX,
    ];
}

/**
 * `/lists/own/{listId}`: the owner's editor for one list (`specs/custom-lists.md` §5 to §8, ADR 0117). Read
 * in the browser, signed in, and kept nowhere: the published page, which is kept at the edge, renders
 * anonymously at its own address, `/list/{listId}`, and cannot be the editor.
 */
export function OwnListPage() {
    const { listId = '' } = useParams();
    const { user, loading: authLoading } = useAuth();
    const lists = useCustomLists();
    const navigate = useNavigate();
    const own = useOwnList(user?.id ?? null, listId);
    const { data, loading, error, errorIsPermanent, reload, items } = own;
    const [searching, setSearching] = useState(false);
    const [confirmingDelete, setConfirmingDelete] = useState(false);
    const [deleteError, setDeleteError] = useState<string | null>(null);

    const signedOut = !authLoading && user === null;
    // The provider's copy where it has one: it is what the game page's control and a write in another part of
    // this page change, games put on and taken off included. The editor's own is the fallback until it lands.
    const list: OwnList | null = data === null ? null : lists.listFor(listId) ?? data.list;

    // One of the site's own lists is written only by an admin (spec §13.1). The server refuses the rest; this is
    // where they are told so, before they have typed anything.
    const locked = list !== null && list.isCurated && user !== null && !user.isAdmin;

    const byId = new Map(items.map(item => [item.game.id, item]));
    const reorder = useReorder({
        ids: items.map(item => item.game.id),
        nameOf: id => byId.get(id)?.game.title ?? 'This game',
        onMove: (id, afterId) => own.move(id, afterId),
        canMove: id => !lists.isPending(listId, id),
        disabled: items.length < 2,
    });
    const shown = reorder.order.flatMap(id => byId.get(id) ?? []);

    /**
     * Saves the list's words and visibility together, through the provider, and keeps the editor's copy in step.
     * Resolves with the list as the server saved it, its words tidied, which the details form takes back.
     */
    const save = async (details: ListDetails): Promise<ListWriteResult> => {
        const result = await lists.updateList(listId, details);
        if (result.ok) own.setList(result.list);
        else if (result.gone) reload();
        return result;
    };

    const changeVisibility = async (visibility: CustomListVisibility) => {
        if (list === null) return null;
        const result = await save({ name: list.name, description: list.description, isRanked: list.isRanked, visibility });
        return result.ok ? null : result.error;
    };

    const remove = async () => {
        setDeleteError(null);
        if (await lists.deleteList(listId)) navigate('/lists/own');
        else setDeleteError('The list could not be deleted. Please try again.');
    };

    if (signedOut) {
        return (
            <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-8">
                <EmptyState icon={LOCK_ICON} message="Sign in to edit your lists." />
            </div>
        );
    }

    return (
        <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8 py-8">
            <p className="mb-4 text-sm"><Link to="/lists/own" className="text-link">All your lists</Link></p>

            {(authLoading || (loading && data === null)) && (
                <LoadingState label="Loading your list…">
                    <div className="type-display text-3xl"><SkeletonLine width="w-72" /></div>
                    <div className="mt-6 text-base"><SkeletonLine width="w-full max-w-2xl" /></div>
                    <div className="mt-2 text-base"><SkeletonLine width="w-2/3 max-w-xl" /></div>
                </LoadingState>
            )}

            {!loading && error !== null && (
                <ErrorState
                    title={errorIsPermanent ? 'There is no such list of yours' : 'This list could not be loaded'}
                    onRetry={errorIsPermanent ? undefined : reload}
                >
                    {error}
                </ErrorState>
            )}

            {list !== null && data !== null && (
                <>
                    {/* Under the lists' own title, the layout's one h1. */}
                    <h2 className="type-display text-3xl sm:text-4xl text-fg-strong text-balance">{list.name}</h2>
                    <p className="mt-2 type-meta text-sm text-fg-faint">
                        {formatCountOf(list.gameIds.length, 'game', 'games')}
                        {list.isRanked && ' · Ranked'}
                        {list.isCurated && ` · ${CURATED_BY}`}
                    </p>

                    {locked && (
                        <p className="mt-6 max-w-2xl text-sm text-fg-soft border-l-2 border-primary-500 pl-3">
                            This is one of the site’s own lists, so only an admin can change it. You can still make it private or delete it.
                        </p>
                    )}

                    {!locked && (
                        <ListEditorSection title="About it">
                            {/* Keyed on the list, so another list's editor starts from its own words; a save here
                                keeps the form, and its "Saved.", where it is. */}
                            <ListDetailsForm key={list.listId} list={list} onSave={save} />
                        </ListEditorSection>
                    )}

                    <ListEditorSection title="Publishing">
                        <ListVisibilityCard list={list} locked={locked} onChange={changeVisibility} />
                    </ListEditorSection>

                    <ListEditorSection title="Its games">
                        {locked ? <ReadOnlyListGames items={items} /> : (
                            <>
                                {list.gameIds.length < MAX_GAMES_PER_LIST ? (
                                    <GameSearchPicker
                                        name={`Add a game to ${list.name}`}
                                        label="Add a game"
                                        verb="Add"
                                        keepsOpen
                                        open={searching}
                                        onOpenChange={setSearching}
                                        isChosen={game => list.gameIds.includes(game.id)}
                                        onChoose={game => void own.addGame(game)}
                                    />
                                ) : (
                                    <p className="text-sm text-fg-muted">
                                        This list holds {MAX_GAMES_PER_LIST} games, which is as many as a list can. Take one off to make room.
                                    </p>
                                )}

                                {lists.mutationError !== null && (
                                    <p className="mt-3 text-sm text-danger-300" role="alert">{lists.mutationError}</p>
                                )}
                                {own.orderError !== null && (
                                    <p className="mt-3 text-sm text-danger-300" role="alert">{own.orderError}</p>
                                )}

                                {shown.length === 0 ? (
                                    <EmptyState
                                        icon={LIST_ICON}
                                        size="section"
                                        message="Nothing on this list yet."
                                        detail="Add games with the search above, or from any game's page with its Lists button."
                                    />
                                ) : (
                                    <>
                                        {shown.length > 1 && (
                                            <p className="mt-4 text-xs text-fg-muted">
                                                Drag a game by its handle to where it belongs — or press a handle and then the handle of the
                                                game whose place it should take, or pick one up with Space and move it with the arrow keys.
                                                Games you have not placed follow, in the order you added them.
                                            </p>
                                        )}
                                        <ReorderAnnouncer reorder={reorder} />
                                        <ol className="mt-3 divide-y divide-line border-y border-line" {...reorder.listProps()}>
                                            {shown.map((item, index) => (
                                                <OwnListGameRow
                                                    key={item.game.id}
                                                    item={item}
                                                    rank={index + 1}
                                                    itemProps={reorder.itemProps(item.game.id)}
                                                    handle={reorder.handleProps(item.game.id)}
                                                    pending={lists.isPending(listId, item.game.id)}
                                                    onRemove={() => void own.removeGame(item.game.id)}
                                                    onSaveNote={note => own.saveNote(item.game.id, note)}
                                                />
                                            ))}
                                        </ol>
                                    </>
                                )}
                            </>
                        )}
                    </ListEditorSection>

                    <ListEditorSection title="Delete it">
                        {confirmingDelete ? (
                            <div className="flex flex-wrap items-center gap-3">
                                <p className="text-sm text-fg-soft">The list and every note on it go for good. Your games stay where they are.</p>
                                <button type="button" onClick={() => void remove()} className="btn-outline border-danger-500 text-danger-300 px-3 py-1.5 text-sm">
                                    Delete it for good
                                </button>
                                <button type="button" onClick={() => setConfirmingDelete(false)} className="text-sm text-fg-muted hover:text-fg">
                                    Keep it
                                </button>
                            </div>
                        ) : (
                            <button type="button" onClick={() => setConfirmingDelete(true)} className="btn-outline border-danger-500 text-danger-300 px-3 py-1.5 text-sm">
                                Delete this list
                            </button>
                        )}
                        {deleteError !== null && <p className="mt-2 text-sm text-danger-300" role="alert">{deleteError}</p>}
                    </ListEditorSection>
                </>
            )}
        </div>
    );
}

export default OwnListPage;
