import { useId, useState } from 'react';
import type { ProfileVisibility } from '@/types/auth';
import type { PlaythroughDto, ReviewDto, ReviewInputDto } from '@/types/playthrough';
import { playthroughLabel } from '@/types/playthrough';

interface ReviewFormProps {
    /** The review already written, or null when there is none yet. */
    review: ReviewDto | null;
    /** The user's playthroughs of this game, so a review can name the run it is about. */
    playthroughs: PlaythroughDto[];
    /** The author's profile setting — the outer gate over what "Anyone" publishes. */
    profileVisibility: ProfileVisibility;
    onSave: (input: ReviewInputDto) => void;
    onDelete: () => void;
    pending: boolean;
    /** What the server said, beside the form rather than as a page-level banner. */
    error: string | null;
}

interface Draft {
    body: string;
    hasSpoilers: boolean;
    visibility: 'public' | 'private';
    playthroughId: string;
}

/** A new review is private until its author says otherwise. See the visibility note below. */
const EMPTY: Draft = { body: '', hasSpoilers: false, visibility: 'private', playthroughId: '' };

/**
 * The user's own review of one game — write it, change it, delete it.
 *
 * One per game, so there is no "add another": the form is the review. A plain submit with a
 * pending state and an inline error, like the playthrough form beside it and for the same reason.
 *
 * **Visibility is asked rather than assumed.** A default is a consent decision, so a new review is
 * private until its author says otherwise. And the hint says what "Anyone" does *for this author*,
 * because that depends on a second setting: a review for anyone is published — on their profile
 * (ADR 0027) and on the game's page (ADR 0028) — only while their profile is public. Somebody with a
 * private profile must not come away believing they have published something that nobody can see,
 * nor somebody with a public one believing it stays on their profile.
 */
