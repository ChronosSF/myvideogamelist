import { useId, useState } from 'react';
import type { PlatformDto } from '@/types/game';
import type { PlaythroughDto, PlaythroughInputDto, PlaythroughTypeKey } from '@/types/playthrough';
import { PLAYTHROUGH_TIERS } from '@/types/playthrough';

interface PlaythroughFormProps {
    /** The game's own platforms, so the select offers what this game actually runs on. */
    platforms: PlatformDto[];
    /** The playthrough being edited, or null when logging a new one. */
    editing: PlaythroughDto | null;
    onSubmit: (input: PlaythroughInputDto) => void;
    /** Closes the form, which the page opens only to log or edit a run (issue 222). */
    onCancel: () => void;
    pending: boolean;
    /** What the server said, shown beside the form rather than as a page-level banner. */
    error: string | null;
    /**
     * The field a dialog focuses first, marked for it with `data-focus-first`: the hours, when the popup is
     * opened to add them after a finish (ADR 0097). Without it, the first field is focused.
     */
    focusField?: 'hours';
}

/** Everything the form holds, as strings, which is what the inputs deal in. */
interface Draft {
    platformId: string;
    type: string;
    hours: string;
    minutes: string;
    startedOn: string;
    finishedOn: string;
    notes: string;
}

const EMPTY: Draft = {
    platformId: '',
    type: '',
    hours: '',
    minutes: '',
    startedOn: '',
    finishedOn: '',
    notes: '',
};

/**
 * Logging one time through a game, or editing one already logged.
 *
 * A plain submit with a pending state and an inline error, deliberately — not an optimistic
 * update. The list mutations are optimistic because a status toggle has to feel instant and its
 * rollback is one field; a form with seven of them has nothing to gain from showing a row that
 * may be about to vanish, and everything to lose from the user editing it while it does.
 *
 * Everything is optional, because a run in progress genuinely has no hours and no type yet. The
 * type select says so rather than leaving its blank option unexplained.
 */
