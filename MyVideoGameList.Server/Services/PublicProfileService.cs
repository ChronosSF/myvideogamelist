using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// The public half of a profile: what a user has published, read by its public id (ADR 0096).
/// </summary>
/// <remarks>
/// <para>
/// The figures are not recomputed here. <see cref="IStatsService"/> already derives all of them
/// from the user's own rows, and a second aggregation over the same tables is a second answer
/// waiting to disagree with the first — a public profile claiming a different completion rate from
/// the one its owner is looking at would be worse than having no public profile. What this class
/// adds is the visibility gate and the choice of which figures cross it.
/// </para>
/// <para>
/// <b>Two gates, and the narrower always wins.</b> The account's
/// <see cref="ApplicationUser.ProfileVisibility"/> decides whether there is a page at all;
/// <see cref="Review.Visibility"/> decides which reviews appear on it. A public review by somebody
/// whose profile is private is visible to nobody, which is the only reading of the two settings
/// that does not surprise the person who set them.
/// </para>
/// </remarks>
public class PublicProfileService(
    ApplicationDbContext db,
    IStatsService stats,
    IGameCacheService gameCache) : IPublicProfileService
{
    /// <summary>
    /// How many reviews one page carries. Long-form text, so the page is short.
    /// </summary>
    internal const int ReviewsPerPage = 20;

    public async Task<PublicProfileDto?> GetProfileAsync(
        string publicId, CancellationToken cancellationToken = default)
    {
        var user = await FindPublicAsync(publicId, cancellationToken);
        if (user is null) return null;

        var figures = await stats.GetStatsAsync(user.Id, cancellationToken);

        // The one figure the stats service counts differently: the owner's own counts every entry,
        // and this only the entries holding something this page shows. A game with nothing on it
        // but notes, an ownership, tags or a private review is nobody else's business, and counting
        // it would let a private act move this number (#346).
        var recorded = await PublicProfileContent.ShownEntries(db)
            .CountAsync(e => e.UserId == user.Id, cancellationToken);

        // Asked of the sitemap's own query rather than worked out from the counts, so that the page
        // and the sitemap cannot come to disagree about which profiles are worth indexing.
        var listed = await PublicProfileContent.ListedProfiles(db)
            .AnyAsync(u => u.Id == user.Id, cancellationToken);

        // The one figure the stats service has no reason to know about: a review is nothing to do
        // with tracking, and the private profile counts none of them.
        var reviews = await PublicProfileContent.PublishedReviews(db)
            .CountAsync(r => r.UserId == user.Id, cancellationToken);

        // Nor about favourites, which are an axis of their own rather than a figure about tracking.
        var favourites = await db.UserFavourites
            .AsNoTracking()
            .CountAsync(f => f.UserId == user.Id, cancellationToken);

        // Nor about custom lists: the published ones the page shows, so none of the site's own (spec §13).
        var lists = await PublicProfileContent.ProfileLists(db)
            .AsNoTracking()
            .CountAsync(l => l.UserId == user.Id, cancellationToken);

        // Copied across field by field on purpose — see PublicProfileDto for why this is not a
        // cast, a mapper or a subset attribute. The three things the owner wrote about themselves
        // come straight off the account row, as the handle does: nothing else is read to show them.
        return new PublicProfileDto(
            PublicId: user.PublicId,
            UserName: user.UserName!,
            DisplayName: user.DisplayName,
            AvatarUrl: user.AvatarUrl,
            Bio: user.Bio,
            Activity: new PublicActivityDto(
                figures.Activity.LogStartedAt,
                figures.Activity.Months,
                figures.Activity.CurrentStreakMonths,
                figures.Activity.LongestStreakMonths),
            Library: new LibraryStatsDto(
                figures.Library.Tracked,
                recorded,
                figures.Library.Wishlisted,
                figures.Library.ByStatus,
                figures.Library.CompletionRate),
            Scores: figures.Scores,
            Playtime: new PublicPlaytimeDto(
                figures.Playtime.Playthroughs,
                figures.Playtime.TotalMinutes,
                figures.Playtime.WithHours),
            Reviews: reviews,
            Favourites: favourites,
            Listed: listed,
            Lists: lists);
    }

    public async Task<PublicFavouritesDto?> GetFavouritesAsync(
        string publicId, CancellationToken cancellationToken = default)
    {
        var user = await FindPublicAsync(publicId, cancellationToken);
        if (user is null) return null;

        // Scoped on the favourite's own UserId, in the predicate — the same boundary the reviews
        // draw — and in the order the owner's own page reads them, which is the one they arranged:
        // a showcase is made to be shown, and the order is part of what it shows (ADR 0064). Only
        // the order crosses; the positions themselves, like the dates, stay the owner's.
        var gameIds = await FavouriteService.InShowcaseOrder(db.UserFavourites
                .AsNoTracking()
                .Where(f => f.UserId == user.Id))
            .Select(f => f.GameId)
            .ToListAsync(cancellationToken);

        if (gameIds.Count == 0) return new PublicFavouritesDto(user.UserName!, []);

        var games = (await gameCache.GetGamesAsync(gameIds, cancellationToken))
            .ToDictionary(g => g.Id);

        // A game IGDB no longer returns is dropped, as a review of one is. The profile's count still
        // includes it, because the count is about what the user chose.
        return new PublicFavouritesDto(
            user.UserName!,
            gameIds
                .Where(games.ContainsKey)
                .Select(id => new GameRefDto(id, games[id].Title, games[id].CoverImageUrl))
                .ToList());
    }

    public async Task<PublicReviewsDto?> GetReviewsAsync(
        string publicId, int page, CancellationToken cancellationToken = default)
    {
        var user = await FindPublicAsync(publicId, cancellationToken);
        if (user is null) return null;

        // Scoped on the review's own UserId and on its own visibility, in the query rather than
        // filtered afterwards: this is the authorization boundary and it belongs where it can be
        // read, which for the visibility is PublishedReviews, named for it. A review an admin hid is
        // published nowhere, whatever its author chose (ADR 0076). The same reviews the profile
        // counts, and the same that make an entry count on it.
        var published = PublicProfileContent.PublishedReviews(db)
            .AsNoTracking()
            .Where(r => r.UserId == user.Id);

        var total = await published.CountAsync(cancellationToken);

        // The page number arrives validated to be positive, not to be small: int.MaxValue is a
        // legal page, and multiplying it by the page size overflows into a negative offset that
        // PostgreSQL refuses. Computed wide, and a page past the end is answered here — without
        // the query, and without the IGDB call — as the empty page it is.
        var wanted = Math.Max(page, 1);
        var offset = (long)(wanted - 1) * ReviewsPerPage;

        if (offset >= total)
            return new PublicReviewsDto(user.UserName!, [], total, wanted, ReviewsPerPage);

        var rows = await published
            // Most recently written or rewritten first, with the key as a tie-break so a page
            // boundary does not depend on the order the database happens to return rows in.
            .OrderByDescending(r => r.UpdatedAt)
            .ThenByDescending(r => r.Id)
            .Skip((int)offset)
            .Take(ReviewsPerPage)
            .Select(r => new
            {
                r.Entry.GameId,
                r.Body,
                r.HasSpoilers,
                // The author's score, which lives on the entry rather than on the review.
                r.Entry.Score,
                r.CreatedAt,
                r.UpdatedAt
            })
            .ToListAsync(cancellationToken);

        var games = rows.Count == 0
            ? []
            : (await gameCache.GetGamesAsync(
                rows.Select(r => r.GameId).Distinct().ToList(), cancellationToken))
                .ToDictionary(g => g.Id);

        // A review of a game IGDB no longer returns is dropped rather than rendered against a
        // blank card, exactly as an entry is in ListService. `Total` still counts it, because the
        // count is about what the user wrote and not about what a third party can still describe.
        var reviews = rows
            .Select(r => games.TryGetValue(r.GameId, out var game)
                ? new PublicReviewDto(game, r.Body, r.HasSpoilers, r.Score, r.CreatedAt, r.UpdatedAt)
                : null)
            .OfType<PublicReviewDto>()
            .ToList();

        return new PublicReviewsDto(user.UserName!, reviews, total, wanted, ReviewsPerPage);
    }

    /// <summary>
    /// How many covers a list's card on the profile shows: a row of them, enough to recognise it by.
    /// </summary>
    internal const int CoversPerList = 4;

    public async Task<PublicCustomListsDto?> GetListsAsync(
        string publicId, CancellationToken cancellationToken = default)
    {
        var user = await FindPublicAsync(publicId, cancellationToken);
        if (user is null) return null;

        // Scoped on the list's own UserId, in the predicate, and through the one predicate every public read
        // of a list draws (spec §6), less the curated, which name nobody (§13). Newest published first; the id breaks a tie, as the browser's cursor will.
        var lists = await PublicProfileContent.ProfileLists(db)
            .AsNoTracking()
            .Where(l => l.UserId == user.Id)
            .OrderByDescending(l => l.PublishedAt)
            .ThenByDescending(l => l.Id)
            .Select(l => new { l.Id, l.PublicId, l.Name, l.Description, l.IsRanked, l.PublishedAt })
            .ToListAsync(cancellationToken);

        if (lists.Count == 0) return new PublicCustomListsDto(user.UserName!, []);

        var ids = lists.Select(l => l.Id).ToList();
        var items = await CustomListService.InListOrder(db.CustomListItems
                .AsNoTracking()
                .Where(i => i.UserId == user.Id && ids.Contains(i.CustomListId)))
            .Select(i => new { i.CustomListId, i.GameId })
            .ToListAsync(cancellationToken);
        var byList = items.GroupBy(i => i.CustomListId).ToDictionary(g => g.Key, g => g.Select(i => i.GameId).ToList());

        // A few more than shown are asked for, so a game the cache cannot describe leaves no gap in the row.
        var wanted = byList.Values.SelectMany(games => games.Take(CoversPerList * 2)).Distinct().ToList();
        var games = wanted.Count == 0
            ? []
            : (await gameCache.GetGamesAsync(wanted, cancellationToken)).ToDictionary(g => g.Id);

        return new PublicCustomListsDto(
            user.UserName!,
            lists
                .Select(l =>
                {
                    var onIt = byList.GetValueOrDefault(l.Id) ?? [];
                    return new PublicCustomListSummaryDto(
                        l.PublicId,
                        l.Name,
                        l.Description,
                        l.IsRanked,
                        // Never null: CK_CustomLists_Published holds a public list to its first publication.
                        l.PublishedAt!.Value,
                        onIt.Count,
                        onIt
                            .Where(games.ContainsKey)
                            .Take(CoversPerList)
                            .Select(id => new GameRefDto(id, games[id].Title, games[id].CoverImageUrl))
                            .ToList());
                })
                .ToList());
    }

    public async Task<PublicCustomListDto?> GetPublishedListAsync(
        string listId, CancellationToken cancellationToken = default)
    {
        // An id that cannot be one is the same 404 as one nobody holds, answered without a query.
        if (!PublicIdPolicy.IsWellFormed(listId)) return null;

        // All three gates and the id in one predicate: a private list, a hidden one and one on a private
        // profile are the same null as an id nobody holds, so the page cannot be used to ask whether a list
        // exists (spec §6). Only the list's id is looked up; its owner is read from it (ADR 0117).
        var list = await PublicProfileContent.PublishedLists(db)
            .AsNoTracking()
            .Where(l => l.PublicId == listId)
            .Select(l => new
            {
                l.Id,
                l.UserId,
                l.PublicId,
                l.Name,
                l.Description,
                l.IsRanked,
                l.PublishedAt,
                l.UpdatedAt,
                // Decided in the query, so that a curated list's owner is never even read (spec §13).
                Owner = l.IsCurated
                    ? null
                    : new PublicCustomListOwnerDto(l.User.PublicId, l.User.UserName!, l.User.DisplayName, l.User.AvatarUrl),
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (list is null) return null;

        var items = await CustomListService.InListOrder(db.CustomListItems
                .AsNoTracking()
                .Where(i => i.UserId == list.UserId && i.CustomListId == list.Id))
            .Select(i => new { i.GameId, i.Note })
            .ToListAsync(cancellationToken);

        var games = items.Count == 0
            ? []
            : (await gameCache.GetGamesAsync(items.Select(i => i.GameId).Distinct().ToList(), cancellationToken))
                .ToDictionary(g => g.Id);

        // A game the cache cannot describe is left out, as a favourite is, and still counted in the total:
        // the count is about what the owner chose, not what a third party can still describe.
        return new PublicCustomListDto(
            list.PublicId,
            list.Name,
            list.Description,
            list.IsRanked,
            list.PublishedAt!.Value,
            list.UpdatedAt,
            list.Owner,
            items.Count,
            items
                .Where(i => games.ContainsKey(i.GameId))
                .Select(i =>
                {
                    var game = games[i.GameId];
                    return new PublicCustomListGameDto(game.Id, game.Title, game.CoverImageUrl, game.ReleaseDate, i.Note);
                })
                .ToList());
    }

    /// <summary>
    /// The account behind a public id, if it has a public profile.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Only the id is looked up, never a name</b> (ADR 0096). It is matched exactly, over the unique
    /// index on the column: an id is lower case, so a spelling in capitals is a string nobody holds. A
    /// string that could not be an id at all is answered without a query, as the same null. A username
    /// that happens to be somebody's id changes nothing, because no name reaches this predicate.
    /// </para>
    /// <para>
    /// The visibility test is part of the same predicate rather than a check on the result.
    /// "Private" and "no such user" are then indistinguishable to the caller by construction, which
    /// is the point: a 403 for one and a 404 for the other would turn this endpoint into a way of
    /// asking whether a given id has an account, which is precisely what somebody with a private
    /// profile has declined to say.
    /// </para>
    /// </remarks>
    private async Task<ApplicationUser?> FindPublicAsync(
        string publicId, CancellationToken cancellationToken)
    {
        if (!PublicIdPolicy.IsWellFormed(publicId)) return null;

        return await db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(
                u => u.PublicId == publicId
                    && u.ProfileVisibility == ProfileVisibility.Public,
                cancellationToken);
    }
}
