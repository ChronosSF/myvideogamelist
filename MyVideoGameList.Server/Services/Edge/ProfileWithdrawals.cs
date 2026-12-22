using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.Services.Edge;

/// <summary>
/// What happened to a review that may take back something a public profile published.
/// </summary>
public enum ReviewWithdrawal
{
    /// <summary>Public until this save, which rewrote it and set it to private.</summary>
    MadePrivate,

    /// <summary>
    /// Public until this save and still public, with different words or a spoiler warning added or
    /// taken off: the edge holds what its author has taken back.
    /// </summary>
    Edited,

    /// <summary>
    /// Deleted, whether or not it was public when the delete read it: another of its author's
    /// requests can publish it between that read and the delete (ADR 0058 §1).
    /// </summary>
    Deleted,

    /// <summary>
    /// Hidden by an admin, on a report, whether or not it was public when the hide read it, for the
    /// reason a delete gives (ADR 0076 §5).
    /// </summary>
    Hidden,
}

/// <summary>
/// What happened to a custom list that may take back something its published page showed (ADR 0117).
/// </summary>
public enum ListWithdrawal
{
    /// <summary>Public until this save, which made it private.</summary>
    MadePrivate,

    /// <summary>Public until this save and still public, under another name, which its address shows.</summary>
    Renamed,

    /// <summary>
    /// Public until this save and still public, with its description or a note rewritten or cleared, or a
    /// game taken off it: the edge holds what its owner has taken back.
    /// </summary>
    Edited,

    /// <summary>Deleted, whether or not it was public when the delete read it, as a review's delete is (ADR 0058 §1).</summary>
    Deleted,

    /// <summary>Hidden by an admin, on a report, whether or not it was public when the hide read it.</summary>
    Hidden,
}

