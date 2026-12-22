using System.ComponentModel.DataAnnotations;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.DTOs;

/// <summary>A new list: its words, whether it is ranked, and optionally the first game on it.</summary>
/// <param name="GameId">
/// A game to put on the list as it is made, for "New list" pressed from a game's page: one write rather
/// than two, so that a list is never left empty because the second failed.
/// </param>
public record NewCustomListDto(
    [Required][ValidListText(ListText.Name)] string Name,
    [ValidListText(ListText.Description)] string? Description,
    bool IsRanked,
    [Range(1, int.MaxValue)] int? GameId);

/// <summary>
/// Everything about a list that is not its games, written whole: its name, description, ranking and who
/// can see it.
/// </summary>
/// <remarks>
/// Whole rather than a field at a time, because the editor holds all four and saves them together; the
/// visibility switch sends the other three as they are shown.
/// </remarks>
public record CustomListDetailsDto(
    [Required][ValidListText(ListText.Name)] string Name,
    [ValidListText(ListText.Description)] string? Description,
    bool IsRanked,
    [Required][AllowedValues(CustomListVisibility.Public, CustomListVisibility.Private)] string Visibility);

/// <summary>
/// One of the site's own lists, as the admin page's card names it (spec §13.2). An admin's answer and never a
/// public one: <paramref name="UserName"/> is whose account it sits under, which no public answer says.
/// </summary>
/// <param name="Games">How many games are on it.</param>
public record CuratedListDto(string ListId, string Name, string Visibility, bool Hidden, int Games, string UserName);

/// <summary>
/// A curated list as one block of text, pasted into the admin page's card (spec §13.2). What it holds is
/// <c>CuratedListBlock</c>'s to read.
/// </summary>
public record CuratedListInputDto(
    [Required(ErrorMessage = "Paste a list's block first.")]
    [StringLength(CuratedListInputDto.MaxLength, ErrorMessage = "That is far more than one list. Paste one block at a time.")]
    string Block)
{
    /// <summary>Room for a full list with a note and a title line for every game, and to spare.</summary>
    public const int MaxLength = 200_000;
}

/// <summary>What is said beside one game on a list. Null or blank clears it.</summary>
public record CustomListNoteDto([ValidListText(ListText.Note)] string? Note);

/// <summary>
/// One of the owner's lists, as their own pages and the game page's control read it.
/// </summary>
/// <param name="ListId">The list's public id, the only id that leaves the server.</param>
/// <param name="Hidden">
/// Whether an admin has hidden it from every reader but its owner (ADR 0076). The owner is told, and still
/// edits it; when it was hidden is not theirs to need.
/// </param>
/// <param name="GameIds">
/// Every game on it, in its order, whether or not the game cache can describe it: what the game page's
/// control ticks by, and what the owner's page counts.
/// </param>
/// <param name="IsCurated">
/// Whether it is one of the site's own (spec §13), so that the editor does not tell its owner that their
/// profile has to be public for it to be seen.
/// </param>
public record OwnCustomListDto(
    string ListId,
    string Name,
    string? Description,
    string Visibility,
    bool IsRanked,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    bool Hidden,
    IReadOnlyList<int> GameIds,
    bool IsCurated);

/// <summary>Every list of the owner's, oldest first, and how many they may have.</summary>
/// <param name="Cap">How many lists this account may hold, or null for none: an admin's (spec §13).</param>
public record OwnCustomListsDto(IReadOnlyList<OwnCustomListDto> Lists, int? Cap);

/// <summary>One game on the owner's list, as the editor draws it.</summary>
/// <param name="Position">The sparse hand-order number, or null for a game never placed (ADR 0054).</param>
public record CustomListItemDto(GameDto Game, string? Note, DateTimeOffset AddedAt, int? Position);

/// <summary>One of the owner's lists with its games, as the editor reads it.</summary>
/// <remarks>
/// A game the cache cannot describe is left out of <see cref="Games"/> and kept in the list's
/// <see cref="OwnCustomListDto.GameIds"/>, as the favourites skip one: the id is still the owner's.
/// </remarks>
public record OwnCustomListDetailDto(OwnCustomListDto List, IReadOnlyList<CustomListItemDto> Games);

/// <summary>
/// The answer to putting a game on a list: when it joined, and where it stands — for a game another tab
/// put there first, the moment and the place that tab's write gave it, which this one cannot otherwise learn.
/// </summary>
public record CustomListItemAddedDto(DateTimeOffset AddedAt, int? Position, string? Note);

/// <summary>
/// One game on a published list, as everybody reads it: enough to draw a cover, a title and its year, and
/// what its owner said beside it.
/// </summary>
/// <remarks>
/// Slim rather than a <see cref="GameDto"/>, because the page renders on the server and every game it
/// carries is in the document twice, once drawn and once for hydration: a list of 250 full games would be
/// half a megabyte. The order is the list's, carried by the order of the games and by nothing else, as the
/// favourites' is (ADR 0064); a ranked list's numbers are drawn from it.
/// </remarks>
public record PublicCustomListGameDto(int Id, string Title, string? CoverImageUrl, DateOnly? ReleaseDate, string? Note);

/// <summary>Who made a published list, as its page names them.</summary>
public record PublicCustomListOwnerDto(string PublicId, string UserName, string? DisplayName, string? AvatarUrl);

/// <summary>
/// A published list, as anybody on the internet may read it (spec §7).
/// </summary>
/// <param name="Owner">
/// Who made it, or null for one of the site's own, which carries the site's name and says nothing of the
/// account it sits under (spec §13). The null is the whole mark: a flag beside it could disagree with it.
/// </param>
/// <param name="Total">
/// How many games are on it, including any the game cache cannot describe now. Zero is what makes the
/// page <c>noindex</c>, and what keeps it out of the sitemap.
/// </param>
public record PublicCustomListDto(
    string ListId,
    string Name,
    string? Description,
    bool IsRanked,
    DateTimeOffset PublishedAt,
    DateTimeOffset UpdatedAt,
    PublicCustomListOwnerDto? Owner,
    int Total,
    IReadOnlyList<PublicCustomListGameDto> Games);

/// <summary>One published list on its owner's profile: its words, how many games it holds and the first covers.</summary>
public record PublicCustomListSummaryDto(
    string ListId,
    string Name,
    string? Description,
    bool IsRanked,
    DateTimeOffset PublishedAt,
    int Games,
    IReadOnlyList<GameRefDto> Covers);

/// <summary>
/// A public profile's published lists, newest published first (spec §10.4). A request of its own, as the
/// favourites are, because the covers are the half that needs the game cache.
/// </summary>
public record PublicCustomListsDto(string UserName, IReadOnlyList<PublicCustomListSummaryDto> Lists);
