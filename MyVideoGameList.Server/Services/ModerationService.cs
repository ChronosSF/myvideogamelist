using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Services.Edge;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// What readers reported, and what an admin may do about it: hide a review or a custom list, clear a
/// profile's display name, picture or bio, or dismiss the reports.
/// </summary>
/// <remarks>
/// <para>
/// <b>An admin withdraws publication and never writes a member's words.</b> Every write here is one the
/// member could have made, or undone, themselves: a review's <see cref="Review.HiddenAt"/> or a list's
/// <see cref="CustomList.HiddenAt"/>, set or cleared,
/// and three of the account's columns set to null, as the owner's own blank sets them. That is the whole of
/// what ADR 0076 adds to 0042's "reference data, never a member's".
/// </para>
/// <para>
/// <b>It selects only what a reader reported, and what was hidden.</b> No list of members, no search: a
/// member's words reach the admin page because somebody put them in front of it (0051 §2, as amended). The
/// reporter is never in what it returns.
/// </para>
/// <para>
/// <b>Acting answers every report of the thing, and answering a report deletes it</b>, in the same save as
/// the act: once answered nothing reads it. A hidden review and a cleared field are withdrawals, so each
/// takes the profile off the edge after it commits, through <see cref="ProfileWithdrawals"/> (0058 §1, as
/// amended).
/// </para>
/// </remarks>
public class ModerationService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    IGameCacheService gameCache,
    ProfileWithdrawals withdrawals,
    TimeProvider clock) : IModerationService
{
    /// <summary>
    /// How many of each list one read returns. A page one admin works through, and a bound on the read
    /// whatever a script has reported.
    /// </summary>
    internal const int PageSize = 50;

    /// <summary>
    /// How many times a hide or an answer to reports is tried when a report it read goes before it saves.
    /// Each try reads again, so the second finds what the first could not; a third that still fails is
    /// something else, and is let fail.
    /// </summary>
    internal const int Attempts = 3;

    public async Task<ModerationQueueDto> GetQueueAsync(CancellationToken cancellationToken = default)
    {
        var (reviews, reviewsTotal) = await ReportedReviewsAsync(cancellationToken);
        var (profiles, profilesTotal) = await ReportedProfilesAsync(cancellationToken);
        var (hidden, hiddenTotal) = await HiddenReviewsAsync(cancellationToken);
        var (lists, listsTotal) = await ReportedListsAsync(cancellationToken);
        var (hiddenLists, hiddenListsTotal) = await HiddenListsAsync(cancellationToken);

        var titles = await TitlesAsync(
            reviews.Select(r => r.GameId).Concat(hidden.Select(h => h.GameId)), cancellationToken);

        return new ModerationQueueDto(
            reviews.Select(r => r with { GameTitle = titles.GetValueOrDefault(r.GameId) }).ToList(),
            reviewsTotal,
            profiles,
            profilesTotal,
            hidden.Select(h => h with { GameTitle = titles.GetValueOrDefault(h.GameId) }).ToList(),
            hiddenTotal,
            lists,
            listsTotal,
            hiddenLists,
            hiddenListsTotal);
    }

    /// <summary>The custom lists with open reports, the one reported longest ago first (ADR 0117).</summary>
    private async Task<(List<ReportedListDto>, int)> ReportedListsAsync(CancellationToken cancellationToken)
    {
        var reported = db.ContentReports.AsNoTracking().Where(r => r.CustomListId != null);
        var total = await reported.Select(r => r.CustomListId).Distinct().CountAsync(cancellationToken);
        if (total == 0) return ([], 0);

        var ids = await reported
            .GroupBy(r => r.CustomListId)
            .Select(g => new { ListId = g.Key, First = g.Min(r => r.CreatedAt) })
            .OrderBy(g => g.First)
            .ThenBy(g => g.ListId)
            .Take(PageSize)
            .Select(g => g.ListId)
            .ToListAsync(cancellationToken);

        var reports = await ReportsOf(reported.Where(r => ids.Contains(r.CustomListId)), r => r.CustomListId!.Value, cancellationToken);

        var rows = await db.CustomLists
            .AsNoTracking()
            .Where(l => ids.Contains(l.Id))
            .Select(l => new
            {
                l.Id,
                l.PublicId,
                OwnerPublicId = l.User.PublicId,
                l.User.UserName,
                l.User.DisplayName,
                l.Name,
                l.Description,
                // What a reader would see now, by the three gates every public read of a list draws.
                Published = l.Visibility == CustomListVisibility.Public
                    && l.User.ProfileVisibility == ProfileVisibility.Public
                    && l.HiddenAt == null,
            })
            .ToDictionaryAsync(l => l.Id, cancellationToken);

        var notes = (await CustomListService.InListOrder(db.CustomListItems
                    .AsNoTracking()
                    .Where(i => ids.Contains(i.CustomListId) && i.Note != null))
                .Select(i => new { i.CustomListId, i.Note })
                .ToListAsync(cancellationToken))
            .GroupBy(i => i.CustomListId)
            .ToDictionary(g => g.Key, g => g.Select(i => i.Note!).ToList());

        // In the queue's order. A list deleted since the reports were read has taken them with it.
        var items = ids
            .Select(id => id is int key && rows.TryGetValue(key, out var l)
                ? new ReportedListDto(
                    l.PublicId, l.OwnerPublicId, l.UserName!, l.DisplayName, l.Name, l.Description,
                    notes.GetValueOrDefault(l.Id) ?? [], l.Published, reports.GetValueOrDefault(l.Id) ?? [])
                : null)
            .OfType<ReportedListDto>()
            .ToList();

        return (items, total);
    }

    /// <summary>
    /// The members' hidden custom lists, the one hidden last first. The site's own are the Curated lists card's,
    /// which hides and shows them, so that each is in one place.
    /// </summary>
    private async Task<(List<HiddenListDto>, int)> HiddenListsAsync(CancellationToken cancellationToken)
    {
        var hidden = db.CustomLists.AsNoTracking().Where(l => l.HiddenAt != null && !l.IsCurated);
        var total = await hidden.CountAsync(cancellationToken);
        if (total == 0) return ([], 0);

        var items = await hidden
            .OrderByDescending(l => l.HiddenAt)
            .ThenByDescending(l => l.Id)
            .Take(PageSize)
            .Select(l => new HiddenListDto(
                l.PublicId, l.User.PublicId, l.User.UserName!, l.Name, l.Description, l.HiddenAt!.Value))
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    /// <summary>The reviews with open reports, the one reported longest ago first.</summary>
    private async Task<(List<ReportedReviewDto>, int)> ReportedReviewsAsync(CancellationToken cancellationToken)
    {
        var reported = db.ContentReports.AsNoTracking().Where(r => r.ReviewId != null);
        var total = await reported.Select(r => r.ReviewId).Distinct().CountAsync(cancellationToken);
        if (total == 0) return ([], 0);

        var ids = await reported
            .GroupBy(r => r.ReviewId)
            .Select(g => new { ReviewId = g.Key, First = g.Min(r => r.CreatedAt) })
            .OrderBy(g => g.First)
            .ThenBy(g => g.ReviewId)
            .Take(PageSize)
            .Select(g => g.ReviewId)
            .ToListAsync(cancellationToken);

        var reports = await ReportsOf(reported.Where(r => ids.Contains(r.ReviewId)), r => r.ReviewId!.Value, cancellationToken);

        var rows = await db.Reviews
            .AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new
            {
                r.Id,
                r.User.PublicId,
                r.User.UserName,
                r.User.DisplayName,
                r.Entry.GameId,
                r.Body,
                r.HasSpoilers,
                // What a reader would see now, by the three gates every public read draws.
                Published = r.Visibility == ReviewVisibility.Public
                    && r.User.ProfileVisibility == ProfileVisibility.Public
                    && r.HiddenAt == null,
            })
            .ToDictionaryAsync(r => r.Id, cancellationToken);

        // In the queue's order, which the dictionary does not keep. A review deleted since the reports were
        // read has taken them with it, and is left out.
        var items = ids
            .Select(id => id is int key && rows.TryGetValue(key, out var r)
                ? new ReportedReviewDto(
                    r.Id, r.PublicId, r.UserName!, r.DisplayName, r.GameId, null, r.Body, r.HasSpoilers, r.Published,
                    reports.GetValueOrDefault(r.Id) ?? [])
                : null)
            .OfType<ReportedReviewDto>()
            .ToList();

        return (items, total);
    }

    /// <summary>The profiles with open reports, the one reported longest ago first.</summary>
    private async Task<(List<ReportedProfileDto>, int)> ReportedProfilesAsync(CancellationToken cancellationToken)
    {
        var reported = db.ContentReports.AsNoTracking().Where(r => r.ProfileUserId != null);
        var total = await reported.Select(r => r.ProfileUserId).Distinct().CountAsync(cancellationToken);
        if (total == 0) return ([], 0);

        var ids = await reported
            .GroupBy(r => r.ProfileUserId)
            .Select(g => new { AccountId = g.Key, First = g.Min(r => r.CreatedAt) })
            .OrderBy(g => g.First)
            .ThenBy(g => g.AccountId)
            .Take(PageSize)
            .Select(g => g.AccountId)
            .ToListAsync(cancellationToken);

        var reports = await ReportsOf(reported.Where(r => ids.Contains(r.ProfileUserId)), r => r.ProfileUserId!, cancellationToken);

        var accounts = await db.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                u.PublicId,
                u.UserName,
                u.DisplayName,
                u.AvatarUrl,
                u.Bio,
                Published = u.ProfileVisibility == ProfileVisibility.Public,
            })
            .ToDictionaryAsync(u => u.Id, cancellationToken);

        var items = ids
            .Select(id => id is not null && accounts.TryGetValue(id, out var u)
                ? new ReportedProfileDto(
                    u.Id, u.PublicId, u.UserName!, u.DisplayName, u.AvatarUrl, u.Bio, u.Published,
                    reports.GetValueOrDefault(u.Id) ?? [])
                : null)
            .OfType<ReportedProfileDto>()
            .ToList();

        return (items, total);
    }

    /// <summary>Every report among these, by what it reports, each thing's oldest first.</summary>
    private static async Task<Dictionary<TKey, List<ReportDto>>> ReportsOf<TKey>(
        IQueryable<ContentReport> reports, Func<ContentReport, TKey> subject, CancellationToken cancellationToken)
        where TKey : notnull =>
        (await reports
            .OrderBy(r => r.CreatedAt)
            .ThenBy(r => r.Id)
            .ToListAsync(cancellationToken))
        .GroupBy(subject)
        .ToDictionary(g => g.Key, g => g.Select(r => new ReportDto(r.Reason, r.Note, r.CreatedAt)).ToList());

    /// <summary>The hidden reviews, the one hidden last first.</summary>
    private async Task<(List<HiddenReviewDto>, int)> HiddenReviewsAsync(CancellationToken cancellationToken)
    {
        var hidden = db.Reviews.AsNoTracking().Where(r => r.HiddenAt != null);
        var total = await hidden.CountAsync(cancellationToken);
        if (total == 0) return ([], 0);

        var items = await hidden
            .OrderByDescending(r => r.HiddenAt)
            .ThenByDescending(r => r.Id)
            .Take(PageSize)
            .Select(r => new HiddenReviewDto(
                r.Id, r.User.PublicId, r.User.UserName!, r.Entry.GameId, null, r.Body, r.HasSpoilers, r.HiddenAt!.Value))
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    /// <summary>
    /// What the game cache calls each game, for the admin to recognise it by. Games somebody already wrote
    /// about, so through the cache rather than IGDB (ADR 0035), and a game it has nothing for is shown by
    /// its id rather than holding up the queue.
    /// </summary>
    private async Task<Dictionary<int, string>> TitlesAsync(IEnumerable<int> gameIds, CancellationToken cancellationToken)
    {
        var ids = gameIds.Distinct().ToList();
        if (ids.Count == 0) return [];

        return (await gameCache.GetGamesAsync(ids, cancellationToken)).ToDictionary(g => g.Id, g => g.Title);
    }

    public async Task<bool> HideReviewAsync(int reviewId, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            var review = await db.Reviews.FirstOrDefaultAsync(r => r.Id == reviewId, cancellationToken);
            if (review is null) return false;

            var reports = await db.ContentReports.Where(r => r.ReviewId == reviewId).ToListAsync(cancellationToken);
            var hiding = review.HiddenAt is null;

            // An admin acts from a report (ADR 0076 §3), and the endpoint holds that, not only the page that
            // lists nothing else: a review nobody has an open report of is not hidden. One already hidden is
            // hidden again, which changes nothing and answers whatever was reported since.
            if (hiding && reports.Count == 0) return false;

            if (hiding) review.HiddenAt = clock.GetUtcNow();

            // Answered by the act, in the same save.
            db.ContentReports.RemoveRange(reports);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < Attempts)
            {
                // A row this read went before the save, which rolled the whole save back: its author deleted
                // the review, which took its reports with it, or a report went with its reporter's account
                // or to a second tab. Read again and decide again. Only the columns this changes are written,
                // so an edit by its author in between is not a conflict, and keeps its words with the hide.
                db.ChangeTracker.Clear();
                continue;
            }

            // Decided by nothing else it read, as the deletes are (0058 §1): its author can publish it
            // between the read above and the save, and a review has no stamp to refuse the save on. A hide is
            // rare, so the cost is a path where it was private. Asked of the profile after the commit,
            // without the request's token.
            if (hiding) await withdrawals.ReviewWithdrawnAsync(review.UserId, ReviewWithdrawal.Hidden);

            return true;
        }
    }

    public async Task<bool> ShowReviewAsync(int reviewId, CancellationToken cancellationToken = default)
    {
        var review = await db.Reviews.FirstOrDefaultAsync(r => r.Id == reviewId && r.HiddenAt != null, cancellationToken);
        if (review is null) return false;

        review.HiddenAt = null;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }

        // Shown again publishes, under whatever gates its author has set, and waits out the edge's window
        // like any new review: nothing was taken back, so nothing is sent.
        return true;
    }

    public async Task DismissReviewReportsAsync(int reviewId, CancellationToken cancellationToken = default) =>
        await DeleteAsync(db.ContentReports.Where(r => r.ReviewId == reviewId), cancellationToken);

    public async Task<ProfileClear> ClearProfileAsync(
        string accountId, ClearProfileDto fields, CancellationToken cancellationToken = default)
    {
        var account = await users.FindByIdAsync(accountId);
        if (account is null) return ProfileClear.NotFound;

        // From a report, as a hide is: the endpoint clears nothing nobody has an open report of.
        if (!await db.ContentReports.AnyAsync(r => r.ProfileUserId == accountId, cancellationToken))
            return ProfileClear.NotFound;

        // Decided from the state before the save, as the owner's own save decides it (ADR 0056 §8): only a
        // value the page has shown can be taken back.
        // The name and the picture are drawn on every published list's page too; the bio is not (ADR 0117).
        var besideHandle = (fields.DisplayName && account.DisplayName is not null)
            || (fields.AvatarUrl && account.AvatarUrl is not null);
        var takesBack = besideHandle || (fields.Bio && account.Bio is not null);

        if (fields.DisplayName) account.DisplayName = null;
        if (fields.AvatarUrl) account.AvatarUrl = null;
        if (fields.Bio) account.Bio = null;

        // Through UserManager, as the owner's save goes, so the account's concurrency stamp refuses a clear
        // over a row its owner saved since it was read (0058 §3) rather than writing their old values back
        // over their new ones. The stamp moves; the security stamp does not, so nobody is signed out. The
        // account alone is in this save, so a concurrency failure means the owner saved, and nothing else.
        var saved = await users.UpdateAsync(account);
        if (!saved.Succeeded)
        {
            db.ChangeTracker.Clear();
            return saved.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure))
                ? ProfileClear.Conflict
                : throw new InvalidOperationException(
                    $"Clearing account {accountId}'s profile failed: {string.Join(" ", saved.Errors.Select(e => e.Code))}");
        }

        // Sent once the clear has committed, and before the reports are answered, so that a failure answering
        // them cannot keep what was cleared at the edge.
        if (takesBack && account.ProfileVisibility == ProfileVisibility.Public)
            await withdrawals.ProfileDetailsClearedAsync(account.Id, account.PublicId, besideHandle);

        // Answered by the act, in a save of their own after it, with the dismissal's retry: a report that
        // went with its reporter's account would otherwise roll the clear back and pass for the owner's save.
        await DeleteAsync(db.ContentReports.Where(r => r.ProfileUserId == accountId), cancellationToken);

        return ProfileClear.Cleared;
    }

    public async Task DismissProfileReportsAsync(string accountId, CancellationToken cancellationToken = default) =>
        await DeleteAsync(db.ContentReports.Where(r => r.ProfileUserId == accountId), cancellationToken);

    public async Task<bool> HideListAsync(string listId, CancellationToken cancellationToken = default)
    {
        if (!PublicIdPolicy.IsWellFormed(listId)) return false;

        for (var attempt = 1; ; attempt++)
        {
            var list = await db.CustomLists.FirstOrDefaultAsync(l => l.PublicId == listId, cancellationToken);
            if (list is null) return false;

            var reports = await db.ContentReports.Where(r => r.CustomListId == list.Id).ToListAsync(cancellationToken);
            var hiding = list.HiddenAt is null;

            // From a report, as a review's hide is (ADR 0076 §3): a list nobody has an open report of is not hidden.
            // That rule keeps an admin off a member's words until a reader asks. A curated list's words are the
            // site's and nobody can report one, so an admin hides it when they see fit (ADR 0118 §7).
            if (hiding && reports.Count == 0 && !list.IsCurated) return false;

            if (hiding) list.HiddenAt = clock.GetUtcNow();
            db.ContentReports.RemoveRange(reports);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < Attempts)
            {
                // Its owner deleted it, or a report went with its reporter, between the read and the save, which
                // rolled the whole save back: read again and decide again, as a review's hide does.
                db.ChangeTracker.Clear();
                continue;
            }

            // Whatever it was when this read it, as a review's hide: its owner can publish it in between.
            if (hiding) await withdrawals.ListWithdrawnAsync(list, ListWithdrawal.Hidden);

            return true;
        }
    }

    public async Task<bool> ShowListAsync(string listId, CancellationToken cancellationToken = default)
    {
        if (!PublicIdPolicy.IsWellFormed(listId)) return false;

        var list = await db.CustomLists.FirstOrDefaultAsync(l => l.PublicId == listId && l.HiddenAt != null, cancellationToken);
        if (list is null) return false;

        list.HiddenAt = null;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }

        // Shown again publishes, under its owner's gates, and waits out the edge's window: nothing was taken back.
        return true;
    }

    public async Task DismissListReportsAsync(string listId, CancellationToken cancellationToken = default) =>
        await DeleteAsync(db.ContentReports.Where(r => r.CustomList != null && r.CustomList.PublicId == listId), cancellationToken);

    /// <summary>
    /// Deletes the reports a dismissal answers. Loaded and removed rather than deleted by one statement,
    /// because there are a handful and the tests run on a provider that has no set-based delete.
    /// </summary>
    /// <remarks>
    /// A report that went before the save, with its reporter's account or to a second tab, rolls the whole
    /// save back and leaves the others open, so the dismissal reads them again and deletes what is left
    /// rather than answering a success it did not have.
    /// </remarks>
    private async Task DeleteAsync(IQueryable<ContentReport> reports, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var open = await reports.ToListAsync(cancellationToken);
            if (open.Count == 0) return;

            db.ContentReports.RemoveRange(open);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt < Attempts)
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}
