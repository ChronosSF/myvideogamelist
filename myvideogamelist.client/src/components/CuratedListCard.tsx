import { useContext, useId, useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { CuratedListRow } from '@/components/CuratedListRow';
import { ErrorState } from '@/components/ErrorState';
import { LoadingState } from '@/components/LoadingState';
import { SkeletonLine } from '@/components/SkeletonLine';
import { CustomListsContext } from '@/contexts/CustomListsContext';
import type { UseCuratedListsAdminResult } from '@/hooks/useCuratedListsAdmin';
import { apiFetch, bodyOf, messageIn, sentencesIn } from '@/lib/api';
import { ownListPath } from '@/lib/customListPath';
import { formatCountOf } from '@/lib/format';
import type { OwnList } from '@/types/customList';

/** The shape of a block, as the empty box shows it. The ids are made up. */
const EXAMPLE = `name: Short games for a long weekend
description: Ten games you can finish between Friday night and Sunday.
ranked: no

# The first game's title
1001 | Four hours, and the last one stays with you.
# The second game's title
1002`;

interface CuratedListCardProps {
    curated: UseCuratedListsAdminResult;
}

/** Everything a refusal says, a sentence a line of the block; the one sentence for a body that has no list of them. */
async function problemsIn(response: Response): Promise<string[]> {
    const body = await bodyOf(response);
    const sentences = sentencesIn((body as { errors?: unknown } | null)?.errors);
    return sentences.length > 0 ? sentences : [messageIn(body, 'The list could not be made. Please try again.')];
}

/**
 * The site's own lists, made from one pasted block (`specs/custom-lists.md` §13.2, ADR 0118), which the
 * `curated-list` skill writes.
 *
 * The server reads the block, and answers with everything wrong with it at once, by line; nothing is made
 * until all of it is right, so the block stays in the box to be mended. A list made is private: the link goes
 * to its editor, where its covers and titles are looked over and it is published as any list is. A block is a
 * new list every time, so the box empties once it is made and pressing again cannot make it twice.
 *
 * Under the box, every list made so far, whichever account it sits under, each to be hidden or shown again with
 * no report of it. That is how one is taken down once whoever holds it is no longer an admin: they can write
 * nothing on it any more, and nobody can report it. The box works whatever became of reading them.
 */
export function CuratedListCard({ curated }: CuratedListCardProps) {
    const id = useId();
    // Read without the hook that insists on its provider: all this owes it is to read the lists again.
    const ownLists = useContext(CustomListsContext);
    const [block, setBlock] = useState('');
    const [making, setMaking] = useState(false);
    const [problems, setProblems] = useState<string[]>([]);
    const [made, setMade] = useState<OwnList | null>(null);

    const make = async (event: FormEvent) => {
        event.preventDefault();
        if (making) return;
        setMaking(true);
        setProblems([]);
        setMade(null);
        try {
            const response = await apiFetch('/api/admin/curated-lists', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ block }),
            });
            if (response.ok) {
                setMade((await response.json()) as OwnList);
                setBlock('');
                ownLists?.reload();
                curated.reload();
            } else {
                setProblems(await problemsIn(response));
            }
        } catch {
            // Unreachable, or an answer cut short: the list may have been made, so it does not say it was not.
            setProblems(['The server did not answer. Look in your own lists before trying again.']);
        } finally {
            setMaking(false);
        }
    };

    const setHidden = async (listId: string, hidden: boolean) => {
        const result = await curated.setHidden(listId, hidden);
        // The admin's own copy says whether each of theirs is hidden, in their editor and on the game page.
        if (result.ok && ownLists?.listFor(listId) !== undefined) ownLists?.reload();
        return result;
    };

    return (
        <section className="admin-card" aria-labelledby={`${id}-heading`}>
            <h2 id={`${id}-heading`} className="admin-card-title">Curated lists</h2>
            <p className="admin-hint">
                Paste one list’s block to make it one of the site’s own: “Curated by MyVideoGameList”, with your
                name nowhere on it. It starts private, and you publish it from its editor. If anything in the block
                is wrong, every problem is listed and nothing is made.
            </p>

            <form className="admin-form" onSubmit={event => void make(event)} noValidate aria-label="Make a curated list">
                <div className="admin-field">
                    <label htmlFor={`${id}-block`}>The list’s block</label>
                    <textarea
                        id={`${id}-block`}
                        className="font-mono"
                        rows={12}
                        value={block}
                        placeholder={EXAMPLE}
                        spellCheck={false}
                        onChange={event => setBlock(event.target.value)}
                        disabled={making}
                        aria-invalid={problems.length > 0}
                        aria-describedby={problems.length > 0 ? `${id}-problems` : undefined}
                    />
                </div>
                <div className="admin-actions">
                    <button type="submit" className="admin-btn" disabled={making || block.trim() === ''}>
                        {making ? 'Making…' : 'Make the list'}
                    </button>
                </div>
            </form>

            {problems.length > 0 && (
                <div id={`${id}-problems`} role="alert">
                    <ul className="admin-error list-disc pl-5">
                        {problems.map((problem, index) => <li key={index}>{problem}</li>)}
                    </ul>
                </div>
            )}

            <p className="admin-hint" role="status">
                {made !== null && (
                    <>
                        Made “{made.name}”, private, with {formatCountOf(made.gameIds.length, 'game', 'games')}.{' '}
                        <Link to={ownListPath(made.listId)} className="text-link">Look it over and publish it</Link>
                    </>
                )}
            </p>

            <h3 className="moderation-subhead">The lists so far</h3>
            {curated.data === null && curated.error !== null ? (
                <ErrorState
                    title="The curated lists could not be loaded."
                    onRetry={curated.reload}
                    retrying={curated.loading}
                    size="section"
                />
            ) : curated.data === null ? (
                <LoadingState label="Loading the curated lists…">
                    <div className="py-3 text-base"><SkeletonLine width="w-64" /></div>
                </LoadingState>
            ) : curated.data.length === 0 ? (
                <p className="admin-hint">None yet. One made above shows here.</p>
            ) : (
                <ul className="admin-list" aria-label="Curated lists">
                    {curated.data.map(list => <CuratedListRow key={list.listId} list={list} onSetHidden={setHidden} />)}
                </ul>
            )}
        </section>
    );
}
