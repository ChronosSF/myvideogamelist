using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Services.Import;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// Builds a user's data export by walking a manifest of every user-owned table.
/// </summary>
/// <remarks>
/// <para>
/// The manifest is the point of this class. <c>docs/data-model-plan.md</c> makes covering every
/// user-owned table an obligation that has to hold for tables added a year from now, and says the
/// fix is mechanical rather than diligent. So the sections are not written out one after another in
/// <see cref="ExportAsync"/> — they are registered in <see cref="Manifest"/>, keyed by entity type,
/// and <see cref="ExportAsync"/> walks it. <c>UserOwnedDataTests</c> then compares those keys
/// against the EF Core model in both directions, which turns "somebody forgot the new table" into a
/// failing build and "somebody deleted a table but left its registration" into one too.
/// </para>
/// <para>
/// Keyed by <see cref="Type"/> rather than by table name so the comparison is against the model
/// itself. A string registry would have to be kept in step with a rename by hand, which is the
/// class of mistake the guard exists to remove.
/// </para>
/// <para>
/// One snapshot, so the document cannot contradict itself. <see cref="ExportAsync"/> reads every
/// section inside a single <c>REPEATABLE READ</c> transaction, which PostgreSQL answers from the
/// snapshot taken at its first statement. Read as separate statements, each section saw the
/// database as it stood when that section ran, so a write committing between two of them showed in
/// the later one and not the earlier: the retention sweep deleting a pending import between
/// <c>importJobs</c> and <c>importRows</c> delivered a job claiming rows the document did not
/// carry (#95). The sweep is the case that was found, not the only one — the import's own commit
/// in another tab deletes a job's rows too (ADR 0039), and logging a playthrough of an unlisted
/// game writes its entry in the same save — which is why the fix is here rather than in the import.
/// </para>
/// <para>
/// One gap is PostgreSQL's own and is accepted: <c>TRUNCATE</c> and the table-rewriting forms of
/// <c>ALTER TABLE</c> are not MVCC-safe, so a table such a migration rewrites mid-export, before
/// the export has reached it, reads as empty. Closing it would mean locking every table up front,
/// a second list of them to keep in step with the manifest, against a window that needs a rewriting
/// migration and an export in the same second.
/// </para>
/// <para>
/// No IGDB call, and no game metadata. See <see cref="UserDataExportDto"/> for why, and
/// <c>docs/decisions/0024-the-ownership-contract.md</c> for the rest of the reasoning.
/// </para>
/// </remarks>
public class UserDataExporter(ApplicationDbContext db, TimeProvider clock) : IUserDataExporter
{
    /// <summary>
    /// How one user-owned table gets into the document: the JSON property it fills, and the read
    /// that fills it.
    /// </summary>
    /// <param name="Section">
    /// The property name in <see cref="UserDataExportDto"/>, as the serializer emits it. Carried
    /// for diagnostics and so that a registration reads as a claim about the document rather than
    /// as an anonymous delegate.
    /// </param>
    /// <remarks>
    /// The read is handed the context the export's snapshot is open on, and has to read through
    /// it. Anything that reached the database another way — a service with a context of its own, a
    /// second scope — would read the database as it is rather than as it was, and reopen for its
    /// section the window the snapshot closes.
    /// </remarks>
    internal record ExportSection(
        string Section,
        Func<ApplicationDbContext, ExportDraft, CancellationToken, Task> ReadAsync);

