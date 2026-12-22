import { useContext, useEffect, useId, useRef, useState, type CSSProperties, type FormEvent } from 'react';
import { Link } from 'react-router';
import { CustomListsContext } from '@/contexts/CustomListsContext';
import { fixedPlaceBeside } from '@/lib/menuPlacement';
import { LIST_NAME_MAX } from '@/types/customList';

/** A heroicon's path: a list with a plus beside it. */
const LIST_PLUS = 'M4 6h10M4 12h10M4 18h7M18 13v6m-3-3h6';

interface GameListsControlProps {
    gameId: number;
    gameTitle: string;
    /** Auth has not answered: every render on the server, and the first in the browser. */
    authLoading: boolean;
    /** Nobody is signed in, so a press asks them to. */
    signedOut: boolean;
    onSignIn: () => void;
}

/**
 * "Lists" in the game page's hero: which of the reader's own lists this game is on, as a panel of checkbox
 * rows with "New list" under them (`specs/custom-lists.md` §8, ADR 0117).
 *
 * The heart's and the rosette's square, beside them, so the row is the same height in all three of its
 * states (ADR 0084 §1): drawn and inert before auth answers, asking a signed-out reader to sign in, and the
 * reader's own once signed in. The panel is `menu-panel` with `menu-item` rows (ADR 0116), and nothing of it
 * is drawn until it is opened, so nothing moves when the lists arrive.
 *
 * The context is read without the hook that insists on it, so that a row drawn without the app's providers —
 * a component's own test — still draws the control, as signed out.
 */
