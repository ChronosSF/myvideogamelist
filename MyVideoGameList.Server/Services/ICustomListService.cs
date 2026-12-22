using MyVideoGameList.Server.DTOs;

namespace MyVideoGameList.Server.Services;

/// <summary>How a write to one of the owner's lists ended.</summary>
/// <param name="List">The list as it now stands, when it was saved.</param>
/// <param name="Problem">The sentence to show beside <paramref name="Field"/>, when it was refused.</param>
/// <param name="Missing">No such list of this owner's: another account's is simply not found.</param>
public sealed record CustomListWriteResult(OwnCustomListDto? List, string? Field, string? Problem, bool Missing)
{
    public static CustomListWriteResult Saved(OwnCustomListDto list) => new(list, null, null, false);

    public static CustomListWriteResult Refused(string field, string problem) => new(null, field, problem, false);

    public static readonly CustomListWriteResult NotFound = new(null, null, null, true);
}

/// <summary>How putting a game on a list ended.</summary>
public sealed record CustomListAddResult(CustomListItemAddedDto? Item, string? Problem, bool Missing)
{
    public static CustomListAddResult Added(CustomListItemAddedDto item) => new(item, null, false);

    public static CustomListAddResult Refused(string problem) => new(null, problem, false);

    public static readonly CustomListAddResult NotFound = new(null, null, true);
}

/// <summary>
/// What became of a pasted block: the list it made, or every sentence saying what is wrong with it, those
/// about the block as a whole first and then the rest by line.
/// </summary>
public sealed record CuratedListResult(OwnCustomListDto? List, IReadOnlyList<string> Problems)
{
    public static CuratedListResult Made(OwnCustomListDto list) => new(list, []);

    public static CuratedListResult Refused(IReadOnlyList<string> problems) => new(null, problems);
}

/// <summary>
/// The owner's side of their custom lists: making them, writing their words and visibility, and putting
/// games on them in an order (spec §3 to §8, ADR 0117).
/// </summary>
/// <remarks>
/// Every method is scoped by the owner's account id in its own predicate, and a list is named by its public
/// id. Nothing here writes a <c>UserGameEvent</c> or an entry: a list is not a status (ADR 0018). What
/// withdraws something published sends it to the edge after it commits, through <c>ProfileWithdrawals</c>.
/// </remarks>
public interface ICustomListService
{
    /// <param name="cap">How many lists this account may hold, or null for none (<c>CustomListPolicy.CapFor</c>).</param>
    Task<OwnCustomListsDto> GetListsAsync(string userId, int? cap, CancellationToken cancellationToken = default);

    /// <summary>One list with its games, or null when the owner has no list of that id.</summary>
    Task<OwnCustomListDetailDto?> GetListAsync(string userId, string listId, CancellationToken cancellationToken = default);

    /// <summary>Makes a private list, with a first game on it if one is named. Refused at the cap.</summary>
    Task<CustomListWriteResult> CreateAsync(
        string userId, NewCustomListDto input, int? cap, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes one of the site's own lists from a pasted block (spec §13.2): private, curated, and in the lines'
    /// order. All of it or none: every problem in the block is named, and nothing is made while there is one.
    /// </summary>
    Task<CuratedListResult> CreateCuratedAsync(
        string userId, string text, int? cap, CancellationToken cancellationToken = default);

    /// <summary>Writes the list's name, description, ranking and visibility, stamping its first publication.</summary>
    Task<CustomListWriteResult> UpdateAsync(
        string userId, string listId, CustomListDetailsDto input, CancellationToken cancellationToken = default);

    /// <summary>Deletes the list and every game on it. False when there was no such list.</summary>
    Task<bool> DeleteAsync(string userId, string listId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a game on the list, or answers with where it already is. Refused when the list is full.
    /// </summary>
    Task<CustomListAddResult> AddGameAsync(
        string userId, string listId, int gameId, CancellationToken cancellationToken = default);

    /// <summary>Takes a game off the list. False when the list is not the owner's or the game is not on it.</summary>
    Task<bool> RemoveGameAsync(string userId, string listId, int gameId, CancellationToken cancellationToken = default);

    /// <summary>Writes or clears the note beside a game. False when the list or the game is not there.</summary>
    Task<bool> SetNoteAsync(
        string userId, string listId, int gameId, string? note, CancellationToken cancellationToken = default);

    /// <summary>Puts some of the list's games where the owner arranged them. False when there is no such list.</summary>
    Task<bool> SetPositionsAsync(
        string userId, string listId, IReadOnlyCollection<PositionDto> positions, CancellationToken cancellationToken = default);
}
