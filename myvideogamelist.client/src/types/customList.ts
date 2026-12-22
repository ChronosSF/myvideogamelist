import type { GameDto, GameRefDto } from '@/types/game';

/**
 * A member's own lists of games, mirroring `CustomListDtos.cs` (`specs/custom-lists.md`,
 * `docs/decisions/0117-*`). Not the five statuses, which are `@/types/list`: a game is in one status and on
 * any number of these.
 */

/** Who can see a list. Private by default; public shows it only where its owner's profile is public too, or it is curated. */
export type CustomListVisibility = 'public' | 'private';

/** `CustomListPolicy.NameMaxLength`. */
export const LIST_NAME_MAX = 80;

/** `CustomListPolicy.DescriptionMaxLength`. */
export const LIST_DESCRIPTION_MAX = 500;

/** `CustomListPolicy.NoteMaxLength`. */
export const LIST_NOTE_MAX = 280;

/** `CustomListPolicy.MaxGames`: the most games one list holds. */
export const MAX_GAMES_PER_LIST = 250;

/** `CustomListPolicy.MaxListsPerAccount`: the cap the server answers with, restated for the tests that hold them equal. */
export const MAX_LISTS_PER_ACCOUNT = 3;

/** One of the reader's own lists, as `GET /api/custom-lists` reads it. */
export interface OwnList {
    /** The list's public id: its address, and the only id of it that leaves the server. */
    listId: string;
    name: string;
    description: string | null;
    visibility: CustomListVisibility;
    isRanked: boolean;
    createdAt: string;
    updatedAt: string;
    /** The first time it was made public, never moved again; null for one never published. */
    publishedAt: string | null;
    /** Hidden by an admin from everybody but its owner (ADR 0076). */
    hidden: boolean;
    /** Every game on it in its order, including any the game cache cannot describe. */
    gameIds: number[];
    /** One of the site's own, which an admin's account holds: it names the site, and no profile shows it (spec §13). */
    isCurated: boolean;
}

/** `GET /api/custom-lists`: the reader's lists, oldest first, and how many they may have, or null for no cap. */
export interface OwnLists {
    lists: OwnList[];
    cap: number | null;
}

/** What a curated list's page says where a member's names its owner (spec §13). */
export const CURATED_BY = 'Curated by MyVideoGameList';

/** One game on the reader's list, as the editor draws it. */
export interface OwnListItem {
    game: GameDto;
    note: string | null;
    addedAt: string;
    /** The sparse hand-order number from `@/lib/handOrder`, or null for a game never placed. */
    position: number | null;
}

/** `GET /api/custom-lists/{listId}`. */
export interface OwnListDetail {
    list: OwnList;
    games: OwnListItem[];
}

/** `PUT /api/custom-lists/{listId}/games/{gameId}`: when the game joined, and where it stands. */
export interface ListItemAdded {
    addedAt: string;
    position: number | null;
    note: string | null;
}

/** What `PUT /api/custom-lists/{listId}` writes, all four at once. */
export interface ListDetails {
    name: string;
    description: string | null;
    isRanked: boolean;
    visibility: CustomListVisibility;
}

/** One game on a published list: enough for a cover, a title and its year, and the owner's note. */
export interface PublicListGame {
    id: number;
    title: string;
    coverImageUrl: string | null;
    /** A day, `YYYY-MM-DD`, read with `parseReleaseDate`; null when IGDB has none. */
    releaseDate: string | null;
    note: string | null;
}

/** Who made a published list. */
export interface PublicListOwner {
    publicId: string;
    userName: string;
    displayName: string | null;
    avatarUrl: string | null;
}

/** `GET /api/published-lists/{listId}`: a published list, the same for every reader, at `/list/{listId}/{name}`. */
export interface PublicList {
    listId: string;
    name: string;
    description: string | null;
    isRanked: boolean;
    publishedAt: string;
    updatedAt: string;
    /** Who made it, or null for one of the site's own, "Curated by MyVideoGameList" (spec §13). */
    owner: PublicListOwner | null;
    /** How many games are on it, any the cache cannot describe included. Zero makes the page `noindex`. */
    total: number;
    games: PublicListGame[];
}

/**
 * One of the site's own lists as an admin reads it, `GET /api/admin/curated-lists`: with whose account it sits
 * under, which no public answer says (spec §13).
 */
export interface CuratedList {
    listId: string;
    name: string;
    visibility: CustomListVisibility;
    hidden: boolean;
    /** How many games it holds. */
    games: number;
    userName: string;
}

/** One published list on its owner's profile. */
export interface PublicListSummary {
    listId: string;
    name: string;
    description: string | null;
    isRanked: boolean;
    publishedAt: string;
    /** How many games it holds. */
    games: number;
    /** Its first few covers, in its order. */
    covers: GameRefDto[];
}

/** `GET /api/users/{publicId}/lists`: a profile's published lists, newest published first. */
export interface PublicLists {
    userName: string;
    lists: PublicListSummary[];
}

/**
 * A list's games in the order every read shows them, as `CustomListService.InListOrder` sorts them: the
 * placed by position, then the rest oldest added first, and the game id breaking a tie.
 */
export function inListOrder<T extends { game: { id: number }; position: number | null; addedAt: string }>(items: readonly T[]): T[] {
    return [...items].sort((a, b) => {
        if (a.position !== null && b.position !== null && a.position !== b.position) return a.position - b.position;
        if ((a.position === null) !== (b.position === null)) return a.position === null ? 1 : -1;
        if (a.addedAt !== b.addedAt) return a.addedAt < b.addedAt ? -1 : 1;
        return a.game.id - b.game.id;
    });
}
