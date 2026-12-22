import type { GameDto, GameRefDto } from './game';
import type { ActivityMonth, LibraryStats, ScoreStats } from './stats';

/**
 * Somebody else's public profile, mirroring `PublicProfileDto` on the server.
 *
 * A narrower shape than the owner's own `UserStats` on purpose, and narrower on the server too:
 * the public document is assembled field by field rather than derived from the private one, so
 * that a figure added to the private profile does not become public by default. Whatever appears
 * here was put here deliberately — see `docs/decisions/0027-*`.
 */
export interface PublicProfile {
    /** The half of the address that is looked up and never changes (ADR 0096). */
    publicId: string;
    /** As its owner capitalised it, not as the URL was typed. The page redirects any other name to this. */
    userName: string;
    /** Shown beside `userName`, never instead of it: the handle is what says whose page this is. */
    displayName: string | null;
    /** On one of `AVATAR_HOSTS`, loaded by the reader's browser; null for the handle's initial. */
    avatarUrl: string | null;
    /** Plain text, rendered as a text node with its line breaks kept. */
    bio: string | null;
    activity: PublicActivity;
    library: LibraryStats;
    scores: ScoreStats;
    playtime: PublicPlaytime;
    /** How many public reviews they have written, all pages. */
    reviews: number;
    /**
     * How many favourites they have. Here as well as on the favourites request, because that request
     * needs IGDB and can fail while this one does not — see `docs/decisions/0029-*`.
     */
    favourites: number;
    /**
     * Whether the sitemap lists this profile: the server's one test of a profile with something on it,
     * the answer of the query the sitemap itself runs (issue 346). The page marks itself `noindex`
     * when it is false, and works out nothing of its own, so the two cannot disagree. Absent from an
     * API a release behind, mid-deploy.
     */
    listed: boolean;
    /**
     * How many custom lists they have published that a reader may see (ADR 0117), which decides whether the
     * section appears, as the favourites' count does. Absent from an API a release behind, mid-deploy.
     */
    lists?: number;
}

/**
 * Somebody's favourite games, mirroring `PublicFavouritesDto`, in the order their owner arranged: those
 * placed by hand first, then the rest most recent first (`docs/decisions/0064-*`).
 */
export interface PublicFavourites {
    userName: string;
    games: GameRefDto[];
}

export interface PublicActivity {
    /**
     * Their earliest recorded status change, or null when they have none. Not a join date — no
     * such column exists — so the page says "tracking games here since", which is what it means.
     * Never a playthrough's date either (ADR 0047): an imported library nobody has moved since has
     * none, and still has games, which is why null alone does not mean "nothing tracked".
     */
    trackingSince: string | null;
    /** The same months the owner's page shows, so they can begin before `trackingSince`. */
    months: ActivityMonth[];
    currentStreakMonths: number;
    longestStreakMonths: number;
}

/** Hours logged, without the per-platform breakdown the owner's own page shows. */
export interface PublicPlaytime {
    playthroughs: number;
    totalMinutes: number;
    withHours: number;
}

/** One page of somebody's public reviews, mirroring `PublicReviewsDto`. */
export interface PublicReviews {
    userName: string;
    reviews: PublicReview[];
    /** Every public review they have written, so the page can say "1–20 of 47". */
    total: number;
    page: number;
    pageSize: number;
}

export interface PublicReview {
    game: GameDto;
    body: string;
    hasSpoilers: boolean;
    /** The author's own score, on the 1–10 scale. Null when they wrote without scoring. */
    score: number | null;
    createdAt: string;
    updatedAt: string;
}
