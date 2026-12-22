using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services.Edge;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// Reads and writes a member's <see cref="CustomList"/> rows and the <see cref="CustomListItem"/> rows on
/// them.
/// </summary>
/// <remarks>
/// <para>
/// A service of its own, as the tags and the favourites have: a list shares nothing with the five statuses
/// but the game ids on it (spec §1). <b>Nothing here writes a <see cref="UserGameEvent"/> or an entry</b>,
/// and adding a game to a list is not in the owner's history, which is about playing (spec §2).
/// </para>
/// <para>
/// Games on a list render through <see cref="IGameCacheService"/>, never IGDB, so a list survives an IGDB
/// outage (ADR 0035), and an id is never checked on the way in, as the wishlist's and the favourites' are
/// not (spec §17, the working answer): a game the cache cannot describe is skipped where it is drawn.
/// </para>
/// <para>
/// <b>A write that takes back something published sends it to the edge after it commits</b>, through
/// <see cref="ProfileWithdrawals"/>: a list made private, renamed, re-described, a note rewritten or a game
/// taken off, while it was shown, and any delete. Adding a game takes nothing back and sends nothing
/// (spec §11).
/// </para>
/// <para>
/// <b>One of the site's own lists is written only by an admin of today</b> (spec §13.1): owning it is not
/// enough, because its words are published under the site's name. So every write but two asks
/// <see cref="NotTheirsToWrite"/>, here rather than in the controller, so that a write added later is beside
/// the ones that do. The two are making it private and deleting it, which are withdrawals, and a withdrawal is
/// never refused (ADR 0081).
/// </para>
/// </remarks>
public class CustomListService(
    ApplicationDbContext db,
    IGameCacheService gameCache,
    ProfileWithdrawals withdrawals,
    AdminAccounts admins,
    TimeProvider clock) : ICustomListService
{
    /// <summary>How many times a new list's public id is drawn before the create gives up.</summary>
    private const int IdDraws = 5;

    /// <summary>
    /// The order a list's games are shown in, by every read: the placed by position, then the rest oldest
    /// added first, as an unplaced backlog game queues (spec §5), and the game id breaking whatever is left.
    /// </summary>
    /// <remarks>
    /// "No position" is put after every position explicitly, for the reason the favourites give: PostgreSQL
    /// sorts nulls last on an ascending key and the in-memory provider the tests run on sorts them first.
    /// </remarks>
    internal static IOrderedQueryable<CustomListItem> InListOrder(IQueryable<CustomListItem> items) =>
        items
            .OrderBy(i => i.Position == null)
            .ThenBy(i => i.Position)
            .ThenBy(i => i.AddedAt)
            .ThenBy(i => i.GameId);

    public async Task<OwnCustomListsDto> GetListsAsync(
        string userId, int? cap, CancellationToken cancellationToken = default)
    {
        var lists = await db.CustomLists
            .AsNoTracking()
            .Where(l => l.UserId == userId)
            .OrderBy(l => l.CreatedAt)
            .ThenBy(l => l.Id)
            .ToListAsync(cancellationToken);

        var games = await GameIdsAsync(userId, null, cancellationToken);

        return new OwnCustomListsDto(
            lists.Select(l => Summary(l, games.GetValueOrDefault(l.Id) ?? [])).ToList(),
            cap);
    }

    public async Task<OwnCustomListDetailDto?> GetListAsync(
        string userId, string listId, CancellationToken cancellationToken = default)
    {
        if (!PublicIdPolicy.IsWellFormed(listId)) return null;

        var list = await db.CustomLists
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.UserId == userId && l.PublicId == listId, cancellationToken);
        if (list is null) return null;

        var items = await InListOrder(db.CustomListItems
                .AsNoTracking()
                .Where(i => i.UserId == userId && i.CustomListId == list.Id))
            .ToListAsync(cancellationToken);

        var games = items.Count == 0
            ? []
            : (await gameCache.GetGamesAsync(items.Select(i => i.GameId).Distinct().ToList(), cancellationToken))
                .ToDictionary(g => g.Id);

        return new OwnCustomListDetailDto(
            Summary(list, items.Select(i => i.GameId).ToList()),
            items
                .Select(i => games.TryGetValue(i.GameId, out var game)
                    ? new CustomListItemDto(game, i.Note, i.AddedAt, i.Position)
                    : null)
                .OfType<CustomListItemDto>()
                .ToList());
    }

    public async Task<CustomListWriteResult> CreateAsync(
        string userId, NewCustomListDto input, int? cap, CancellationToken cancellationToken = default)
    {
        // The DTO's attributes have already refused all of these. Refused again here, as a sentence rather
        // than an exception, so that no caller can store words the policy would not take.
        if (CustomListPolicy.NameProblem(input.Name) is { } nameProblem)
            return CustomListWriteResult.Refused(nameof(NewCustomListDto.Name), nameProblem);
        if (CustomListPolicy.DescriptionProblem(input.Description) is { } descriptionProblem)
            return CustomListWriteResult.Refused(nameof(NewCustomListDto.Description), descriptionProblem);

        if (await CapProblemAsync(userId, cap, cancellationToken) is { } capProblem)
            return CustomListWriteResult.Refused(nameof(NewCustomListDto.Name), capProblem);

        var now = clock.GetUtcNow();
        var list = new CustomList
        {
            UserId = userId,
            PublicId = await FreePublicIdAsync(cancellationToken),
            Name = CustomListPolicy.NormaliseName(input.Name)!,
            Description = CustomListPolicy.NormaliseDescription(input.Description),
            Visibility = CustomListVisibility.Private,
            IsRanked = input.IsRanked,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.CustomLists.Add(list);

        if (input.GameId is int gameId)
        {
            // Through the navigation, so that EF fills both halves of the composite key once the list has
            // its id.
            db.CustomListItems.Add(new CustomListItem { UserId = userId, List = list, GameId = gameId, AddedAt = now });
        }

        await db.SaveChangesAsync(cancellationToken);

        return CustomListWriteResult.Saved(Summary(list, input.GameId is int added ? [added] : []));
    }

    /// <remarks>
    /// <para>
    /// Every problem at once and nothing made while there is one (spec §13.2): what the block says of itself,
    /// from <see cref="CuratedListBlock"/>, and then what IGDB says of its ids, whatever the first found, so
    /// that one paste is enough to learn everything that is wrong with it.
    /// </para>
    /// <para>
    /// <b>The cache never says that IGDB did not answer</b>: a game it could not ask about is absent from its
    /// answer exactly as one that does not exist is. The row tells them apart. IGDB having no such game leaves
    /// a tombstone, a row with no payload (ADR 0035), and a failure leaves none, so an id with no tombstone is
    /// reported as not checked rather than as wrong.
    /// </para>
    /// <para>
    /// The list and its games are one save, and so one transaction. Every item is given its position, because
    /// they all join at one moment and would otherwise be ordered by their ids.
    /// </para>
    /// </remarks>
    public async Task<CuratedListResult> CreateCuratedAsync(
        string userId, string text, int? cap, CancellationToken cancellationToken = default)
    {
        var block = CuratedListBlock.Parse(text);
        var problems = block.Problems.ToList();

        // A block past the most games a list holds is refused already; the bound here is on what IGDB is asked.
        var asked = block.Games.Take(CustomListPolicy.MaxGames).ToList();
        problems.AddRange(await UnknownGamesAsync(asked, cancellationToken));
        if (await CapProblemAsync(userId, cap, cancellationToken) is { } capProblem) problems.Add(new(null, capProblem));

        if (problems.Count > 0)
        {
            // What has no line of its own is about the block as a whole, and comes first.
            return CuratedListResult.Refused(problems.OrderBy(p => p.Line ?? 0).Select(p => p.Sentence).ToList());
        }

        var now = clock.GetUtcNow();
        var list = new CustomList
        {
            UserId = userId,
            PublicId = await FreePublicIdAsync(cancellationToken),
            Name = CustomListPolicy.NormaliseName(block.Name)!,
            Description = CustomListPolicy.NormaliseDescription(block.Description),
            Visibility = CustomListVisibility.Private,
            IsRanked = block.IsRanked,
            IsCurated = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.CustomLists.Add(list);
        db.CustomListItems.AddRange(block.Games.Select((game, index) => new CustomListItem
        {
            UserId = userId,
            List = list,
            GameId = game.GameId,
            Note = CustomListPolicy.NormaliseNote(game.Note),
            Position = (index + 1) * HandOrder.Step,
            AddedAt = now,
        }));

        await db.SaveChangesAsync(cancellationToken);

        return CuratedListResult.Made(Summary(list, block.Games.Select(g => g.GameId).ToList()));
    }

    public async Task<IReadOnlyList<CuratedListDto>> GetCuratedAsync(CancellationToken cancellationToken = default) =>
        await db.CustomLists
            .AsNoTracking()
            .Where(l => l.IsCurated)
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Select(l => new CuratedListDto(
                l.PublicId, l.Name, l.Visibility, l.HiddenAt != null,
                db.CustomListItems.Count(i => i.CustomListId == l.Id), l.User.UserName!))
            .ToListAsync(cancellationToken);

    /// <summary>The block's games that cannot go on a list: those IGDB does not have, and those it could not be asked about.</summary>
    private async Task<List<CuratedListProblem>> UnknownGamesAsync(
        IReadOnlyList<CuratedListGame> games, CancellationToken cancellationToken)
    {
        if (games.Count == 0) return [];

        var known = (await gameCache.GetGamesAsync(games.Select(g => g.GameId).ToList(), cancellationToken))
            .Select(g => g.Id)
            .ToHashSet();
        var missing = games.Where(g => !known.Contains(g.GameId)).ToList();
        if (missing.Count == 0) return [];

        var missingIds = missing.Select(g => g.GameId).ToList();
        var tombstones = (await db.CachedGames
                .AsNoTracking()
                .Where(g => missingIds.Contains(g.GameId) && g.Payload == null)
                .Select(g => g.GameId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        return missing
            .Select(g => new CuratedListProblem(g.Line, tombstones.Contains(g.GameId)
                ? $"IGDB has no game with the id {g.GameId}."
                : $"The id {g.GameId} could not be checked, because IGDB did not answer. Try again in a moment."))
            .ToList();
    }

    /// <summary>Why this account can have no more lists, or null when it can.</summary>
    private async Task<string?> CapProblemAsync(string userId, int? cap, CancellationToken cancellationToken) =>
        cap is int most && await db.CustomLists.CountAsync(l => l.UserId == userId, cancellationToken) >= most
            ? $"You have {most} lists, which is as many as an account can hold. Delete one to make room for another."
            : null;

    public async Task<CustomListWriteResult> UpdateAsync(
        string userId, string listId, CustomListDetailsDto input, CancellationToken cancellationToken = default)
    {
        if (CustomListPolicy.NameProblem(input.Name) is { } nameProblem)
            return CustomListWriteResult.Refused(nameof(CustomListDetailsDto.Name), nameProblem);
        if (CustomListPolicy.DescriptionProblem(input.Description) is { } descriptionProblem)
            return CustomListWriteResult.Refused(nameof(CustomListDetailsDto.Description), descriptionProblem);

        var list = await FindAsync(userId, listId, cancellationToken);
        if (list is null) return CustomListWriteResult.NotFound;

        var name = CustomListPolicy.NormaliseName(input.Name)!;
        var description = CustomListPolicy.NormaliseDescription(input.Description);
        var isRanked = input.IsRanked;
        var now = clock.GetUtcNow();

        if (NotTheirsToWrite(list))
        {
            // Making it private is still theirs, and is taken alone: the words sent beside it are whatever the
            // tab was showing, and neither a stale one nor a changed one may stand in a withdrawal's way.
            if (list.Visibility == CustomListVisibility.Public && input.Visibility == CustomListVisibility.Private)
                (name, description, isRanked) = (list.Name, list.Description, list.IsRanked);
            else if (name != list.Name || description != list.Description || isRanked != list.IsRanked
                || input.Visibility != list.Visibility)
            {
                return CustomListWriteResult.NotAnAdmin;
            }
        }

        // Decided from the row as it was read, as a review's withdrawal is: only what was shown can be
        // taken back. A description added where there was none takes nothing back.
        var wasShown = Shown(list);
        var renamed = list.Name != name;
        var redescribed = list.Description is not null && list.Description != description;

        if (renamed || list.Description != description || list.IsRanked != isRanked) list.UpdatedAt = now;

        list.Name = name;
        list.Description = description;
        list.IsRanked = isRanked;
        list.Visibility = input.Visibility;

        // Stamped once, the first time, and never again: "newest" is built on it (spec §6).
        if (input.Visibility == CustomListVisibility.Public && list.PublishedAt is null) list.PublishedAt = now;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Deleted by another of the owner's requests between the read and the write: the same answer as a
            // list that was never there, rather than a 500 for one that has gone.
            return CustomListWriteResult.NotFound;
        }

        if (wasShown)
        {
            if (list.Visibility != CustomListVisibility.Public)
                await withdrawals.ListWithdrawnAsync(list, ListWithdrawal.MadePrivate);
            else if (renamed)
                await withdrawals.ListWithdrawnAsync(list, ListWithdrawal.Renamed);
            else if (redescribed)
                await withdrawals.ListWithdrawnAsync(list, ListWithdrawal.Edited);
        }

        var games = await GameIdsAsync(userId, list.Id, cancellationToken);
        return CustomListWriteResult.Saved(Summary(list, games.GetValueOrDefault(list.Id) ?? []));
    }

    public async Task<bool> DeleteAsync(string userId, string listId, CancellationToken cancellationToken = default)
    {
        var list = await FindAsync(userId, listId, cancellationToken);
        if (list is null) return false;

        // The games on it, and every report of it, go by the database's cascade.
        db.CustomLists.Remove(list);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Already deleted by another request: the list is gone, which is what was asked, and that
            // request owes the withdrawal.
            return false;
        }

        // Whatever it was when this read it, as a review's delete (ADR 0058 §1): another request of the
        // owner's can publish it between that read and the delete. Asked of the profile after the commit.
        await withdrawals.ListWithdrawnAsync(list, ListWithdrawal.Deleted);
        return true;
    }

    public async Task<CustomListAddResult> AddGameAsync(
        string userId, string listId, int gameId, CancellationToken cancellationToken = default)
    {
        var list = await FindAsync(userId, listId, cancellationToken);
        if (list is null) return CustomListAddResult.NotFound;
        if (NotTheirsToWrite(list)) return CustomListAddResult.NotAnAdmin;

        // Already there, from a second press or another tab: that is the answer, and the moment and place
        // it already has, which the tab asking cannot otherwise learn.
        if (await ItemAsync(list.Id, gameId, cancellationToken) is { } existing) return CustomListAddResult.Added(existing);

        if (await db.CustomListItems.CountAsync(i => i.CustomListId == list.Id, cancellationToken) >= CustomListPolicy.MaxGames)
        {
            return CustomListAddResult.Refused(
                $"This list holds {CustomListPolicy.MaxGames} games, which is as many as a list can. Take one off to make room.");
        }

        var now = clock.GetUtcNow();
        var item = new CustomListItem { CustomListId = list.Id, UserId = userId, GameId = gameId, AddedAt = now };
        db.CustomListItems.Add(item);
        list.UpdatedAt = now;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two requests both passed the check above and only one insert could win the key: losing that race
            // is the answer above, not a 500 — confirmed by reading again rather than by a provider's error
            // code, as GameAxisStore does, so anything else is rethrown. A list deleted meanwhile is the 404.
            db.ChangeTracker.Clear();

            if (await ItemAsync(list.Id, gameId, cancellationToken) is { } winner) return CustomListAddResult.Added(winner);
            if (await FindAsync(userId, listId, cancellationToken) is null) return CustomListAddResult.NotFound;
            throw;
        }

        return CustomListAddResult.Added(new CustomListItemAddedDto(item.AddedAt, item.Position, item.Note));
    }

    public async Task<CustomListItemWrite> RemoveGameAsync(
        string userId, string listId, int gameId, CancellationToken cancellationToken = default)
    {
        var list = await FindAsync(userId, listId, cancellationToken);
        if (list is null) return CustomListItemWrite.NotFound;
        if (NotTheirsToWrite(list)) return CustomListItemWrite.AdminsOnly;

        var item = await db.CustomListItems
            .FirstOrDefaultAsync(i => i.UserId == userId && i.CustomListId == list.Id && i.GameId == gameId, cancellationToken);
        if (item is null) return CustomListItemWrite.NotFound;

        db.CustomListItems.Remove(item);
        list.UpdatedAt = clock.GetUtcNow();

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Taken off already, or the list deleted, by another request: the game is off it either way, and
            // that request owes whatever withdrawal there was.
            return CustomListItemWrite.NotFound;
        }

        if (Shown(list)) await withdrawals.ListWithdrawnAsync(list, ListWithdrawal.Edited);
        return CustomListItemWrite.Done;
    }

    public async Task<CustomListItemWrite> SetNoteAsync(
        string userId, string listId, int gameId, string? note, CancellationToken cancellationToken = default)
    {
        // The DTO's attribute refused a note the policy would not take; this is for any other caller.
        if (CustomListPolicy.NoteProblem(note) is not null) return CustomListItemWrite.NotFound;

        var list = await FindAsync(userId, listId, cancellationToken);
        if (list is null) return CustomListItemWrite.NotFound;
        if (NotTheirsToWrite(list)) return CustomListItemWrite.AdminsOnly;

        var item = await db.CustomListItems
            .FirstOrDefaultAsync(i => i.UserId == userId && i.CustomListId == list.Id && i.GameId == gameId, cancellationToken);
        if (item is null) return CustomListItemWrite.NotFound;

        var next = CustomListPolicy.NormaliseNote(note);
        if (item.Note == next) return CustomListItemWrite.Done;

        // Only a note the page has shown can be taken back: writing one where there was none withdraws nothing.
        var takesBack = item.Note is not null && Shown(list);

        item.Note = next;
        list.UpdatedAt = clock.GetUtcNow();

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CustomListItemWrite.NotFound;
        }

        if (takesBack) await withdrawals.ListWithdrawnAsync(list, ListWithdrawal.Edited);
        return CustomListItemWrite.Done;
    }

    /// <remarks>
    /// The list's own games are the list, so the only game passed over is one taken off since the client last
    /// looked. The store scopes to the owner in its own predicate (ADR 0054), and an order is not a withdrawal:
    /// a ranked list's new numbers wait out the edge's window like any other change of content.
    /// </remarks>
    public async Task<CustomListItemWrite> SetPositionsAsync(
        string userId, string listId, IReadOnlyCollection<PositionDto> positions, CancellationToken cancellationToken = default)
    {
        var list = await FindAsync(userId, listId, cancellationToken);
        if (list is null) return CustomListItemWrite.NotFound;
        if (NotTheirsToWrite(list)) return CustomListItemWrite.AdminsOnly;

        // In the store's save, so the list's moment moves with its order or not at all, and only for an order
        // that names a game still on it: one from a stale tab moves nothing, so it says nothing was updated.
        var gameIds = positions.Select(p => p.GameId).ToList();
        if (await db.CustomListItems.AnyAsync(i => i.CustomListId == list.Id && gameIds.Contains(i.GameId), cancellationToken))
            list.UpdatedAt = clock.GetUtcNow();

        await HandOrderStore.WriteAsync(
            db, db.CustomListItems.Where(i => i.CustomListId == list.Id), userId, positions, cancellationToken);
        return CustomListItemWrite.Done;
    }

    /// <summary>The owner's list of this public id, tracked, or null — for one that cannot be an id, without a query.</summary>
    private async Task<CustomList?> FindAsync(string userId, string listId, CancellationToken cancellationToken) =>
        PublicIdPolicy.IsWellFormed(listId)
            ? await db.CustomLists.FirstOrDefaultAsync(l => l.UserId == userId && l.PublicId == listId, cancellationToken)
            : null;

    /// <summary>
    /// Whether the list is one of the site's own and its owner no longer an admin, or not yet one: read from the
    /// configuration at every write, so an account that stops being named stops writing at its next request.
    /// </summary>
    private bool NotTheirsToWrite(CustomList list) => list.IsCurated && !admins.IsAdmin(list.UserId);

    /// <summary>
    /// Whether anybody but the owner could see the list as it was read: public and not hidden. The profile's
    /// gate is <see cref="ProfileWithdrawals"/>'s, which asks after the commit.
    /// </summary>
    private static bool Shown(CustomList list) =>
        list.Visibility == CustomListVisibility.Public && list.HiddenAt is null;

    private Task<CustomListItemAddedDto?> ItemAsync(int listId, int gameId, CancellationToken cancellationToken) =>
        db.CustomListItems
            .AsNoTracking()
            .Where(i => i.CustomListId == listId && i.GameId == gameId)
            .Select(i => new CustomListItemAddedDto(i.AddedAt, i.Position, i.Note))
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>The games on each of the owner's lists, or on one of them, in each list's order.</summary>
    private async Task<Dictionary<int, List<int>>> GameIdsAsync(
        string userId, int? listId, CancellationToken cancellationToken)
    {
        var items = db.CustomListItems.AsNoTracking().Where(i => i.UserId == userId);
        if (listId is int id) items = items.Where(i => i.CustomListId == id);

        var rows = await InListOrder(items)
            .Select(i => new { i.CustomListId, i.GameId })
            .ToListAsync(cancellationToken);

        // GroupBy keeps the order of the rows within each group, which is each list's own.
        return rows
            .GroupBy(r => r.CustomListId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.GameId).ToList());
    }

    /// <summary>
    /// A public id no list holds yet. Drawn as a profile's is; with 30^12 of them a second draw is all but
    /// never needed, and the unique index refuses a clash between two creates at once regardless.
    /// </summary>
    private async Task<string> FreePublicIdAsync(CancellationToken cancellationToken)
    {
        for (var draw = 1; ; draw++)
        {
            var id = PublicIdPolicy.New();
            if (draw >= IdDraws || !await db.CustomLists.AnyAsync(l => l.PublicId == id, cancellationToken)) return id;
        }
    }

    internal static OwnCustomListDto Summary(CustomList list, IReadOnlyList<int> gameIds) =>
        new(
            list.PublicId,
            list.Name,
            list.Description,
            list.Visibility,
            list.IsRanked,
            list.CreatedAt,
            list.UpdatedAt,
            list.PublishedAt,
            list.HiddenAt is not null,
            gameIds,
            list.IsCurated);
}