export function PlaythroughForm({
    platforms,
    editing,
    onSubmit,
    onCancel,
    pending,
    error,
    focusField,
}: PlaythroughFormProps) {
    const fieldId = useId();
    // Seeded from the run when the form opens already editing one, as it does when a run's Edit opens
    // it: started empty, it showed blank fields and saved them over the run (issue 222).
    const [draft, setDraft] = useState<Draft>(() => (editing === null ? EMPTY : toDraft(editing)));

    // Load the playthrough being edited into the fields, and clear them again when the edit is
    // finished or abandoned. Adjusted during render rather than in an effect: from an effect this
    // would show the previous row's values under the new heading for one commit, and it trips
    // react-hooks/set-state-in-effect. Loaded again when the run itself changes underneath the form —
    // a finish from the playthrough question (ADR 0097) — so that saving the form does not write its
    // older copy back over it.
    const editingKey = editing === null ? null : `${editing.id}:${editing.updatedAt}`;
    const [lastEditing, setLastEditing] = useState<string | null>(editingKey);
    if (lastEditing !== editingKey) {
        setLastEditing(editingKey);
        setDraft(editing === null ? EMPTY : toDraft(editing));
    }

    const set = <K extends keyof Draft>(key: K, value: Draft[K]) =>
        setDraft(current => ({ ...current, [key]: value }));

    const handleSubmit = (event: React.FormEvent) => {
        event.preventDefault();
        onSubmit(toInput(draft));
    };

    return (
        <form className="game-yours-playthrough-form" onSubmit={handleSubmit}>
            <div className="game-yours-field">
                <label htmlFor={`${fieldId}-platform`}>Platform</label>
                <select
                    className="select-menu"
                    id={`${fieldId}-platform`}
                    value={draft.platformId}
                    onChange={event => set('platformId', event.target.value)}
                    disabled={pending}
                >
                    <option value="">Not recorded</option>
                    {platforms.map(platform => (
                        <option key={platform.id} value={platform.id}>{platform.name}</option>
                    ))}
                    {/* A run on a platform the game no longer lists keeps it, and says so, rather than
                        showing "Not recorded" while still sending the old id — as the browse filters'
                        "Unlisted platform" does (ADR 0032 §3). */}
                    {draft.platformId !== '' && !platforms.some(platform => String(platform.id) === draft.platformId) && (
                        <option value={draft.platformId}>Unlisted platform</option>
                    )}
                </select>
            </div>

            <div className="game-yours-field">
                <label htmlFor={`${fieldId}-type`}>How you played it</label>
                <select
                    className="select-menu"
                    id={`${fieldId}-type`}
                    value={draft.type}
                    onChange={event => set('type', event.target.value)}
                    disabled={pending}
                    aria-describedby={`${fieldId}-type-hint`}
                >
                    <option value="">Not sure yet</option>
                    {PLAYTHROUGH_TIERS.map(tier => (
                        <option key={tier.key} value={tier.key}>{tier.label}</option>
                    ))}
                </select>
                <p id={`${fieldId}-type-hint`} className="game-yours-hint">
                    Leave this blank while you are still playing. Only playthroughs with both a
                    type and a time count towards the community figures.
                </p>
            </div>

            <div className="game-yours-field-pair">
                <div className="game-yours-field">
                    <label htmlFor={`${fieldId}-hours`}>Hours</label>
                    <input
                        id={`${fieldId}-hours`}
                        type="number"
                        inputMode="numeric"
                        data-focus-first={focusField === 'hours' || undefined}
                        min={0}
                        value={draft.hours}
                        onChange={event => set('hours', event.target.value)}
                        disabled={pending}
                    />
                </div>
                <div className="game-yours-field">
                    <label htmlFor={`${fieldId}-minutes`}>Minutes</label>
                    <input
                        id={`${fieldId}-minutes`}
                        type="number"
                        inputMode="numeric"
                        min={0}
                        max={59}
                        value={draft.minutes}
                        onChange={event => set('minutes', event.target.value)}
                        disabled={pending}
                    />
                </div>
            </div>

            <div className="game-yours-field-pair">
                <div className="game-yours-field">
                    <label htmlFor={`${fieldId}-started`}>Started</label>
                    <input
                        id={`${fieldId}-started`}
                        type="date"
                        value={draft.startedOn}
                        onChange={event => set('startedOn', event.target.value)}
                        disabled={pending}
                    />
                </div>
                <div className="game-yours-field">
                    <label htmlFor={`${fieldId}-finished`}>Finished</label>
                    <input
                        id={`${fieldId}-finished`}
                        type="date"
                        value={draft.finishedOn}
                        onChange={event => set('finishedOn', event.target.value)}
                        disabled={pending}
                    />
                </div>
            </div>

            <div className="game-yours-field">
                <label htmlFor={`${fieldId}-notes`}>Notes</label>
                <textarea
                    id={`${fieldId}-notes`}
                    rows={3}
                    maxLength={2000}
                    value={draft.notes}
                    onChange={event => set('notes', event.target.value)}
                    disabled={pending}
                />
            </div>

            {error !== null && (
                <p className="game-yours-hint" role="alert">{error}</p>
            )}

            <div className="game-yours-confirm">
                <button type="submit" className="primary" disabled={pending}>
                    {editing === null ? 'Log playthrough' : 'Save playthrough'}
                </button>
                <button type="button" onClick={onCancel} disabled={pending}>
                    Cancel
                </button>
            </div>
        </form>
    );
}

function toDraft(playthrough: PlaythroughDto): Draft {
    const minutes = playthrough.minutesPlayed;
    return {
        platformId: playthrough.platformId === null ? '' : String(playthrough.platformId),
        type: playthrough.type ?? '',
        hours: minutes === null ? '' : String(Math.floor(minutes / 60)),
        minutes: minutes === null ? '' : String(minutes % 60),
        startedOn: playthrough.startedOn ?? '',
        finishedOn: playthrough.finishedOn ?? '',
        notes: playthrough.notes ?? '',
    };
}

/**
 * The draft as the API's shape.
 *
 * Every blank field becomes null rather than an empty string or a zero: the API's range starts at
 * one minute, so a zero would be a valid-looking value the database would reject, exactly as a
 * zero score would (ADR 0021).
 */
function toInput(draft: Draft): PlaythroughInputDto {
    const totalMinutes = (numberOrZero(draft.hours) * 60) + numberOrZero(draft.minutes);

    return {
        type: draft.type === '' ? null : (draft.type as PlaythroughTypeKey),
        platformId: draft.platformId === '' ? null : Number(draft.platformId),
        minutesPlayed: totalMinutes > 0 ? totalMinutes : null,
        startedOn: draft.startedOn === '' ? null : draft.startedOn,
        finishedOn: draft.finishedOn === '' ? null : draft.finishedOn,
        notes: draft.notes.trim() === '' ? null : draft.notes.trim(),
    };
}

/** A blank or unparseable number field contributes nothing rather than a NaN. */
function numberOrZero(value: string): number {
    const parsed = Number(value);
    return Number.isFinite(parsed) && parsed > 0 ? Math.floor(parsed) : 0;
}
