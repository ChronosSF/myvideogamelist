import { Link } from 'react-router';
import { GameCover } from '@/components/GameCover';
import { customListPath } from '@/lib/customListPath';
import { formatCountOf } from '@/lib/format';
import type { ProfileAddress } from '@/lib/profilePath';
import type { PublicLists } from '@/types/customList';

interface ProfileListsProps {
    owner: ProfileAddress;
    /** From the profile document, which reads our own tables alone, so it is known even when the covers are not. */
    count: number;
    /** Null when the lists request failed. Not the same as having none: `count` says that. */
    lists: PublicLists | null;
}

/**
 * The lists somebody has published, on their public profile, newest first (`specs/custom-lists.md` §10.4,
 * ADR 0117): each list's name, how many games it holds and its first covers, linking to its own page.
 *
 * Nothing at all for somebody who published none, as the favourites; a failed request says so rather than
 * implying there are none. Every word is a text node.
 */
export function ProfileLists({ owner, count, lists }: ProfileListsProps) {
    if (count === 0) return null;

    return (
        <section className="profile-section">
            <h3 className="profile-section-title">Lists</h3>
            {lists === null ? (
                <p className="profile-empty">
                    {count === 1
                        ? `${owner.userName} has published a list, but it could not be loaded just now.`
                        : `${owner.userName} has published ${count} lists, but they could not be loaded just now.`}
                </p>
            ) : (
                <ul className="grid gap-x-6 gap-y-5 sm:grid-cols-2">
                    {lists.lists.map(list => (
                        <li key={list.listId} className="min-w-0">
                            <Link to={customListPath(owner, list)} className="group block">
                                <span className="flex gap-1" aria-hidden="true">
                                    {list.covers.map(cover => (
                                        <GameCover key={cover.id} url={cover.coverImageUrl} className="w-12 h-16" sizes="3rem" />
                                    ))}
                                </span>
                                <span className="mt-2 block type-title text-base text-fg-strong group-hover:underline-quiet" dir="auto">
                                    {list.name}
                                </span>
                            </Link>
                            <span className="block type-meta text-xs text-fg-faint">
                                {formatCountOf(list.games, 'game', 'games')}
                                {list.isRanked && ' · Ranked'}
                            </span>
                            {list.description !== null && (
                                <p className="mt-1 text-sm text-fg-muted line-clamp-2" dir="auto">{list.description}</p>
                            )}
                        </li>
                    ))}
                </ul>
            )}
        </section>
    );
}
