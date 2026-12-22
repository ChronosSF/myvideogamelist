import { useId, useState, type FormEvent } from 'react';
import type { ListWriteResult } from '@/contexts/CustomListsContext';
import { LIST_DESCRIPTION_MAX, LIST_NAME_MAX, type ListDetails, type OwnList } from '@/types/customList';

interface ListDetailsFormProps {
    list: OwnList;
    /**
     * Saves the words and the ranking with the list's visibility as it is; resolves with the list as saved, or the
     * sentence to show on a refusal.
     */
    onSave: (details: ListDetails) => Promise<ListWriteResult>;
}

/**
 * A list's name, its description and whether it is ranked, in the editor (spec §4). Its visibility is the
 * card below it, which sends these three as they are saved.
 *
 * Held as the reader types and saved together, as the profile's details are: a refusal comes back beside
 * the form, and nothing is saved until the reader asks. A save puts back the words as the server kept them,
 * trimmed and their spaces folded, so the form has nothing left to save and says it saved; a field typed in
 * while the save was out keeps what was typed.
 */
export function ListDetailsForm({ list, onSave }: ListDetailsFormProps) {
    const [name, setName] = useState(list.name);
    const [description, setDescription] = useState(list.description ?? '');
    const [isRanked, setIsRanked] = useState(list.isRanked);
    const [saving, setSaving] = useState(false);
    const [error, setError] = useState<string | null>(null);
    const [saved, setSaved] = useState(false);
    const nameId = useId();
    const descriptionId = useId();
    const errorId = useId();

    const changed = name !== list.name || description !== (list.description ?? '') || isRanked !== list.isRanked;

    const save = async (event: FormEvent) => {
        event.preventDefault();
        if (saving) return;
        setSaving(true);
        setError(null);
        setSaved(false);
        const result = await onSave({ name, description: description.trim() === '' ? null : description, isRanked, visibility: list.visibility });
        setSaving(false);
        if (!result.ok) {
            setError(result.error);
            return;
        }
        setName(current => (current === name ? result.list.name : current));
        setDescription(current => (current === description ? result.list.description ?? '' : current));
        setIsRanked(current => (current === isRanked ? result.list.isRanked : current));
        setSaved(true);
    };

    return (
        <form onSubmit={event => void save(event)} className="space-y-4 max-w-2xl" aria-describedby={error !== null ? errorId : undefined}>
            <div>
                <label htmlFor={nameId} className="block type-kicker text-fg-faint mb-1.5">Name</label>
                <input
                    id={nameId}
                    value={name}
                    onChange={event => {
                        setName(event.target.value);
                        setSaved(false);
                    }}
                    maxLength={LIST_NAME_MAX}
                    required
                    className="w-full px-3 py-2 bg-page border border-line-strong rounded text-base sm:text-sm text-fg focus:outline-hidden focus:ring-2 focus:ring-focus"
                />
            </div>
            <div>
                <label htmlFor={descriptionId} className="block type-kicker text-fg-faint mb-1.5">Description</label>
                <textarea
                    id={descriptionId}
                    value={description}
                    onChange={event => {
                        setDescription(event.target.value);
                        setSaved(false);
                    }}
                    maxLength={LIST_DESCRIPTION_MAX}
                    rows={3}
                    placeholder="What the list is, and who it is for."
                    className="w-full px-3 py-2 bg-page border border-line-strong rounded text-base sm:text-sm text-fg placeholder-fg-muted focus:outline-hidden focus:ring-2 focus:ring-focus"
                />
            </div>
            <label className="flex items-start gap-2 text-sm text-fg-soft">
                <input
                    type="checkbox"
                    checked={isRanked}
                    onChange={event => {
                        setIsRanked(event.target.checked);
                        setSaved(false);
                    }}
                    className="mt-0.5 accent-primary-500"
                />
                <span>
                    Ranked
                    <span className="block text-xs text-fg-muted">Its page numbers the games, 1, 2, 3, in the order you put them in.</span>
                </span>
            </label>
            <div className="flex items-center gap-3">
                <button type="submit" disabled={saving || !changed} className="btn-primary px-4 py-2 text-sm disabled:opacity-60">
                    {saving ? 'Saving…' : 'Save'}
                </button>
                <p role="status" className="text-sm text-fg-muted">{saved && !changed ? 'Saved.' : ''}</p>
            </div>
            {error !== null && <p id={errorId} className="text-sm text-danger-300" role="alert">{error}</p>}
        </form>
    );
}