    /// <summary>
    /// Every user-owned table, and how each one is exported.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the only place a new user-owned table has to be registered.</b> Add one to the
    /// model without adding it here and <c>UserOwnedDataTests</c> fails.
    /// </para>
    /// <para>
    /// <see cref="ApplicationUser"/> is absent on purpose: it is not a table the user owns rows in,
    /// it is the user. It carries no <c>UserId</c> column, so the guard does not expect it here, and
    /// the MVGL columns it does carry are read into <see cref="UserDataExportDto.Account"/> directly.
    /// <see cref="ListStatus"/> and <see cref="PlaythroughType"/> are absent because they are
    /// system-owned seed data — the export carries their keys, not their rows.
    /// </para>
    /// <para>
    /// Written with the add form rather than indexers so a duplicate registration throws at type
    /// load instead of quietly winning.
    /// </para>
    /// </remarks>
    internal static readonly IReadOnlyDictionary<Type, ExportSection> Manifest =
        new Dictionary<Type, ExportSection>
        {
            { typeof(UserGameEntry), new("entries", ReadEntriesAsync) },
            { typeof(UserGameEvent), new("events", ReadEventsAsync) },
            { typeof(UserGamePlaythrough), new("playthroughs", ReadPlaythroughsAsync) },
            { typeof(Review), new("reviews", ReadReviewsAsync) },
            { typeof(Tag), new("tags", ReadTagsAsync) },
            { typeof(UserGameEntryTag), new("entryTags", ReadEntryTagsAsync) },
            { typeof(UserWishlistItem), new("wishlist", ReadWishlistAsync) },
            { typeof(UserFavourite), new("favourites", ReadFavouritesAsync) },
            { typeof(UserListSortPreference), new("listSortPreferences", ReadListSortPreferencesAsync) },
            { typeof(UserListSetting), new("listNames", ReadListNamesAsync) },
            { typeof(ImportJob), new("importJobs", ReadImportJobsAsync) },
            { typeof(ImportRow), new("importRows", ReadImportRowsAsync) },
            { typeof(ContentReport), new("reports", ReadReportsAsync) },
            { typeof(CustomList), new("customLists", ReadCustomListsAsync) },
            { typeof(CustomListItem), new("customListItems", ReadCustomListItemsAsync) },
        };

    /// <summary>
    /// The document under construction: what every section needs to read itself, and a slot per
    /// section to read itself into.
    /// </summary>
    /// <remarks>
    /// Mutable, unlike the DTO it becomes, because that is what lets each registration fill in its
    /// own section without <see cref="ExportAsync"/> knowing which sections exist. Every slot starts
    /// empty rather than null, so an unregistered section would export as "nothing recorded" — which
    /// is exactly the silent failure the guard test exists to catch before it can ship.
    /// </remarks>
    internal sealed class ExportDraft
    {
        public required string UserId { get; init; }

        /// <summary>
        /// Status id to permanent key. Read once and shared by the sections that need it, because
        /// the entry table and the event log both hold ids and neither may export one.
        /// </summary>
        public required IReadOnlyDictionary<short, string> StatusKeys { get; init; }

        /// <summary>
        /// Playthrough type id to permanent key, read once for the same reason
        /// <see cref="StatusKeys"/> is: the rows hold ids and the document may not carry one.
        /// </summary>
        public required IReadOnlyDictionary<short, string> TypeKeys { get; init; }

        public IReadOnlyList<EntryExportDto> Entries { get; set; } = [];
        public IReadOnlyList<EventExportDto> Events { get; set; } = [];
        public IReadOnlyList<PlaythroughExportDto> Playthroughs { get; set; } = [];
        public IReadOnlyList<ReviewExportDto> Reviews { get; set; } = [];
        public IReadOnlyList<TagExportDto> Tags { get; set; } = [];
        public IReadOnlyList<EntryTagExportDto> EntryTags { get; set; } = [];
        public IReadOnlyList<WishlistExportDto> Wishlist { get; set; } = [];
        public IReadOnlyList<FavouriteExportDto> Favourites { get; set; } = [];
        public IReadOnlyList<ListSortExportDto> ListSortPreferences { get; set; } = [];
        public IReadOnlyList<ListNameExportDto> ListNames { get; set; } = [];
        public IReadOnlyList<ImportJobExportDto> ImportJobs { get; set; } = [];
        public IReadOnlyList<ImportRowExportDto> ImportRows { get; set; } = [];
        public IReadOnlyList<ContentReportExportDto> Reports { get; set; } = [];
        public IReadOnlyList<CustomListExportDto> CustomLists { get; set; } = [];
        public IReadOnlyList<CustomListItemExportDto> CustomListItems { get; set; } = [];