/// <summary>
/// Which writes withdraw something a public profile published, and what each one takes off the
/// edge.
/// </summary>
/// <remarks>
/// <para>
/// A public profile is shared-cacheable for five minutes and servable stale for an hour after
/// that (<c>CACHE_PROFILE</c>, ADR 0027 §10), and so is the profile sitemap file that lists it
/// (ADR 0036 §5). That window is acceptable for content — a new score, a finished game — and not
/// for consent: a profile switched back to private, renamed or deleted, or a review made private,
/// edited or deleted, should stop being served when its owner says so. Those six are the events,
/// with a seventh that can be one of them: everything recorded about a game deleted, which takes
/// its review with it. ADR 0056 adds an eighth on the same argument as an edited review: a display
/// name, an avatar or a bio rewritten or cleared, by its owner or, since ADR 0076, by an admin. And
/// 0076 adds a ninth, a review an admin hid, and 0095 a tenth that is the seventh many times over: a
/// whole library deleted by a start over. ADR 0117 adds a custom list's: made private, renamed, edited
/// (its description, a note, or a game taken off it), deleted, or hidden by an admin. A published list has
/// an address of its own, <c>/list/{listId}</c>, which no profile path reaches, so its own events send its
/// path beside its owner's profile's, whose lists section shows it too, and every event of its owner's that
/// the list's page shows (the profile made private, renamed or deleted, its display name or picture changed
/// or cleared) sends the path of every list the account has published beside the profile's own. Nothing
/// else is. A favourite removed, a score
/// changed, a statistic that moved: those are a profile's content changing, and they keep the
/// window (ADR 0029).
/// </para>
/// <para>
/// <b>Every method is called after the write has committed, and none of them can fail it.</b>
/// Whatever <see cref="IEdgeInvalidator"/> throws is caught and logged here, deliberately: a
/// withdrawal that reached our tables has taken effect for every request that reaches the origin,
/// and refusing it because CloudFront did not answer would turn a stale edge into a consent that
/// cannot be withdrawn at all.
/// </para>
/// <para>
/// Each event is one <see cref="EdgeInvalidation"/>, the account's: the page, its <c>.data</c> URL
/// and, for the three events that change who is listed, the profile sitemap files. The privacy
/// switch, a rename, a deletion and an admin's hide or clear are sent at once; the rest are paced
/// per account, and one CloudFront request may carry several of an account's together. See
/// <c>docs/decisions/0058-a-withdrawal-leaves-the-edge-when-it-is-made.md</c> and <c>0081-*</c>.
/// </para>
/// <para>
/// <b>A class rather than an interface, on purpose.</b> This is where the guarantee that a
/// withdrawal never fails its write lives, so it is not something to swap out; the seam for a test,
/// and for the choice between CloudFront and a log, is <see cref="IEdgeInvalidator"/> underneath it.
/// </para>
/// </remarks>
public sealed class ProfileWithdrawals(
    ApplicationDbContext db,
    IEdgeInvalidator edge,
    ILogger<ProfileWithdrawals> logger)
{
    /// <summary>
    /// Every profile sitemap file: <c>/sitemaps/profiles-1.xml</c>, <c>-2</c> and so on.
    /// </summary>
    /// <remarks>
    /// One path for all of them, since a withdrawal shifts every name after it into a different
    /// file. Not <c>profiles-*.xml</c>: CloudFront honours a <c>*</c> only as the last character
    /// of a path and matches one anywhere else as a literal asterisk, so that path would
    /// invalidate nothing and say nothing about it.
    /// </remarks>
    internal const string ProfileSitemaps = "/sitemaps/profiles-*";

    /// <summary>
    /// Every lists sitemap file, <c>/sitemaps/lists-1.xml</c> and on (ADR 0117). It goes with the owner's
    /// three at-once events, as the profile files do: a list the owner withdraws on its own may be named there
    /// for as long as the file is kept, which costs a crawler one 404 (spec §11).
    /// </summary>
    internal const string ListSitemaps = "/sitemaps/lists-*";

    /// <summary>Every published list at once, for the sweep a task starts with, beside <see cref="EveryProfile"/>.</summary>
    internal const string EveryList = "/list/*";

    /// <summary>
    /// Everything the edge can hold for one published list, under every name it has had: <c>/list/{id}/{name}</c>,
    /// its <c>.data</c> URL and any query string. Only the id is looked up, and every id is
    /// <see cref="PublicIdPolicy.Length"/> characters, so no list's path is the start of another's (ADR 0117).
    /// </summary>
    internal static string List(string listId) => $"/list/{listId}*";

    /// <summary>
    /// Every profile at once, for the one invalidation that is nobody's: the one a task sends as it
    /// starts, to cover whatever a task that died was still holding (ADR 0081 §2).
    /// </summary>
    internal const string EveryProfile = "/u/*";

    /// <summary>
    /// Everything the edge can hold for one profile, under every name it has had:
    /// <c>/u/{id}/{name}</c>, its <c>.data</c> URL, and both again with any query string (ADR 0096). The
    /// redirect every other name answers with is kept by nobody, so there is none to take back.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One wildcard, because the cache key holds <c>page</c> (each page of reviews is its own
    /// document, ADR 0027 §9) and React Router's <c>_routes</c>, and CloudFront invalidates a path
    /// with a query string only when that query string is named or a <c>*</c> stands in for it. A
    /// withdrawn review on page three would otherwise stay there. React Router 8 asks for a document's
    /// data at the same path with <c>.data</c> on the end — <c>/u/{id}/alice.data</c>,
    /// <c>/u/{id}/alice.data?page=2</c>, and <c>/u/{id}/alice/_.data</c> for the trailing-slash form —
    /// so the prefix covers those too (ADR 0058 §2).
    /// </para>
    /// <para>
    /// <b>The name is not in the path, so no name escapes it.</b> Every address of this profile starts
    /// with its id, whatever name follows it: the page under its current name, and under every name it
    /// had before a rename or a change of case. So those are one path, where they were one for each
    /// spelling, and the copies an old name left at the edge are always within reach.
    /// And it covers no other profile: every id is <see cref="PublicIdPolicy.Length"/> characters, which
    /// the column's check holds, so no id is the start of another.
    /// </para>
    /// </remarks>
    internal static string Profile(string publicId) => $"/u/{publicId}*";

    /// <summary>
    /// A public profile switched to anything that is not public. Sent at once, whatever its account
    /// has waiting: the consent act the window was closed for (ADR 0081 §3).
    /// </summary>
    /// <remarks>
    /// With every list the account has published, whose pages it hid with it (ADR 0117). Read after the
    /// commit, as every lookup here is.
    /// </remarks>
    public async Task ProfileMadePrivateAsync(string userId, string publicId) =>
        Send(userId, atOnce: true, "profile made private",
            [Profile(publicId), .. ListPaths(await PublishedListsAsync(userId)), ProfileSitemaps, ListSitemaps]);

    /// <summary>
    /// A public profile moved to a different name, or to the same name in other letter case. The edge
    /// holds the page under the old name, where the origin now answers with a redirect to the new one,
    /// and the sitemap names the old address. The profile's one path covers every name
    /// (<see cref="Profile"/>). Sent at once, since the old name is free for somebody else to claim.
    /// </summary>
    /// <remarks>With every list the account has published, whose pages name it by the old name (ADR 0117).</remarks>
    public async Task ProfileRenamedAsync(string userId, string publicId) =>
        Send(userId, atOnce: true, "profile renamed",
            [Profile(publicId), .. ListPaths(await PublishedListsAsync(userId)), ProfileSitemaps, ListSitemaps]);

    /// <summary>
    /// An account deleted that the edge can hold something of: a public profile, or a list somebody could see.
    /// Sent at once, and nothing for an account with neither.
    /// </summary>
    /// <param name="publicId">Its profile's public id if that profile was public, or null.</param>
    /// <param name="listIds">
    /// The lists of its that were shown, read by <see cref="ShownListsAsync"/> before the delete, since the
    /// delete takes them with it (ADR 0117). An account with a private profile can have some: curated ones
    /// (spec §13).
    /// </param>
    public void AccountDeleted(string userId, string? publicId, IReadOnlyCollection<string> listIds)
    {
        if (publicId is null && listIds.Count == 0) return;

        Send(userId, atOnce: true, "account deleted",
            publicId is null
                ? [.. ListPaths(listIds), ListSitemaps]
                : [Profile(publicId), .. ListPaths(listIds), ProfileSitemaps, ListSitemaps]);
    }

    /// <summary>
    /// A public profile's display name, avatar or bio rewritten or cleared: what its owner wrote
    /// about themselves for the page, taken back as an edited review's words are (ADR 0056). The
    /// sitemap lists names, not what the page says, so it is left alone. Paced with the account's
    /// other withdrawals, since setting a detail and clearing it again can be repeated freely.
    /// </summary>
    /// <param name="besideHandle">
    /// Whether the display name or the picture was taken back, which every published list's page shows beside the
    /// handle, and so sends each one's path too (ADR 0117). A bio is the profile's alone.
    /// </param>
    public async Task ProfileDetailsChangedAsync(string userId, string publicId, bool besideHandle) =>
        Send(userId, atOnce: false, "profile details changed",
            [Profile(publicId), .. await ListPathsIfAsync(userId, besideHandle)]);

    /// <summary>
    /// The same event made by an admin: a display name, picture or bio cleared on a report (ADR 0076).
    /// Sent at once, as ADR 0081 §3 asks of a moderator's withdrawal: the owner cannot repeat an
    /// admin's clear, and what an admin takes down should not wait behind its owner's own loop.
    /// </summary>
    /// <param name="besideHandle">As <see cref="ProfileDetailsChangedAsync"/>'s.</param>
    public async Task ProfileDetailsClearedAsync(string userId, string publicId, bool besideHandle) =>
        Send(userId, atOnce: true, "profile details cleared by an admin",
            [Profile(publicId), .. await ListPathsIfAsync(userId, besideHandle)]);

    /// <summary>
    /// The lists that name this account and that it has published now, by their public ids: public and not
    /// hidden, whatever the profile is, since an owner's event can be the profile going private. One made
    /// private or hidden sent its own path when it was. Not the curated, whose pages show nothing of their
    /// owner, so no event of the owner's but the deletion makes one stale (spec §13.1). Read without the request's token, for the reason
    /// <see cref="ProfileChangedAsync"/> gives, and never failing: a lookup that fails costs the lists'
    /// pages their window at the edge, and is logged.
    /// </summary>
    public Task<IReadOnlyCollection<string>> PublishedListsAsync(string userId) =>
        ListIdsAsync(userId, db.CustomLists
            .Where(l => l.Visibility == CustomListVisibility.Public && l.HiddenAt == null && !l.IsCurated));

    /// <summary>
    /// Every list of an account's that anybody can see now, the curated included: what its deletion takes from
    /// the edge. The predicate every public read draws, so a private profile's own lists are not among them
    /// and its curated ones are. Never failing, as <see cref="PublishedListsAsync"/>.
    /// </summary>
    public Task<IReadOnlyCollection<string>> ShownListsAsync(string userId) =>
        ListIdsAsync(userId, PublicProfileContent.PublishedLists(db));

    private async Task<IReadOnlyCollection<string>> ListIdsAsync(string userId, IQueryable<CustomList> lists)
    {
        try
        {
            return await lists
                .AsNoTracking()
                .Where(l => l.UserId == userId)
                .Select(l => l.PublicId)
                .ToListAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogError(e,
                "Could not read account {UserId}'s published lists for a withdrawal; their pages stay at the edge until their TTL runs out.",
                userId);
            return [];
        }
    }

    private static IEnumerable<string> ListPaths(IEnumerable<string> listIds) => listIds.Select(List);

    private async Task<IEnumerable<string>> ListPathsIfAsync(string userId, bool besideHandle) =>
        besideHandle ? ListPaths(await PublishedListsAsync(userId)) : [];

    /// <summary>
    /// A review made private or edited while it was public, or deleted or hidden by an admin
    /// whatever it was. Invalidates the author's profile if that profile is public now.
    /// </summary>
    /// <remarks>
    /// Paced with the author's other withdrawals, all but the admin's hide, which goes at once
    /// (ADR 0081 §3): the author cannot repeat it, and an abusive review should not wait behind its
    /// author's own loop.
    /// </remarks>
    public Task ReviewWithdrawnAsync(string userId, ReviewWithdrawal withdrawal) =>
        ProfileChangedAsync(
            userId,
            withdrawal switch
            {
                ReviewWithdrawal.MadePrivate => "review made private",
                ReviewWithdrawal.Edited => "review edited",
                ReviewWithdrawal.Hidden => "review hidden by an admin",
                _ => "review deleted",
            },
            atOnce: withdrawal == ReviewWithdrawal.Hidden);

    /// <summary>
    /// A custom list made private, renamed, edited or deleted by its owner, or hidden by an admin. Invalidates
    /// the list's own page, <see cref="List"/>, and its owner's profile, whose lists section shows its name,
    /// description and first covers, if that profile is public now: a list on a private profile serves nothing
    /// to withdraw, and the profile going private sent every list's path. A curated list is shown whatever its
    /// owner's profile is and is not on it, so it sends its own page alone, always (spec §13).
    /// </summary>
    /// <remarks>
    /// <para>
    /// No sitemap (spec §11): the sitemap's list files go only with the owner's three at-once events, and a
    /// list withdrawn on its own may be named there for as long as the file is kept.
    /// </para>
    /// <para>
    /// Paced with the owner's other withdrawals, all but the admin's hide, which goes at once (ADR 0081
    /// §3). Making a list private is paced too, unlike a profile: publishing a list is not limited, so
    /// publishing and withdrawing one can be repeated freely, as a review's can.
    /// </para>
    /// </remarks>
    public async Task ListWithdrawnAsync(CustomList list, ListWithdrawal withdrawal)
    {
        var reason = withdrawal switch
        {
            ListWithdrawal.MadePrivate => "list made private",
            ListWithdrawal.Renamed => "list renamed",
            ListWithdrawal.Edited => "list edited",
            ListWithdrawal.Hidden => "list hidden by an admin",
            _ => "list deleted",
        };

        var atOnce = withdrawal == ListWithdrawal.Hidden;

        if (list.IsCurated)
            Send(list.UserId, atOnce, reason, List(list.PublicId));
        else if (await OwnerIsPublicAsync(list.UserId, reason) is { } publicId)
            Send(list.UserId, atOnce, reason, List(list.PublicId), Profile(publicId));
    }

    /// <summary>
    /// Everything recorded about a game deleted, whatever it held. Invalidates the owner's profile
    /// if that profile is public now.
    /// </summary>
    /// <remarks>
    /// Whether the entry carried a public review, or any review, is deliberately not asked. The
    /// cascade takes whatever review the entry has when the row goes, and the owner's own request
    /// can write one or publish one between any question asked before the delete and the delete
    /// itself; afterwards there is nothing left to ask. So a game with no review costs a path too
    /// (ADR 0058 §1).
    /// </remarks>
    public Task EntryDeletedAsync(string userId) => ProfileChangedAsync(userId, "entry deleted", atOnce: false);

    /// <summary>
    /// Every game in a library deleted at once, by a start over: the same event as
    /// <see cref="EntryDeletedAsync"/> for all of them, taking every review with them. Invalidates the
    /// owner's profile if that profile is public now (ADR 0095).
    /// </summary>
    /// <remarks>
    /// Paced, as a single game's deletion is: adding a game and starting over again repeats it, with
    /// nothing limited in between but the password. The profile sitemap files are left alone. An
    /// emptied profile drops out of them, as one emptied a game at a time does, and that is a change
    /// to who is listed rather than a withdrawal: the profile is still public.
    /// </remarks>
    public Task LibraryEmptiedAsync(string userId) => ProfileChangedAsync(userId, "library emptied", atOnce: false);

    /// <summary>
    /// Invalidates the profile of the account a write has just changed, if that profile is public
    /// now; a private one serves nothing to withdraw.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The id and visibility are read here, after the write, rather than handed in from before it.
    /// The id never changes, but the visibility can: a profile made private between the two is left
    /// to the invalidation that change sent.
    /// </para>
    /// <para>
    /// <b>No cancellation token, on purpose.</b> This runs after the write has committed, and the
    /// request's token is cancelled when the reader closes the tab. Passing it would let a closed
    /// tab cancel the one thing that makes the withdrawal reach the edge, after the database
    /// already holds it — an invalidation is owed whether or not anybody waits for the response.
    /// </para>
    /// </remarks>
    private async Task ProfileChangedAsync(string userId, string reason, bool atOnce)
    {
        if (await OwnerIsPublicAsync(userId, reason) is { } publicId) Send(userId, atOnce, reason, Profile(publicId));
    }

    /// <summary>
    /// The account's public id when its profile is public now, or null: for a private one, an account gone, or
    /// a lookup that failed, which is logged rather than thrown, like everything after the commit.
    /// </summary>
    private async Task<string?> OwnerIsPublicAsync(string userId, string reason)
    {
        try
        {
            var owner = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.PublicId, u.ProfileVisibility })
                .FirstOrDefaultAsync(CancellationToken.None);

            return owner is not null && owner.ProfileVisibility == ProfileVisibility.Public ? owner.PublicId : null;
        }
        catch (Exception e)
        {
            // Swallowed deliberately, like everything after the commit: what was withdrawn is
            // already gone for every request that reaches the origin, and the edge keeps its copy
            // for at most the window it had before this existed.
            logger.LogError(e,
                "Could not look up account {UserId} after a withdrawal ({Reason}); "
                + "their profile was not invalidated and stays at the edge until its TTL runs out.",
                userId, reason);
            return null;
        }
    }

    /// <summary>
    /// Hands one event's paths on, as the account's: at once, or at the pace each account's
    /// withdrawals reach the edge (ADR 0081).
    /// </summary>
    /// <remarks>
    /// Only the three the account cannot repeat without something limited in between go at once: the
    /// privacy switch, a rename and a deletion. Everything a review, an entry or a profile detail
    /// withdraws can be repeated freely — write a private review and delete it, add a game and delete
    /// it — so it waits its turn, and joins whatever else the account has waiting.
    /// </remarks>
    private void Send(string userId, bool atOnce, string reason, params string[] paths)
    {
        var invalidation = new EdgeInvalidation(reason, paths) { Account = userId, AtOnce = atOnce };
        try
        {
            edge.Invalidate(invalidation);
        }
        catch (Exception e)
        {
            // Deliberately not rethrown. The write this follows has committed, and an exception
            // here would report a consent change that did take effect as one that failed.
            logger.LogError(e,
                "Could not hand {Paths} to the edge invalidator ({Reason}); they stay at the edge until their TTL runs out.",
                invalidation.PathsForLog, reason);
        }
    }
}
