namespace MyVideoGameList.Server.Models;

/// <summary>
/// Who can see a custom list.
/// </summary>
/// <remarks>
/// A string column rather than a boolean, for the reason <see cref="ReviewVisibility"/> gives: a third
/// value, <c>friends</c>, is foreseeable (#120), and adding a value to a string is additive.
/// </remarks>
public static class CustomListVisibility
{
    public const string Public = "public";
    public const string Private = "private";
}

/// <summary>
/// A list of games a member made of their own: "Co-op games worth finishing together".
/// </summary>
/// <remarks>
/// <para>
/// <b>Not a status and not a sixth list.</b> A game is in exactly one status and on any number of these,
/// adding one to a list has no <em>from</em>, and nothing about a list is a statistic, so nothing here
/// writes a <see cref="UserGameEvent"/>, and a game on a list needs no <see cref="UserGameEntry"/>: "games
/// everyone should play" may hold games its author never logged (<c>docs/data-model-plan.md</c>).
/// </para>
/// <para>
/// <b>Private by default</b>, and shown to anybody but its owner only when it is public, its owner's
/// profile is public and no admin has hidden it: three gates, the narrowest winning, as for a review
/// (ADR 0027 §6, 0028 §2, 0076). The predicate is <c>PublicProfileContent.PublishedLists</c>. A curated
/// list, <see cref="IsCurated"/>, is the one the profile's gate is not asked of.
/// </para>
/// <para>
/// <b>Addressed by <see cref="PublicId"/></b>, twelve characters drawn as a profile's is, at an address of its
/// own: <c>/list/{PublicId}/{list name}</c>, the name there for people and never looked up. <see cref="Id"/> never leaves
/// the server. See <c>specs/custom-lists.md</c> and ADR 0117.
/// </para>
/// </remarks>
public class CustomList
{
    public int Id { get; set; }

    public required string UserId { get; set; }

    /// <summary>
    /// The half of the list's address that is looked up, and the only one that never changes. The name
    /// after it in an address is for people and is never looked up (ADR 0096).
    /// </summary>
    public required string PublicId { get; set; }

    /// <summary>As the owner wrote it, once <see cref="CustomListPolicy.NormaliseName"/> has tidied it.</summary>
    public required string Name { get; set; }

    /// <summary>A few lines of plain text, or null.</summary>
    public string? Description { get; set; }

    /// <summary>One of <see cref="CustomListVisibility"/>.</summary>
    public required string Visibility { get; set; }

    /// <summary>
    /// Whether the page draws "1, 2, 3" beside the games. It decides nothing else: every list has a hand
    /// order, ranked or not.
    /// </summary>
    public bool IsRanked { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the list, or what is on it, last changed: its words, its games, their notes or order.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// The first time the list was made public, and never written again. Immutable so that "newest" can be
    /// built on it: making a list private and public again does not move it to the front (spec §6).
    /// </summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>
    /// When an admin hid the list from every reader but its owner, on a report, or null. The third gate,
    /// as <see cref="Review.HiddenAt"/> is for a review: its owner still reads, edits and deletes it.
    /// </summary>
    public DateTimeOffset? HiddenAt { get; set; }

    /// <summary>
    /// Whether this is one of the site's own lists, made from a block on the admin page (spec §13). It names
    /// the site and never its owner: no public read carries whose account it sits under, its owner's profile
    /// is not asked about and does not show it, and it cannot be reported. Set as the list is made and
    /// cleared by nothing, so what a reader sees does not turn on who is the admin today. Who may write it does:
    /// only a current admin, but for making it private and deleting it.
    /// </summary>
    public bool IsCurated { get; set; }

    public ApplicationUser User { get; set; } = null!;
}

/// <summary>
/// One game on one custom list, where its owner put it, and what they said beside it.
/// </summary>
/// <remarks>
/// <para>
/// It carries its own <see cref="UserId"/> and reaches its list by <c>(CustomListId, UserId)</c>, as every
/// child of a user-owned row does (ADR 0024, 0025): the ownership guard finds a member's tables by that
/// column, and the composite key makes "the item's owner is the list's owner" a database constraint.
/// </para>
/// <para>
/// The third hand-ordered table (ADR 0054, 0064): a game just added has no position and queues after
/// the placed ones, oldest first. <see cref="GameId"/> is an IGDB id with no foreign key, as everywhere
/// (ADR 0035), and is never checked against IGDB on the way in, as the wishlist's and the favourites'
/// are not: a list renders through the game cache and skips a game it cannot describe.
/// </para>
/// </remarks>
public class CustomListItem : IHandOrdered
{
    public int CustomListId { get; set; }

    public required string UserId { get; set; }

    /// <summary>IGDB game ID.</summary>
    public int GameId { get; set; }

    /// <summary>Where the owner put this game, or null when they have not placed it. See <see cref="IHandOrdered"/>.</summary>
    public int? Position { get; set; }

    /// <summary>A sentence beside the game, plain text on one line, or null.</summary>
    public string? Note { get; set; }

    /// <summary>When the game was put on the list. Never updated: adding it again is a no-op.</summary>
    public DateTimeOffset AddedAt { get; set; }

    public ApplicationUser User { get; set; } = null!;
    public CustomList List { get; set; } = null!;
}