export function ReviewForm({
    review,
    playthroughs,
    profileVisibility,
    onSave,
    onDelete,
    pending,
    error,
}: ReviewFormProps) {
    const fieldId = useId();
    const [draft, setDraft] = useState<Draft>(review === null ? EMPTY : toDraft(review));
    const [confirmingDelete, setConfirmingDelete] = useState(false);

    // Load a review that arrived after the first render, and clear the fields when it is deleted.
    // Adjusted during render rather than in an effect, which would show the wrong text for a
    // commit and trips react-hooks/set-state-in-effect.
    const [lastReviewId, setLastReviewId] = useState<number | null>(review?.id ?? null);
    if (lastReviewId !== (review?.id ?? null)) {
        setLastReviewId(review?.id ?? null);
        setDraft(review === null ? EMPTY : toDraft(review));
    }

    const set = <K extends keyof Draft>(key: K, value: Draft[K]) =>
        setDraft(current => ({ ...current, [key]: value }));

    // The run the review names, while that run still exists. Deleting a playthrough lets go of the
    // review's link on the server (ADR 0025), but leaves the draft holding the old id: the select
    // shows "The game in general", since no option matches, and the save would still send the id,
    // to be refused as not one of the author's playthroughs.
    const playthroughId = playthroughs.some(playthrough => String(playthrough.id) === draft.playthroughId)
        ? draft.playthroughId
        : '';

    const handleSubmit = (event: React.FormEvent) => {
        event.preventDefault();
        onSave({
            body: draft.body.trim(),
            hasSpoilers: draft.hasSpoilers,
            visibility: draft.visibility,
            playthroughId: playthroughId === '' ? null : Number(playthroughId),
        });
    };

    return (
        <form className="game-yours-review-form" onSubmit={handleSubmit}>
            {review?.hiddenAt && (
                // Above everything, because it makes the visibility hint below untrue for now: whatever
                // "Who can see it" says, nobody but its author does (ADR 0076). Said once, as it stands.
                <p className="game-yours-hidden">
                    An admin has hidden this review from other readers, because it was reported as breaking
                    the site&rsquo;s rules. It is still yours to edit or delete, and only you can see it;
                    editing it does not show it again.
                </p>
            )}

            <div className="game-yours-field">
                <label htmlFor={`${fieldId}-body`}>What you thought</label>
                <textarea
                    id={`${fieldId}-body`}
                    rows={5}
                    maxLength={10000}
                    value={draft.body}
                    onChange={event => set('body', event.target.value)}
                    disabled={pending}
                />
            </div>

            <div className="game-yours-check">
                <input
                    id={`${fieldId}-spoilers`}
                    type="checkbox"
                    checked={draft.hasSpoilers}
                    onChange={event => set('hasSpoilers', event.target.checked)}
                    disabled={pending}
                />
                <label htmlFor={`${fieldId}-spoilers`}>This review contains spoilers</label>
            </div>

            <div className="game-yours-field">
                <label htmlFor={`${fieldId}-visibility`}>Who can see it</label>
                <select
                    className="select-menu"
                    id={`${fieldId}-visibility`}
                    value={draft.visibility}
                    onChange={event => set('visibility', event.target.value as Draft['visibility'])}
                    disabled={pending}
                    aria-describedby={`${fieldId}-visibility-hint`}
                >
                    <option value="private">Only me</option>
                    <option value="public">Anyone</option>
                </select>
                <p id={`${fieldId}-visibility-hint`} className="game-yours-hint">
                    {/* Both gates, in the author's own terms: the narrower one wins, and it is the
                        one that is easy to forget is there. */}
                    {profileVisibility === 'public'
                        ? '"Anyone" shows it on this game\'s page and on your public profile.'
                        : '"Anyone" shows it on this game\'s page and on your profile once your '
                            + 'profile is public. Yours is private, so it is not shown anywhere yet.'}
                </p>
            </div>

            {playthroughs.length > 0 && (
                <div className="game-yours-field">
                    <label htmlFor={`${fieldId}-playthrough`}>About which playthrough</label>
                    <select
                        className="select-menu"
                        id={`${fieldId}-playthrough`}
                        value={playthroughId}
                        onChange={event => set('playthroughId', event.target.value)}
                        disabled={pending}
                    >
                        <option value="">The game in general</option>
                        {playthroughs.map((playthrough, index) => (
                            <option key={playthrough.id} value={playthrough.id}>
                                {`${index + 1}. ${playthroughLabel(playthrough)}`}
                            </option>
                        ))}
                    </select>
                </div>
            )}

            {error !== null && (
                <p className="game-yours-hint" role="alert">{error}</p>
            )}

            {confirmingDelete && review !== null ? (
                // Asked first, in red, because nothing brings a review back (issue 245).
                <div className="game-yours-confirm" role="group" aria-label="Delete your review?">
                    <span className="game-yours-hint">Delete your review? It cannot be brought back.</span>
                    <button
                        type="button"
                        className="danger"
                        onClick={() => {
                            setConfirmingDelete(false);
                            onDelete();
                        }}
                        disabled={pending}
                    >
                        Delete review
                    </button>
                    <button type="button" onClick={() => setConfirmingDelete(false)}>
                        Keep it
                    </button>
                </div>
            ) : (
                <div className="game-yours-confirm">
                    <button type="submit" className="primary" disabled={pending}>
                        {review === null ? 'Save review' : 'Update review'}
                    </button>
                    {review !== null && (
                        <button type="button" onClick={() => setConfirmingDelete(true)} disabled={pending}>
                            Delete review…
                        </button>
                    )}
                </div>
            )}
        </form>
    );
}

function toDraft(review: ReviewDto): Draft {
    return {
        body: review.body,
        // Narrowed here rather than trusted: the column allows a third value one day, and an
        // unrecognised one should read as the safer of the two rather than crash the select.
        visibility: review.visibility === 'public' ? 'public' : 'private',
        hasSpoilers: review.hasSpoilers,
        playthroughId: review.playthroughId === null ? '' : String(review.playthroughId),
    };
}
