import { useId, useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { GameCover } from '@/components/GameCover';
import { ReorderHandle } from '@/components/ReorderHandle';
import type { ReorderHandleProps, ReorderItemProps } from '@/hooks/useReorder';
import type { NoteResult } from '@/hooks/useOwnList';
import { releaseYear } from '@/lib/releaseDate';
import { LIST_NOTE_MAX, type OwnListItem } from '@/types/customList';

interface OwnListGameRowProps {
    item: OwnListItem;
    /** Where it stands, counted from one, as it is drawn now. */
    rank: number;
    itemProps: ReorderItemProps;
    handle: ReorderHandleProps;
    /** A write of this game's is out, so it can be neither moved nor taken off. */
    pending: boolean;
    onRemove: () => void;
    onSaveNote: (note: string) => Promise<NoteResult>;
}

/**
 * One game in a list's editor: its handle and place, its cover and title, the note beside it, and the way
 * to take it off (spec §5). The note is a line of plain text, written in place and saved on its own, with a
 * refusal beside it.
 */
export function OwnListGameRow({ item, rank, itemProps, handle, pending, onRemove, onSaveNote }: OwnListGameRowProps) {
    const { game } = item;
    const [editing, setEditing] = useState(false);
    const [note, setNote] = useState(item.note ?? '');
    const [saving, setSaving] = useState(false);
    const [error, setError] = useState<string | null>(null);
    const noteId = useId();
    const year = game.releaseDate === null ? null : releaseYear(game.releaseDate);

    const save = async (event: FormEvent) => {
        event.preventDefault();
        if (saving) return;
        setSaving(true);
        setError(null);
        const result = await onSaveNote(note);
        setSaving(false);
        if (result.ok) setEditing(false);
        else setError(result.error);
    };

    return (
        <li className="flex items-start gap-3 py-3" {...itemProps}>
            <ReorderHandle handle={handle} rank={rank} variant="inline" />
            <GameCover url={game.coverImageUrl} className="w-12 h-16 shrink-0" sizes="3rem" />
            <div className="min-w-0 flex-1">
                <p className="type-title text-base text-fg-strong">
                    <Link to={`/games/${game.id}`} className="hover:underline-quiet">{game.title}</Link>
                    {year !== null && <>{' '}<span className="ml-1 type-meta text-sm text-fg-faint font-normal">{year}</span></>}
                </p>

                {editing ? (
                    <form onSubmit={event => void save(event)} className="mt-2 flex flex-wrap items-center gap-2">
                        <label htmlFor={noteId} className="sr-only">The note beside {game.title}</label>
                        <input
                            id={noteId}
                            value={note}
                            onChange={event => setNote(event.target.value)}
                            maxLength={LIST_NOTE_MAX}
                            // Opened by a press of "Add a note", which is gone once the field is drawn: the
                            // field takes the focus the button had, so typing goes where the reader meant.
                            autoFocus
                            placeholder="Why it is here, in a sentence."
                            aria-invalid={error !== null}
                            aria-describedby={error !== null ? `${noteId}-error` : undefined}
                            className="min-w-0 flex-1 px-2 py-1.5 bg-page border border-line-strong rounded text-base sm:text-sm text-fg placeholder-fg-muted focus:outline-hidden focus:ring-2 focus:ring-focus"
                        />
                        <button type="submit" disabled={saving} className="btn-primary px-3 py-1.5 text-sm disabled:opacity-60">
                            {saving ? 'Saving…' : 'Save'}
                        </button>
                        <button
                            type="button"
                            onClick={() => {
                                setEditing(false);
                                setNote(item.note ?? '');
                                setError(null);
                            }}
                            className="text-sm text-fg-muted hover:text-fg"
                        >
                            Cancel
                        </button>
                        {error !== null && <p id={`${noteId}-error`} className="basis-full text-sm text-danger-300" role="alert">{error}</p>}
                    </form>
                ) : (
                    <p className="mt-1 text-sm text-fg-soft">
                        {item.note !== null && <span dir="auto">{item.note} </span>}
                        <button
                            type="button"
                            onClick={() => {
                                setNote(item.note ?? '');
                                setEditing(true);
                            }}
                            aria-label={item.note === null ? `Add a note beside ${game.title}` : `Change the note beside ${game.title}`}
                            className="text-link text-sm"
                        >
                            {item.note === null ? 'Add a note' : 'Change'}
                        </button>
                    </p>
                )}
            </div>
            <button
                type="button"
                onClick={onRemove}
                disabled={pending}
                aria-label={`Take ${game.title} off the list`}
                className="shrink-0 text-sm text-fg-muted hover:text-danger-300 disabled:opacity-60 px-2 py-1"
            >
                Take off
            </button>
        </li>
    );
}
