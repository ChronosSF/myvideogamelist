using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace MyVideoGameList.Server.DTOs;

/// <summary>
/// Everything one user has entered, as a single document they can download and keep.
/// </summary>
/// <remarks>
/// <para>
/// Their data and only their data: no game titles, cover art, genres or platforms, and no IGDB call
/// to fetch any. That follows the rule <c>docs/decisions/0023-*</c> set for the profile statistics,
/// but for a stronger reason — taking your data with you is a right, and a right that stops working
/// because a third party is down is not one. What each row carries instead is the IGDB id, which is
/// the same identifier our own tables hold and therefore exactly as much as we know about the game.
/// </para>
/// <para>
/// Every section is always present and may be empty. A user who signed up a minute ago exports a
/// complete document with nothing in it, because "you have recorded nothing" is an answer whereas a
/// missing section is ambiguous between that and a bug.
/// </para>
/// <para>
/// One section per user-owned table, and the manifest in
/// <see cref="Services.UserDataExporter"/> is what keeps that correspondence honest: a new
/// user-owned table fails <c>UserOwnedDataTests</c> until it is registered there. See
/// <c>docs/decisions/0024-the-ownership-contract.md</c>.
/// </para>
/// </remarks>
/// <param name="ExportedAt">When the document was produced, not when the account was created.</param>
public record UserDataExportDto(
    DateTimeOffset ExportedAt,
    AccountExportDto Account,
    IReadOnlyList<EntryExportDto> Entries,
    IReadOnlyList<EventExportDto> Events,
    IReadOnlyList<PlaythroughExportDto> Playthroughs,
    IReadOnlyList<ReviewExportDto> Reviews,
    IReadOnlyList<TagExportDto> Tags,
    IReadOnlyList<EntryTagExportDto> EntryTags,
    IReadOnlyList<WishlistExportDto> Wishlist,
    IReadOnlyList<FavouriteExportDto> Favourites,
    IReadOnlyList<ListSortExportDto> ListSortPreferences,
    IReadOnlyList<ListNameExportDto> ListNames,
    IReadOnlyList<ImportJobExportDto> ImportJobs,
    IReadOnlyList<ImportRowExportDto> ImportRows,
    IReadOnlyList<ContentReportExportDto> Reports,
    IReadOnlyList<CustomListExportDto> CustomLists,
    IReadOnlyList<CustomListItemExportDto> CustomListItems);

/// <summary>
/// The account row itself — the columns MVGL added to Identity's user, plus the address and the
/// name that identify it.
/// </summary>
/// <remarks>
/// <para>
/// No password hash, no security stamp and no Identity bookkeeping. Those are credentials and
/// machinery rather than data the user entered, and a hash in a downloaded file is a liability with
/// nothing to recommend it.
/// </para>
/// <para>
/// <paramref name="DisplayName"/>, <paramref name="AvatarUrl"/> and <paramref name="Bio"/> are what
/// the user wrote about themselves for their public profile, so they are here as everything else
/// they wrote is. The avatar is its address, as stored: the picture was never ours to hand over.
/// They are copied in by hand, because this is not a manifest table and nothing would notice their
/// absence (ADR 0024).
/// </para>
/// <para>
/// The username <em>is</em> data the user entered — they chose it, and it is the name everything
/// they have written is published under — so it belongs here beside the address. So does
/// <paramref name="ProfileVisibility"/>: an export that recorded what somebody wrote but not
/// whether they agreed to it being read would be missing the more consequential of the two.
/// </para>
/// <para>
/// <paramref name="PublicId"/> is beside the username because it is the other half of the profile's
/// address (ADR 0096): an export should say where its owner's page was. It is the one thing in this
/// section that an import never carries, since the import fills an account that already has its own,
/// which is the address of a different page.
/// </para>
/// <para>
/// <paramref name="CreatedAt"/>, <paramref name="LastSeenAt"/> and <paramref name="SessionsEndedAt"/> are
/// not data the user entered but data recorded about them, which is the stronger reason to hand them
/// over: what the site keeps about somebody is theirs to see (ADR 0051). The last is when a password
/// reset last signed the account out everywhere (ADR 0090).
/// </para>
/// <para>
/// <see cref="LinkedSignIns"/> are the providers the account signs in with, each with the id the provider
/// gave the person's account there, which is all the site keeps of it (ADR 0113 §6). Identity's table, read
/// here by hand as the account's own columns are; an import never carries it, since a link is proved by
/// signing in, not by a file.
/// </para>
/// </remarks>
public record AccountExportDto(
    string? Email,
    string? UserName,
    string PublicId,
    string? DisplayName,
    string? AvatarUrl,
    string? Bio,
    string Theme,
    string? ThemeBackground,
    string? ThemeAccent,
    string BackgroundPattern,
    string PatternTint,
    string ListView,
    string ProfileVisibility,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? SessionsEndedAt)
{
    public IReadOnlyList<LinkedSignInExportDto> LinkedSignIns { get; init; } = [];
}

