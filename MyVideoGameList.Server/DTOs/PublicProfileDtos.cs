namespace MyVideoGameList.Server.DTOs;

/// <summary>
/// One user's public page, as anybody on the internet may read it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every field here is chosen, not inherited.</b> <c>PublicProfileService</c> builds this from
/// the same <see cref="UserStatsDto"/> the owner's own profile is built from, but it copies the
/// parts across one at a time rather than handing the whole thing over. That is the entire reason
/// this type exists: returning <see cref="UserStatsDto"/> directly would mean that every figure
/// ever added to the private profile becomes public on the day it is added, by nobody's decision.
/// A field reaches this document only when somebody writes it into this record.
/// </para>
/// <para>
/// What is deliberately absent: the email address, the account id (the public id is a different value
/// made to be shown, ADR 0096), anything from the wishlist
/// beyond its size, the per-platform breakdown of hours, and the time-to-finish median. The first
/// two are identity rather than activity; the rest are figures about how somebody spends their
/// evenings that are interesting to their owner and nobody else's business.
/// </para>
/// <para>
/// Nothing here needs a game's title or cover, which is what lets the profile render when IGDB is
/// down — the reviews, which do need them, are a separate request for exactly that reason. See
/// <c>docs/decisions/0027-usernames-and-public-profiles.md</c>.
/// </para>
/// </remarks>
/// <param name="PublicId">
/// The half of the page's address that is looked up and never changes (ADR 0096), so that the page
/// can build its own canonical address from what it was answered with.
/// </param>
/// <param name="UserName">
/// As stored, so the page shows the capitalisation its owner chose rather than whatever the
/// visitor happened to type into the URL. The other half of the address, which a page under any other
/// name redirects to.
/// </param>
/// <param name="DisplayName">
/// The name they are shown by, or null. Published because it exists to be: the owner wrote it for
/// this page. It is shown beside <paramref name="UserName"/> and never instead of it, since the handle
/// is what says whose page this is (ADR 0027).
/// </param>
/// <param name="AvatarUrl">
/// Their picture's address, or null for the handle's initial. The reader's browser loads it from its
/// host, which is always one of a short list (ADR 0056).
/// </param>
/// <param name="Bio">
/// What they wrote about themselves, as plain text, or null. Published for the display name's reason.
/// </param>
/// <param name="Library">
/// The owner's own figures, except <see cref="LibraryStatsDto.Recorded"/>, which here counts only the
/// entries holding something this page shows: a status, a score, a playthrough or a published review.
/// One holding nothing but notes, an ownership, tags or a private review is the owner's alone, and is
/// not counted, so that no private act moves a public number (#346).
/// </param>
/// <param name="Reviews">
/// How many public reviews this user has written — the count the page needs before it fetches any
/// of them, and the number that decides whether the section appears at all.
/// </param>
/// <param name="Favourites">
/// How many favourites they have, for the same two reasons. Published because a favourite is the
/// one thing on the axis made to be shown to other people — see ADR 0029 for why that is not true of
/// the wishlist, whose size is all that appears here.
/// </param>
/// <param name="Listed">
/// Whether the sitemap lists this profile, which it does when there is something on it: an entry
/// <paramref name="Library"/> counts, a favourite, or a published list that holds a game. The page marks itself <c>noindex</c> when it is
/// not, from this and nothing else, so that the two cannot disagree (ADR 0036 §4). It is the answer
/// of <c>PublicProfileContent.ListedProfiles</c>, the query the sitemap runs, and says nothing the
/// figures beside it do not already say.
/// </param>
/// <param name="Lists">
/// How many custom lists the owner has published that a reader may see (ADR 0117): the count that decides
/// whether the section appears, as the favourites' does. The lists themselves are a request of their own.
/// </param>
public record PublicProfileDto(
    string PublicId,
    string UserName,
    string? DisplayName,
    string? AvatarUrl,
    string? Bio,
    PublicActivityDto Activity,
    LibraryStatsDto Library,
    ScoreStatsDto Scores,
    PublicPlaytimeDto Playtime,
    int Reviews,
    int Favourites,
    bool Listed,
    int Lists);

