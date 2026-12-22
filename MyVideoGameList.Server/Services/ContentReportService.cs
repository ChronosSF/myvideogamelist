using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// Files a reader's report of a published review, a public profile or a published custom list.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only what a reader can see can be reported</b>, decided by the same predicates the public reads use:
/// a public profile, and on it a review marked public and not hidden, or a list that passes
/// <see cref="PublicProfileContent.ProfileLists"/> (ADR 0117), which a curated one does not. Anything else is the same "no",
/// so the endpoint cannot be used to ask whether an id has an account (ADR 0027 §7). The profile is named
/// by its public id, as every public read names it, never by a handle (ADR 0096).
/// </para>
/// <para>
/// <b>One report per reader per thing.</b> Reporting it again replaces the reason and the note, and keeps
/// the first moment, which is the queue's order. The three unique indexes hold that against two requests at
/// once, and the loser of that race is answered as the winner was rather than with a 500. See
/// <c>docs/decisions/0076-*</c>.
/// </para>
/// </remarks>
public class ContentReportService(
    ApplicationDbContext db,
    TimeProvider clock) : IContentReportService
{
    public async Task<bool> ReportAsync(
        string reporterId, ReportInputDto input, CancellationToken cancellationToken = default)
    {
        if (!PublicIdPolicy.IsWellFormed(input.PublicId)) return false;

        // The profile gate in the predicate, as PublicProfileService draws it.
        var subjectId = await db.Users
            .AsNoTracking()
            .Where(u => u.PublicId == input.PublicId && u.ProfileVisibility == ProfileVisibility.Public)
            .Select(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (subjectId is null) return false;

        int? reviewId = null;
        int? listId = null;
        if (input.ListId is { } listPublicId)
        {
            // All three of a list's gates, by the one predicate every public read of a list draws: a list a
            // reader could not have read is not one they can report. Nor is a curated one: its words are the
            // site's, and an answer of its own here would say whose account it sits under (spec §12, §13).
            listId = PublicIdPolicy.IsWellFormed(listPublicId)
                ? await PublicProfileContent.ProfileLists(db)
                    .AsNoTracking()
                    .Where(l => l.UserId == subjectId && l.PublicId == listPublicId)
                    .Select(l => (int?)l.Id)
                    .FirstOrDefaultAsync(cancellationToken)
                : null;

            if (listId is null) return false;
        }
        else if (input.GameId is int gameId)
        {
            // All three gates, as the game page's member reviews draw them: a review a reader could not
            // have read is not one they can report.
            reviewId = await db.Reviews
                .AsNoTracking()
                .Where(r => r.UserId == subjectId
                    && r.Entry.GameId == gameId
                    && r.Visibility == ReviewVisibility.Public
                    && r.HiddenAt == null)
                .Select(r => (int?)r.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (reviewId is null) return false;
        }

        var reason = input.Reason;
        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();

        var existing = await Mine(reporterId, reviewId, listId, subjectId).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            existing.Reason = reason;
            existing.Note = note;
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }

        db.ContentReports.Add(new ContentReport
        {
            UserId = reporterId,
            ReviewId = reviewId,
            CustomListId = listId,
            // A review's or a list's report names it alone: its author is its own, and a second pointer
            // would be a second place to keep in step with it.
            ProfileUserId = reviewId is null && listId is null ? subjectId : null,
            Reason = reason,
            Note = note,
            CreatedAt = clock.GetUtcNow(),
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two of this reader's requests reporting the same thing at once, and the other one's row
            // got in first: the reader has reported it, which is all either request asked. Confirmed by
            // reading again rather than by matching PostgreSQL's error code, as WishlistService does, so
            // that anything else that failed the save still fails.
            db.ChangeTracker.Clear();
            if (await Mine(reporterId, reviewId, listId, subjectId).AnyAsync(cancellationToken)) return true;
            throw;
        }

        return true;
    }

    /// <summary>This reader's report of this review or this list, or of this profile when there is neither.</summary>
    private IQueryable<ContentReport> Mine(string reporterId, int? reviewId, int? listId, string subjectId) =>
        reviewId is int review
            ? db.ContentReports.Where(r => r.UserId == reporterId && r.ReviewId == review)
            : listId is int list
                ? db.ContentReports.Where(r => r.UserId == reporterId && r.CustomListId == list)
                : db.ContentReports.Where(r => r.UserId == reporterId && r.ProfileUserId == subjectId);
}