/// <summary>A provider the account signs in with, and the provider's id for the person's account there.</summary>
public record LinkedSignInExportDto(string Provider, string ProviderKey);

/// <summary>
/// One game the user has recorded something about.
/// </summary>
/// <remarks>
/// The entry's surrogate <c>Id</c> is deliberately absent: it is an internal key with no meaning
/// outside this database, and <c>GameId</c> plus the owning account is what actually identifies the
/// row (ADR 0022 keeps that pair unique).
/// </remarks>
/// <param name="Status">
/// The status list's permanent <c>Key</c> — <c>finished</c>, never <c>4</c>. ADR 0018 makes the key
/// the stable contract and the numeric id an implementation detail: ids are seeded constants of
/// <em>this</em> database, so a document carrying them could not be read back by anything else,
/// including a future importer of our own. Null means the game is in none of the user's lists,
/// which is a real state (ADR 0019) rather than missing data.
/// </param>
/// <param name="ScoredAt">
/// When the score was given, or null — always null with no score, and also for a score given before
/// the column existed or brought in by an import, since nothing recorded when those were given
/// (ADR 0062). Exported for the reason <paramref name="Origin"/> is: it is what says which scores the
/// history could place, and a document without it would read as though every score were undated.
/// </param>
/// <param name="Ownership">One of <c>OwnershipKinds</c>, already a permanent key, or null.</param>
/// <param name="Notes">The user's private notes on the game. Theirs, so theirs to take.</param>
/// <param name="Origin">
/// One of <c>EntryOrigins</c> — what put the row here, <c>manual</c> for anything the user did
/// themselves. Exported because it is what says whether a status has a transition behind it in
/// <see cref="UserDataExportDto.Events"/> (ADR 0026): without it, an imported library reads as a
/// history that simply lost its events.
/// </param>
/// <param name="Position">
/// Where the user put the game in its list by hand, or null when they never placed it. A sparse
/// number rather than a rank: the list reads in ascending order of it, with the unplaced games after
/// in the order they joined (ADR 0054). Exported as stored, because the number is the data and a rank
/// would be a reading of it.
/// </param>
public record EntryExportDto(
    int GameId,
    string? Status,
    int? Score,
    DateTimeOffset? ScoredAt,
    string? Ownership,
    string? Notes,
    string Origin,
    DateTimeOffset AddedAt,
    DateTimeOffset? StatusChangedAt,
    int? Position);

/// <summary>
/// One recorded status transition, in the order it happened.
/// </summary>
/// <remarks>
/// This is the section that could not be reconstructed if it were left out — the entry above holds
/// current state and is overwritten on every move, so the log is the only record that a transition
/// ever happened (ADR 0018). Both ends carry keys for the same reason
/// <see cref="EntryExportDto.Status"/> does.
/// </remarks>
/// <param name="FromStatus">Null when the game was in no list before this — a first add.</param>
/// <param name="ToStatus">Null when the game left every list, which is a move and not a deletion.</param>
public record EventExportDto(
    int GameId,
    string? FromStatus,
    string? ToStatus,
    DateTimeOffset OccurredAt);