/// <summary>
/// What the user has done over the last year, and for how long they have been doing it.
/// </summary>
/// <param name="TrackingSince">
/// Their earliest recorded status change, or null when they have none. Not a join date: no such
/// column exists, and inventing one for accounts that predate it would be inventing a fact. What
/// this says — "has been tracking games here since June" — is true and is derived from the log.
/// Never a playthrough's date either, which says when a game was played and not when anybody began
/// tracking here (ADR 0047), so an imported library with no status change since has none.
/// </param>
/// <param name="Months">
/// The same months <c>ActivityStatsDto</c> carries, trimmed by the server to the earliest record —
/// which can be a playthrough's date before <paramref name="TrackingSince"/>. Counts and nothing
/// else: a playthrough's dates reach this document only as the month a game was counted in, never
/// as a date, a game or a duration, which is the same kind of figure the months always published.
/// </param>
public record PublicActivityDto(
    DateTimeOffset? TrackingSince,
    IReadOnlyList<ActivityMonthDto> Months,
    int CurrentStreakMonths,
    int LongestStreakMonths);

/// <summary>
/// Hours logged, as three numbers and no breakdown.
/// </summary>
/// <remarks>
/// The per-platform split is left out rather than trimmed on the client. It would also need the
/// public page to resolve platform ids to names, which the owner's own page does from the lists it
/// has already loaded and a public reader has not.
/// </remarks>
public record PublicPlaytimeDto(int Playthroughs, int TotalMinutes, int WithHours);

/// <summary>
/// A page of one user's public reviews.
/// </summary>
/// <remarks>
/// Separate from <see cref="PublicProfileDto"/> because this is the half that needs IGDB. Folding
/// the two together would mean a third party being down took out a page made almost entirely of
/// our own data.
/// </remarks>
/// <param name="Total">
/// Every public review they have written, not just this page — what "1-20 of 47" needs.
/// </param>
public record PublicReviewsDto(
    string UserName,
    IReadOnlyList<PublicReviewDto> Reviews,
    int Total,
    int Page,
    int PageSize);

/// <summary>
/// One review, with the game it is about and the score its author gave that game.
/// </summary>
/// <remarks>
/// The score comes from the entry rather than from the review, because that is where it lives
/// (ADR 0019) — and it is included here because a review beside a score is the pair a reader wants.
/// It is on the 1-10 scale the user entered it on; the client renders it as stars, which is what
/// stars are for (ADR 0021).
/// </remarks>
/// <param name="Score">Null when the author wrote about the game without scoring it.</param>
public record PublicReviewDto(
    GameDto Game,
    string Body,
    bool HasSpoilers,
    short? Score,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// One user's favourite games, as their public profile shows them.
/// </summary>
/// <remarks>
/// <para>
/// A request of its own, like the reviews, because this is another half that needs IGDB: the covers
/// and titles. The profile document carries only the count, so an outage costs the covers and not the
/// page.
/// </para>
/// <para>
/// <see cref="GameRefDto"/> rather than <see cref="GameDto"/>: a showcase is a row of covers that
/// link to their game pages, and the server-rendered profile has no use for every score and platform
/// of each. It does not say when each became a favourite either: the dates are the owner's data rather
/// than part of the showcase.
/// </para>
/// <para>
/// The order is the one the owner arranged (ADR 0064), carried by the order of <c>Games</c> and by
/// nothing else: the positions behind it are numbers for the owner's client to plan moves with, as
/// the dates are the owner's data, and a reader needs neither to see a row in its order.
/// </para>
/// </remarks>
public record PublicFavouritesDto(string UserName, IReadOnlyList<GameRefDto> Games);
