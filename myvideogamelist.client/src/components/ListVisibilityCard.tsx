import { useId, useState } from 'react';
import { Link } from 'react-router';
import { CopyLinkButton } from '@/components/CopyLinkButton';
import { useAuth } from '@/hooks/useAuth';
import { customListPath } from '@/lib/customListPath';
import { CURATED_BY, type CustomListVisibility, type OwnList } from '@/types/customList';

interface ListVisibilityCardProps {
    list: OwnList;
    /** One of the site's own lists, held by somebody not an admin: it can be made private, and never public. */
    locked?: boolean;
    /** Saves the list as it is with this visibility; resolves the sentence to show on a refusal. */
    onChange: (visibility: CustomListVisibility) => Promise<string | null>;
}

/**
 * Who can see a list, set where it is set (spec §6): private, or public to anybody with the link.
 *
 * A published list names its owner, so it is shown only where the owner's profile is public too, and
 * profiles are private by default. So when the list is public and the profile is not, this says so — "Nobody
 * can see this until your profile is public" — and offers the change there and then, with what a public
 * profile shows a press away. That sentence is the difference between a list that is published and a shared
 * link that answers 404. One of the site's own lists names nobody and asks nothing of the profile (spec §13),
 * so it says who it will be by instead. A list an admin hid says that instead, and stays its owner's to change or delete.
 */
export function ListVisibilityCard({ list, locked = false, onChange }: ListVisibilityCardProps) {
    const { user, updateProfileVisibility } = useAuth();
    const [saving, setSaving] = useState(false);
    const [error, setError] = useState<string | null>(null);
    const [publishingProfile, setPublishingProfile] = useState(false);
    const legendId = useId();

    // Whether the profile keeps a public list from being seen: never a curated one's.
    const profileInTheWay = !list.isCurated && user?.profileVisibility !== 'public';
    const isPublic = list.visibility === 'public';

    const choose = async (visibility: CustomListVisibility) => {
        if (saving || visibility === list.visibility) return;
        setSaving(true);
        setError(null);
        const problem = await onChange(visibility);
        setSaving(false);
        setError(problem);
    };

    const publishProfile = async () => {
        setPublishingProfile(true);
        setError(null);
        try {
            await updateProfileVisibility('public');
        } catch (failure) {
            setError(failure instanceof Error ? failure.message : 'Your profile could not be made public. Please try again.');
        } finally {
            setPublishingProfile(false);
        }
    };

    const radio = (value: CustomListVisibility, label: string, hint: string) => (
        <label className="flex items-start gap-2 text-sm text-fg-soft">
            <input
                type="radio"
                name={legendId}
                value={value}
                checked={list.visibility === value}
                disabled={saving || (locked && value === 'public' && !isPublic)}
                onChange={() => void choose(value)}
                className="mt-0.5 accent-primary-500"
            />
            <span>
                {label}
                <span className="block text-xs text-fg-muted">{hint}</span>
            </span>
        </label>
    );

    return (
        <fieldset className="max-w-2xl space-y-3" aria-describedby={error !== null ? `${legendId}-error` : undefined}>
            <legend id={legendId} className="type-kicker text-fg-faint mb-2">Who can see it</legend>
            {radio('private', 'Private', 'Only you.')}
            {radio('public', 'Public', list.isCurated
                ? `Anybody, as “${CURATED_BY}”. It never names you and is not on your profile.`
                : 'Anybody with the link, and on your profile.')}

            {list.hidden && (
                <p className="text-sm text-danger-300">
                    {list.isCurated
                        ? 'An admin has hidden this list from everybody but its holder.'
                        : 'An admin has hidden this list from everybody but you, after a reader reported it. You can still change it or delete it.'}
                </p>
            )}

            {isPublic && !list.hidden && profileInTheWay && (
                <div className="text-sm text-fg-soft border-l-2 border-primary-500 pl-3 space-y-2">
                    <p>Nobody can see this until your profile is public.</p>
                    <p className="flex flex-wrap items-center gap-3">
                        <button type="button" onClick={() => void publishProfile()} disabled={publishingProfile} className="btn-outline px-3 py-1.5 text-sm">
                            {publishingProfile ? 'Making it public…' : 'Make my profile public'}
                        </button>
                        <Link to="/user/settings#account" className="text-link text-sm">What a public profile shows</Link>
                    </p>
                </div>
            )}

            {isPublic && !list.hidden && !profileInTheWay && (
                <p className="flex flex-wrap items-center gap-3 text-sm">
                    <Link to={customListPath(list)} className="text-link">See it as others do</Link>
                    <CopyLinkButton path={customListPath(list)} label={`Copy the link to ${list.name}`} />
                </p>
            )}

            {error !== null && <p id={`${legendId}-error`} className="text-sm text-danger-300" role="alert">{error}</p>}
        </fieldset>
    );
}