/// <summary>
/// One recorded playthrough of one game.
/// </summary>
/// <remarks>
/// Carries the game's IGDB id rather than the entry's surrogate key, for the reason
/// <see cref="EntryExportDto"/> gives: an internal id means nothing outside this database. The
/// entry it belongs to is identified by that game id plus the owning account, which is the pair
/// ADR 0022 keeps unique.
/// </remarks>
/// <param name="Type">
/// The playthrough type's permanent <c>Key</c> — <c>completionist</c>, never <c>3</c>, on the same
/// argument as <see cref="EntryExportDto.Status"/>. Null is a real value: a run in progress has no
/// answer yet.
/// </param>
public record PlaythroughExportDto(
    int GameId,
    string? Type,
    int? PlatformId,
    int? MinutesPlayed,
    DateOnly? StartedOn,
    DateOnly? FinishedOn,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// One review the user has written.
/// </summary>
/// <remarks>
/// The pointer to the playthrough it is about is deliberately omitted: it is an internal surrogate
/// id with no meaning outside this database, the same reason the entry's own <c>Id</c> is left out.
/// The score is absent because it is not on the review — it travels with the entry.
/// </remarks>
/// <param name="HiddenAt">
/// When an admin hid it from every reader but its author, or null. What was done to the user's own
/// words is theirs to know; who reported them is not, so the reports are not here (ADR 0076 §2).
/// </param>
public record ReviewExportDto(
    int GameId,
    string Body,
    bool HasSpoilers,
    string Visibility,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? HiddenAt);

/// <summary>
/// Something the user reported to the admins, that no admin has answered yet (ADR 0076).
/// </summary>
/// <remarks>
/// An answered report is deleted, so only the open ones are here. No id, for the reason no row here
/// carries one.
/// </remarks>
/// <param name="UserName">
/// Whose review, profile or list it is, while their profile is public; null once it is not. The user reported
/// it while it was published, and a private profile says no more to them than to anybody else, its name
/// since a rename included (ADR 0027 §7).
/// </param>
/// <param name="GameId">The game the reported review is about, or null for a profile or a list.</param>
/// <param name="Reason">The reason's permanent key, such as <c>spam</c>.</param>
/// <param name="ListId">
/// The reported custom list's public id while a reader may still see it, or null: for a review or a
/// profile, and once the list is withdrawn, for <paramref name="UserName"/>'s reason (ADR 0117).
/// </param>
public record ContentReportExportDto(
    string? UserName,
    int? GameId,
    string Reason,
    string? Note,
    DateTimeOffset CreatedAt,
    string? ListId);

/// <summary>
/// One tag the user made, whether or not any game carries it now.
/// </summary>
/// <remarks>
/// No id: it is an internal surrogate key with no meaning outside this database, which is why the
/// entry's own <c>Id</c> is left out too. The name is the key instead — unique per account without
/// regard to case — so <see cref="EntryTagExportDto.Tag"/> can name it, as a status is named by its key
/// rather than its seeded id (ADR 0024 §4, ADR 0065).
/// </remarks>
public record TagExportDto(string Name, DateTimeOffset CreatedAt);

/// <summary>
/// One tag on one game. <c>AddedAt</c> is the link's entire history by design — a tag is not a status
/// and writes no events (ADR 0065).
/// </summary>
/// <param name="Tag">The tag's name, exactly as it appears in <see cref="UserDataExportDto.Tags"/>.</param>
public record EntryTagExportDto(int GameId, string Tag, DateTimeOffset AddedAt);

/// <summary>
/// One wishlisted game. <c>AddedAt</c> is its entire history by design — the wishlist is an axis of
/// its own and writes no events (ADR 0022).
/// </summary>
public record WishlistExportDto(int GameId, DateTimeOffset AddedAt);

/// <summary>
/// One favourite game. Another axis like the wishlist, so <c>AddedAt</c> is its entire history too
/// (ADR 0029).
/// </summary>
/// <param name="Position">
/// Where the user put the game in their showcase by hand, or null when they never placed it. A sparse
/// number rather than a rank: the showcase reads in ascending order of it, with the unplaced favourites
/// after, newest first (ADR 0064). Exported as stored, as the entry's is (ADR 0054 §9), because the
/// number is the data and a rank would be one reading of it.
/// </param>
public record FavouriteExportDto(int GameId, DateTimeOffset AddedAt, int? Position);

/// <summary>
/// One custom list the user made, whatever its visibility (ADR 0117).
/// </summary>
/// <remarks>
/// Its public id is its key here, which <see cref="CustomListItemExportDto.ListId"/> names it by, as a tag
/// is named by its name: the row's own id means nothing outside this database.
/// </remarks>
/// <param name="HiddenAt">When an admin hid it from everybody else, or null: done to the user's own words, so theirs to know.</param>
/// <param name="IsCurated">Whether it is one of the site's own lists, which an admin's account holds (spec §13).</param>
public record CustomListExportDto(
    string ListId,
    string Name,
    string? Description,
    string Visibility,
    bool IsRanked,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? HiddenAt,
    bool IsCurated);

/// <summary>One game on one of the user's custom lists, with its note and its hand-order number.</summary>
/// <param name="Position">
/// The sparse number the list is ordered by, or null for a game never placed, exported as stored for the
/// reason the favourites' is (ADR 0054 §9).
/// </param>
public record CustomListItemExportDto(string ListId, int GameId, int? Position, string? Note, DateTimeOffset AddedAt);

/// <summary>
/// How the user has chosen to sort one status list. Only the lists they actually re-sorted have a
/// row, here as in the database (ADR 0020).
/// </summary>
public record ListSortExportDto(string Status, string SortKey, bool Descending);

/// <summary>
/// What the user calls one of their lists. Only renamed lists have a row, and the status is its
/// permanent key, so the name can be applied back to the right list by anything that reads this.
/// </summary>
public record ListNameExportDto(string Status, string DisplayName);

/// <summary>
/// One import the user has run or started, and what came of it.
/// </summary>
/// <remarks>
/// A pending job is data they created and have not finished with, so it is theirs to take like
/// anything else. The uploaded file is not here because it was never stored — it is parsed into
/// rows and dropped (see <c>ImportJob</c>).
/// </remarks>
public record ImportJobExportDto(
    Guid Id,
    string Source,
    string FileName,
    string State,
    int RowCount,
    int? ImportedCount,
    int? SkippedCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

/// <summary>
/// One game from an uploaded file, as the importer understood it.
/// </summary>
/// <remarks>
/// <paramref name="Values"/> is the canonical row — status, score, notes, flags and playthroughs —
/// emitted as nested JSON rather than as an escaped string, so the document reads as a document.
/// It is what the import <em>would</em> write, which for a job still pending is the only place that
/// interpretation exists.
/// </remarks>
/// <param name="Candidates">
/// The IGDB games the matcher offered, which is what a <c>MatchKind</c> of <c>ambiguous</c> means
/// in a document that would otherwise state the verdict and not the alternatives.
/// </param>
public record ImportRowExportDto(
    Guid JobId,
    string? SourceRef,
    string Title,
    int? GameId,
    string MatchKind,
    string Decision,
    IReadOnlyList<int> Candidates,
    JsonElement Values);

/// <summary>
/// Confirmation for an irreversible act on the account, deleting it or emptying its library: the
/// account's own password, typed again.
/// </summary>
/// <remarks>
/// A cookie proves the browser was signed in at some point, which is not enough for an
/// irreversible act on a shared or unlocked machine. Re-entering the password proves the person
/// at the keyboard is the account holder, now.
/// </remarks>
public record PasswordConfirmationDto([Required] string Password);

/// <summary>
/// What a start over took, counted by the statements that took it, for the sentence the settings
/// page says once it is done (ADR 0095).
/// </summary>
/// <param name="Games">
/// Games that left the library, each with everything recorded about it: its list, score, notes,
/// playthroughs, review and tags.
/// </param>
/// <param name="Wishlist">Games that left the wishlist.</param>
/// <param name="Favourites">Games that left the favourites.</param>
/// <param name="ImportRowsReselected">
/// Rows of imports still awaiting review that were set to skip only because their game was in the
/// library, and are selected to import again now that it is not.
/// </param>
public record StartOverResultDto(int Games, int Wishlist, int Favourites, int ImportRowsReselected);