        public UserDataExportDto ToDocument(DateTimeOffset exportedAt, AccountExportDto account) =>
            new(exportedAt, account, Entries, Events, Playthroughs, Reviews, Tags, EntryTags, Wishlist,
                Favourites, ListSortPreferences, ListNames, ImportJobs, ImportRows, Reports, CustomLists,
                CustomListItems);
    }

    public async Task<UserDataExportDto> ExportAsync(string userId, CancellationToken cancellationToken)
    {
        // Through the execution strategy, for the reason ImportRetentionService gives (ADR 0038):
        // with EnableRetryOnFailure on the UseNpgsql line, EF refuses a transaction begun outside
        // one, and every export would fail. The whole read is the retried unit, so a retry begins a
        // new transaction, takes a new snapshot and builds the document again from nothing rather
        // than finishing one begun against the last.
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async token =>
        {
            // REPEATABLE READ because READ COMMITTED, the default, gives every statement a snapshot
            // of its own, which is the bug. Not SERIALIZABLE: one consistent snapshot is the whole
            // requirement, and at REPEATABLE READ a transaction that only reads never has a
            // serialization conflict to retry.
            await using var snapshot = await db.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, token);

            var document = await ReadDocumentAsync(userId, token);

            // Ended here, before the document goes back to be serialized, so neither the snapshot
            // nor the connection under it is held while the response is written to a client that
            // may be slow to take it. Nothing was written, so the commit only closes it.
            await snapshot.CommitAsync(token);
            return document;
        }, cancellationToken);
    }

    /// <summary>
    /// The document itself, read through this exporter's context inside whatever transaction that
    /// context has open.
    /// </summary>
    private async Task<UserDataExportDto> ReadDocumentAsync(string userId, CancellationToken cancellationToken)
    {
        var account = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new AccountExportDto(
                u.Email,
                u.UserName,
                u.PublicId,
                u.DisplayName,
                u.AvatarUrl,
                u.Bio,
                u.Theme,
                u.ThemeBackground,
                u.ThemeAccent,
                u.BackgroundPattern,
                u.PatternTint,
                u.ListView,
                u.ProfileVisibility,
                u.CreatedAt,
                u.LastSeenAt,
                u.SessionsEndedAt))
            .SingleOrDefaultAsync(cancellationToken);

        // The caller is authenticated, so a missing row means the account was deleted underneath
        // this request. Failing loudly beats handing back a document about an account that no
        // longer exists.
        if (account is null)
            throw new InvalidOperationException($"No account row for user '{userId}'.");

        // Identity's, so not a manifest table, and read here as the account's own columns are (ADR 0113 §6).
        account = account with
        {
            LinkedSignIns = await db.UserLogins
                .AsNoTracking()
                .Where(login => login.UserId == userId)
                .OrderBy(login => login.LoginProvider)
                .ThenBy(login => login.ProviderKey)
                .Select(login => new LinkedSignInExportDto(login.LoginProvider, login.ProviderKey))
                .ToListAsync(cancellationToken),
        };

        var draft = new ExportDraft
        {
            UserId = userId,
            StatusKeys = await db.ListStatuses
                .AsNoTracking()
                .ToDictionaryAsync(s => s.Id, s => s.Key, cancellationToken),
            TypeKeys = await db.PlaythroughTypes
                .AsNoTracking()
                .ToDictionaryAsync(t => t.Id, t => t.Key, cancellationToken)
        };

        // Walking the manifest rather than calling the five readers in a row is what makes
        // registration the single act that puts a table in the export.
        foreach (var section in Manifest.Values)
            await section.ReadAsync(db, draft, cancellationToken);

        return draft.ToDocument(clock.GetUtcNow(), account);
    }

    /// <remarks>
    /// Ordered oldest first, then by game, so two exports of unchanged data are byte-identical and
    /// can be diffed. The database's own order is not defined and would not be.
    /// </remarks>
    private static async Task ReadEntriesAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        var rows = await db.UserGameEntries
            .AsNoTracking()
            .Where(e => e.UserId == draft.UserId)
            .OrderBy(e => e.AddedAt)
            .ThenBy(e => e.GameId)
            .Select(e => new
            {
                e.GameId, e.StatusId, e.Score, e.ScoredAt, e.Ownership, e.Notes, e.Origin, e.AddedAt,
                e.StatusChangedAt, e.Position
            })
            .ToListAsync(cancellationToken);

        // A hand-written projection, so a new column on the entry is exported only when it is added
        // here — the manifest guard cannot see columns, only tables (ADR 0026 notes the same trap).
        draft.Entries = rows
            .Select(e => new EntryExportDto(
                e.GameId, Key(draft, e.StatusId), e.Score, e.ScoredAt, e.Ownership, e.Notes, e.Origin,
                e.AddedAt, e.StatusChangedAt, e.Position))
            .ToList();
    }

    /// <remarks>
    /// Ordered by the clock and then by the key, matching <see cref="StatsService"/>: two events can
    /// share a timestamp, and the log only means anything read in the order things happened.
    /// </remarks>
    private static async Task ReadEventsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        var rows = await db.UserGameEvents
            .AsNoTracking()
            .Where(e => e.UserId == draft.UserId)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .Select(e => new { e.GameId, e.FromStatusId, e.ToStatusId, e.OccurredAt })
            .ToListAsync(cancellationToken);

        draft.Events = rows
            .Select(e => new EventExportDto(
                e.GameId, Key(draft, e.FromStatusId), Key(draft, e.ToStatusId), e.OccurredAt))
            .ToList();
    }

    /// <remarks>
    /// Joined to the entry for the game id, which is what identifies the playthrough's subject
    /// outside this database. Ordered oldest first, then by the key, so two exports of unchanged
    /// data are byte-identical.
    /// </remarks>
    private static async Task ReadPlaythroughsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        var rows = await db.UserGamePlaythroughs
            .AsNoTracking()
            .Where(p => p.UserId == draft.UserId)
            .OrderBy(p => p.CreatedAt)
            .ThenBy(p => p.Id)
            .Select(p => new
            {
                p.Entry.GameId,
                p.TypeId,
                p.PlatformId,
                p.MinutesPlayed,
                p.StartedOn,
                p.FinishedOn,
                p.Notes,
                p.CreatedAt,
                p.UpdatedAt
            })
            .ToListAsync(cancellationToken);

        draft.Playthroughs = rows
            .Select(p => new PlaythroughExportDto(
                p.GameId,
                p.TypeId is short id && draft.TypeKeys.TryGetValue(id, out var key) ? key : null,
                p.PlatformId,
                p.MinutesPlayed,
                p.StartedOn,
                p.FinishedOn,
                p.Notes,
                p.CreatedAt,
                p.UpdatedAt))
            .ToList();
    }

    /// <remarks>
    /// Joined to the entry for the game id, as the playthroughs are. Ordered oldest first so two
    /// exports of unchanged data are byte-identical.
    /// </remarks>
    private static async Task ReadReviewsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.Reviews = await db.Reviews
            .AsNoTracking()
            .Where(r => r.UserId == draft.UserId)
            .OrderBy(r => r.CreatedAt)
            .ThenBy(r => r.Id)
            .Select(r => new ReviewExportDto(
                r.Entry.GameId, r.Body, r.HasSpoilers, r.Visibility, r.CreatedAt, r.UpdatedAt, r.HiddenAt))
            .ToListAsync(cancellationToken);
    }

    /// <remarks>
    /// The reports the user made that no admin has answered yet; an answered one is deleted (ADR 0076).
    /// Whose it was is the name the profile has now, and only while it is public, for the reason
    /// <see cref="ContentReportExportDto.UserName"/> gives. Oldest first, then by the key, so two exports
    /// of unchanged data are byte-identical.
    /// </remarks>
    private static async Task ReadReportsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.Reports = await db.ContentReports
            .AsNoTracking()
            .Where(r => r.UserId == draft.UserId)
            .OrderBy(r => r.CreatedAt)
            .ThenBy(r => r.Id)
            .Select(r => new ContentReportExportDto(
                r.Review != null
                    ? r.Review.User.ProfileVisibility == ProfileVisibility.Public ? r.Review.User.UserName : null
                    : r.CustomList != null
                        ? r.CustomList.User.ProfileVisibility == ProfileVisibility.Public ? r.CustomList.User.UserName : null
                        : r.ProfileUser!.ProfileVisibility == ProfileVisibility.Public ? r.ProfileUser.UserName : null,
                r.Review != null ? r.Review.Entry.GameId : null,
                r.Reason,
                r.Note,
                r.CreatedAt,
                r.CustomList != null
                    && r.CustomList.Visibility == CustomListVisibility.Public
                    && r.CustomList.HiddenAt == null
                    && r.CustomList.User.ProfileVisibility == ProfileVisibility.Public
                    ? r.CustomList.PublicId
                    : null))
            .ToListAsync(cancellationToken);
    }

    /// <remarks>
    /// Every list the user made, private ones included: it is theirs. Oldest first, then by the key, so two
    /// exports of unchanged data are byte-identical. The import does not read lists back (spec §14).
    /// </remarks>
    private static async Task ReadCustomListsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.CustomLists = await db.CustomLists
            .AsNoTracking()
            .Where(l => l.UserId == draft.UserId)
            .OrderBy(l => l.CreatedAt)
            .ThenBy(l => l.Id)
            .Select(l => new CustomListExportDto(
                l.PublicId, l.Name, l.Description, l.Visibility, l.IsRanked,
                l.CreatedAt, l.UpdatedAt, l.PublishedAt, l.HiddenAt, l.IsCurated))
            .ToListAsync(cancellationToken);
    }

    /// <remarks>
    /// By list, in the order the lists are, then oldest added first like every other section rather than
    /// in the list's order: the order is the positions, which travel as they are stored.
    /// </remarks>
    private static async Task ReadCustomListItemsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.CustomListItems = await db.CustomListItems
            .AsNoTracking()
            .Where(i => i.UserId == draft.UserId)
            .OrderBy(i => i.List.CreatedAt)
            .ThenBy(i => i.CustomListId)
            .ThenBy(i => i.AddedAt)
            .ThenBy(i => i.GameId)
            .Select(i => new CustomListItemExportDto(i.List.PublicId, i.GameId, i.Position, i.Note, i.AddedAt))
            .ToListAsync(cancellationToken);
    }

    /// <remarks>
    /// Oldest first, then by the key, so two exports of unchanged data are byte-identical. Every tag the
    /// user made, including one no game carries any more: it is still theirs.
    /// </remarks>
    private static async Task ReadTagsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.Tags = await db.Tags
            .AsNoTracking()
            .Where(t => t.UserId == draft.UserId)
            .OrderBy(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .Select(t => new TagExportDto(t.Name, t.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    /// <remarks>
    /// Joined to the entry for the game id and to the tag for its name, because neither surrogate key
    /// means anything outside this database. Oldest first, then by game, then by the tag's folded name —
    /// unique per account, so the order is total and two exports of unchanged data are byte-identical.
    /// </remarks>
    private static async Task ReadEntryTagsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.EntryTags = await db.UserGameEntryTags
            .AsNoTracking()
            .Where(l => l.UserId == draft.UserId)
            .OrderBy(l => l.AddedAt)
            .ThenBy(l => l.Entry.GameId)
            .ThenBy(l => l.Tag.NormalizedName)
            .Select(l => new EntryTagExportDto(l.Entry.GameId, l.Tag.Name, l.AddedAt))
            .ToListAsync(cancellationToken);
    }

    private static async Task ReadImportJobsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.ImportJobs = await db.ImportJobs
            .AsNoTracking()
            .Where(j => j.UserId == draft.UserId)
            .OrderBy(j => j.CreatedAt)
            .Select(j => new ImportJobExportDto(
                j.Id, j.Source, j.FileName, j.State, j.RowCount, j.ImportedCount, j.SkippedCount,
                j.CreatedAt, j.UpdatedAt, j.CompletedAt))
            .ToListAsync(cancellationToken);
    }

    private static async Task ReadImportRowsAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        var rows = await db.ImportRows
            .AsNoTracking()
            .Where(r => r.UserId == draft.UserId)
            .OrderBy(r => r.ImportJobId)
            .ThenBy(r => r.Id)
            .Select(r => new
            {
                r.ImportJobId, r.SourceRef, r.Title, r.GameId, r.MatchKind, r.Decision,
                r.Candidates, r.Payload
            })
            .ToListAsync(cancellationToken);

        // The payload is re-parsed rather than passed through as a string, so the export reads as
        // one document instead of carrying JSON escaped inside JSON. Deserialize rather than
        // JsonDocument.Parse: the element has to outlive this method, and a parsed document's
        // does not.
        draft.ImportRows = rows
            .Select(r => new ImportRowExportDto(
                r.ImportJobId, r.SourceRef, r.Title, r.GameId, r.MatchKind, r.Decision,
                r.Candidates, JsonSerializer.Deserialize<JsonElement>(r.Payload)))
            .ToList();
    }

    private static async Task ReadWishlistAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        draft.Wishlist = await db.UserWishlistItems
            .AsNoTracking()
            .Where(w => w.UserId == draft.UserId)
            .OrderBy(w => w.AddedAt)
            .ThenBy(w => w.GameId)
            .Select(w => new WishlistExportDto(w.GameId, w.AddedAt))
            .ToListAsync(cancellationToken);
    }

    private static async Task ReadFavouritesAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        // Oldest first like every other section, not in the showcase's order: the order is the
        // positions, which travel as they are stored. A hand-written projection, so a new column on the
        // favourite is exported only when it is added here (ADR 0024).
        draft.Favourites = await db.UserFavourites
            .AsNoTracking()
            .Where(f => f.UserId == draft.UserId)
            .OrderBy(f => f.AddedAt)
            .ThenBy(f => f.GameId)
            .Select(f => new FavouriteExportDto(f.GameId, f.AddedAt, f.Position))
            .ToListAsync(cancellationToken);
    }

    /// <remarks>
    /// Ordered by status id, which the seed makes lifecycle order — Backlog first, Dropped last —
    /// so the section reads the way the lists do in the UI.
    /// </remarks>
    private static async Task ReadListSortPreferencesAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        var rows = await db.UserListSortPreferences
            .AsNoTracking()
            .Where(p => p.UserId == draft.UserId)
            .OrderBy(p => p.StatusId)
            .Select(p => new { p.StatusId, p.SortKey, p.Descending })
            .ToListAsync(cancellationToken);

        // A preference means nothing without the list it applies to, and its status is a
        // non-nullable foreign key, so PostgreSQL cannot hold an unresolvable one. Skipping rather
        // than exporting a null status keeps the promise that every key in the document is a key
        // something could be imported against.
        draft.ListSortPreferences = rows
            .Select(p => new { Status = Key(draft, p.StatusId), p.SortKey, p.Descending })
            .Where(p => p.Status is not null)
            .Select(p => new ListSortExportDto(p.Status!, p.SortKey, p.Descending))
            .ToList();
    }

    /// <remarks>
    /// In lifecycle order, as the sort preferences are, and skipping a name whose status cannot be
    /// resolved for the same reason: every key in the document is one something could import against.
    /// </remarks>
    private static async Task ReadListNamesAsync(
        ApplicationDbContext db, ExportDraft draft, CancellationToken cancellationToken)
    {
        var rows = await db.UserListSettings
            .AsNoTracking()
            .Where(s => s.UserId == draft.UserId)
            .OrderBy(s => s.StatusId)
            .Select(s => new { s.StatusId, s.DisplayName })
            .ToListAsync(cancellationToken);

        draft.ListNames = rows
            .Select(s => new { Status = Key(draft, s.StatusId), s.DisplayName })
            .Where(s => s.Status is not null)
            .Select(s => new ListNameExportDto(s.Status!, s.DisplayName))
            .ToList();
    }

    /// <summary>
    /// A status id turned back into its permanent key. Null in, null out — a null status is a real
    /// value on both the entry and the event log, meaning "in no list at all".
    /// </summary>
    private static string? Key(ExportDraft draft, short? statusId) =>
        statusId is short id && draft.StatusKeys.TryGetValue(id, out var key) ? key : null;
}