export function GameListsControl({ gameId, gameTitle, authLoading, signedOut, onSignIn }: GameListsControlProps) {
    const lists = useContext(CustomListsContext);
    const [open, setOpen] = useState(false);
    // Where the panel is drawn, worked out from the button as it opens. Fixed rather than absolute, because the
    // game page's hero clips what overflows it (`overflow: hidden`, for its backdrop), and a panel inside it
    // would be cut off at its edge.
    const [place, setPlace] = useState<CSSProperties>({});
    const [naming, setNaming] = useState(false);
    const [name, setName] = useState('');
    const [creating, setCreating] = useState(false);
    const [createError, setCreateError] = useState<string | null>(null);
    const buttonRef = useRef<HTMLButtonElement>(null);
    const panelId = useId();
    const headingId = useId();
    const nameId = useId();

    const mine = lists?.lists ?? [];
    const onCount = mine.filter(list => list.gameIds.includes(gameId)).length;
    // Never "your list": that is the list picker's name beside it (the five statuses), and a name that holds
    // it would be found by anything looking for that one, the smoke test among them.
    const label = onCount === 0
        ? 'Put on a list of your own'
        : `On ${onCount === 1 ? 'one list' : `${onCount} lists`} of your own`;

    const close = () => {
        setOpen(false);
        setNaming(false);
        setCreateError(null);
        buttonRef.current?.focus();
    };

    // A fixed panel stays where it was put while the page moves under it, so it follows its button on a scroll
    // or a resize. Never closed by one: on a phone, the field that takes the focus scrolls the page to show
    // itself, and the keyboard that opens for it can resize the page, which would close the form being opened.
    useEffect(() => {
        if (!open) return;
        const follow = () => {
            if (buttonRef.current !== null) setPlace(fixedPlaceBeside(buttonRef.current));
        };
        window.addEventListener('scroll', follow, { passive: true });
        window.addEventListener('resize', follow);
        return () => {
            window.removeEventListener('scroll', follow);
            window.removeEventListener('resize', follow);
        };
    }, [open]);

    const press = () => {
        if (signedOut || lists === null) {
            onSignIn();
            return;
        }
        if (!open && buttonRef.current !== null) setPlace(fixedPlaceBeside(buttonRef.current));
        setOpen(current => !current);
        setNaming(false);
        setCreateError(null);
    };

    const create = async (event: FormEvent) => {
        event.preventDefault();
        if (lists === null || creating) return;
        setCreating(true);
        setCreateError(null);
        const result = await lists.createList({ name, gameId });
        setCreating(false);
        if (result.ok) {
            setName('');
            setNaming(false);
        } else {
            setCreateError(result.error);
        }
    };

    return (
        <div
            className="relative"
            onKeyDown={event => {
                if (event.key === 'Escape' && open) {
                    event.stopPropagation();
                    close();
                }
            }}
        >
            <button
                ref={buttonRef}
                type="button"
                onClick={press}
                disabled={authLoading}
                aria-expanded={open}
                aria-controls={open ? panelId : undefined}
                aria-label={signedOut ? 'Put on a list of your own' : label}
                title={signedOut ? 'Put on a list of your own' : label}
                className={`flex h-10 w-10 items-center justify-center rounded-sm border transition-colors focus:outline-hidden focus-visible:ring-2 focus-visible:ring-focus focus-visible:ring-offset-2 focus-visible:ring-offset-page disabled:opacity-60 ${
                    onCount > 0
                        ? 'bg-primary-600/20 border-primary-600 text-primary-400'
                        : 'border-line-strong bg-sunken/60 text-fg-soft hover:text-fg-strong hover:border-primary-500'
                }`}
            >
                <svg className="w-[18px] h-[18px]" fill="none" stroke="currentColor" viewBox="0 0 24 24" aria-hidden="true">
                    <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d={LIST_PLUS} />
                </svg>
            </button>

            {open && lists !== null && (
                <>
                    {/* Click-away, kept as a sibling so it cannot swallow the panel's own clicks. */}
                    <div className="fixed inset-0 z-30" onClick={() => close()} role="presentation" />
                    <div
                        id={panelId}
                        role="group"
                        aria-labelledby={headingId}
                        style={place}
                        className="menu-panel fixed z-40 w-72"
                    >
                        <p id={headingId} className="menu-heading">Lists of your own</p>

                        {lists.status === 'loading' && <p className="menu-item" aria-disabled="true">Loading your lists…</p>}

                        {lists.status === 'failed' && (
                            <p className="px-3 py-2 text-sm text-danger-300" role="alert">
                                Your lists could not be loaded.{' '}
                                <button type="button" className="text-link" onClick={lists.reload}>Try again</button>
                            </p>
                        )}

                        {lists.status === 'ready' && mine.length === 0 && (
                            <p className="px-3 py-2 text-sm text-fg-muted">
                                Lists of your own hold games in any order you like, with a note beside each.
                            </p>
                        )}

                        {lists.status === 'ready' && mine.length > 0 && (
                            <ul>
                                {mine.map(list => {
                                    const on = list.gameIds.includes(gameId);
                                    const pending = lists.isPending(list.listId, gameId);
                                    return (
                                        <li key={list.listId}>
                                            <label className="menu-item">
                                                <input
                                                    type="checkbox"
                                                    checked={on}
                                                    disabled={pending}
                                                    onChange={() => void lists.setGame(list.listId, gameId, !on)}
                                                    className="accent-primary-500"
                                                />
                                                <span className="min-w-0 flex-1 truncate">{list.name}</span>
                                                <span className="type-meta text-xs text-fg-faint">
                                                    {list.hidden ? 'Hidden' : list.visibility === 'public' ? 'Public' : 'Private'}
                                                </span>
                                            </label>
                                        </li>
                                    );
                                })}
                            </ul>
                        )}

                        {lists.mutationError !== null && (
                            <p className="px-3 py-2 text-sm text-danger-300" role="alert">{lists.mutationError}</p>
                        )}

                        {lists.status === 'ready' && (
                            <>
                                <div className="menu-divider" />
                                {naming ? (
                                    <form className="px-3 py-2 space-y-2" onSubmit={event => void create(event)}>
                                        <label htmlFor={nameId} className="block text-xs text-fg-muted">
                                            A new list, with {gameTitle} on it
                                        </label>
                                        <div className="flex gap-2">
                                            <input
                                                id={nameId}
                                                value={name}
                                                onChange={event => setName(event.target.value)}
                                                maxLength={LIST_NAME_MAX}
                                                required
                                                autoFocus
                                                placeholder="Co-op worth finishing"
                                                aria-invalid={createError !== null}
                                                aria-describedby={createError !== null ? `${nameId}-error` : undefined}
                                                className="min-w-0 flex-1 px-2 py-1.5 bg-page border border-line-strong rounded text-base sm:text-sm text-fg placeholder-fg-muted focus:outline-hidden focus:ring-2 focus:ring-focus"
                                            />
                                            <button type="submit" disabled={creating} className="btn-primary px-3 py-1.5 text-sm disabled:opacity-60">
                                                {creating ? 'Making…' : 'Make'}
                                            </button>
                                        </div>
                                        {createError !== null && (
                                            <p id={`${nameId}-error`} className="text-xs text-danger-300" role="alert">{createError}</p>
                                        )}
                                    </form>
                                ) : lists.canCreate ? (
                                    <button type="button" className="menu-item" onClick={() => setNaming(true)}>
                                        New list
                                    </button>
                                ) : (
                                    <p className="px-3 py-2 text-xs text-fg-muted">
                                        You have {lists.cap} lists, as many as an account can hold.
                                    </p>
                                )}
                                {/* Where the order and the notes are written. */}
                                <Link to="/lists/own" className="menu-item text-fg-muted" onClick={() => setOpen(false)}>
                                    All your lists
                                </Link>
                            </>
                        )}
                    </div>
                </>
            )}
        </div>
    );
}
