import { Link } from 'react-router';
import type { OwnListItem } from '@/types/customList';

interface ReadOnlyListGamesProps {
    /** In the list's order. */
    items: OwnListItem[];
}

/**
 * A list's games in its editor for an owner who may not change them, which is one of the site's own lists held
 * by somebody no longer an admin (ADR 0118): what is on it and what is said beside each, so that they know what
 * they are making private or deleting, and nothing to press but the games.
 */
export function ReadOnlyListGames({ items }: ReadOnlyListGamesProps) {
    return (
        <ol className="divide-y divide-line border-y border-line">
            {items.map(({ game, note }) => (
                <li key={game.id} className="py-3">
                    <Link to={`/games/${game.id}`} className="type-title text-base text-fg-strong hover:underline-quiet">{game.title}</Link>
                    {note !== null && <p className="mt-1 text-sm text-fg-soft" dir="auto">{note}</p>}
                </li>
            ))}
        </ol>
    );
}
