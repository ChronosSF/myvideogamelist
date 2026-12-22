using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// The pages this site asks to have indexed: the games somebody here tracks, and the profiles
/// their owners have published.
/// </summary>
/// <remarks>
/// <para>
/// <b>Games come from <c>CachedGames</c>, not from IGDB.</b> A page that only repeats what IGDB
/// says about a game is a page every other IGDB-backed site also has, and asking for the whole
/// catalogue to be indexed would be asking for that many copies. The games in the cache are the
/// ones a member has put on a list, a wishlist or a shelf of favourites — the pages that have, or
/// are about to have, something of ours on them. It also means listing them costs no IGDB call,
/// so the sitemap answers while IGDB does not. A tombstone is a game IGDB no longer has, whose
/// page is a 404, so it is left out.
/// </para>
/// <para>
/// <b>Membership names nobody.</b> A game being listed says that somebody here tracks it, never
/// who, and a private profile's games are in the cache beside everybody else's. That is the same
/// reading ADR 0028 gives an aggregate score, with the same caveat it records: at a handful of
/// members the set is small enough to be one person's library, unattributed.
/// </para>
/// <para>
/// <b>Profiles pass both gates the page itself has.</b> Public, because a private profile is a
/// 404 and listing its name would answer the question that 404 exists to refuse (ADR 0027). And
/// not empty, because a sitemap is a list of pages worth indexing, and the profile page marks an
/// empty one <c>noindex</c>. Both are <see cref="PublicProfileContent.ListedProfiles"/>, and the
/// profile page reads its answer from the profile's <c>Listed</c> rather than deciding for itself,
/// since a search console reports every page listed here and marked <c>noindex</c> as an error.
/// What counts as something on a profile is only what the profile shows, so notes, an ownership,
/// tags or a private review list nobody (#346).
/// </para>
/// <para>
/// <b>Custom lists pass all three of their gates and hold a game</b> (ADR 0117): public, on a public
/// profile, not hidden by an admin, and not empty, which is
/// <see cref="PublicProfileContent.ListedLists"/>. The page marks an empty list <c>noindex</c> from its
/// own total, which is the same test. A curated list is among them whatever its owner's profile, and a line
/// names a list and never its owner (spec §13).
/// </para>
/// </remarks>
public class SitemapService(ApplicationDbContext db) : ISitemapService
{
    /// <summary>
    /// How many URLs one sitemap file carries. The protocol allows 50,000; a fifth of that keeps
    /// one response to well under a megabyte and costs nothing, because the index may name 50,000
    /// files.
    /// </summary>
    internal const int PageSize = 10_000;

    public async Task<SitemapSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var games = await ListedGames().CountAsync(cancellationToken);
        var profiles = await ListedProfiles().CountAsync(cancellationToken);
        var lists = await ListedLists().CountAsync(cancellationToken);

        return new SitemapSummaryDto(games, profiles, PageSize, lists);
    }

    public async Task<IReadOnlyList<int>> GetGameIdsAsync(
        int page, CancellationToken cancellationToken = default)
    {
        if (OffsetFor(page) is not { } offset) return [];

        return await ListedGames()
            // By the key, so a file's contents do not depend on the order the database happens to
            // return rows in, and a game added later lands at the end of the last file.
            .OrderBy(g => g.GameId)
            .Skip(offset)
            .Take(PageSize)
            .Select(g => g.GameId)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SitemapProfileDto>> GetProfilesAsync(
        int page, CancellationToken cancellationToken = default)
    {
        if (OffsetFor(page) is not { } offset) return [];

        return await ListedProfiles()
            // By the account id rather than the name: a rename then changes one line of one file
            // instead of moving the account, and everybody after it, to a different one.
            .OrderBy(u => u.Id)
            .Skip(offset)
            .Take(PageSize)
            .Select(u => new SitemapProfileDto(u.PublicId, u.UserName!))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SitemapListDto>> GetListsAsync(
        int page, CancellationToken cancellationToken = default)
    {
        if (OffsetFor(page) is not { } offset) return [];

        return await ListedLists()
            // By the list's own key, as the profiles are by the account's: a rename changes a line rather
            // than moving the list and everything after it to another file.
            .OrderBy(l => l.Id)
            .Skip(offset)
            .Take(PageSize)
            .Select(l => new SitemapListDto(l.PublicId, l.Name))
            .ToListAsync(cancellationToken);
    }

    private IQueryable<CustomList> ListedLists() =>
        PublicProfileContent.ListedLists(db).AsNoTracking();

    private IQueryable<CachedGame> ListedGames() =>
        db.CachedGames
            .AsNoTracking()
            .Where(g => g.Payload != null);

    private IQueryable<ApplicationUser> ListedProfiles() =>
        PublicProfileContent.ListedProfiles(db).AsNoTracking();

    /// <summary>
    /// Where a page starts, or null when it starts past anything an <c>int</c> can skip to. The
    /// page arrives validated to be positive, not to be small, and <c>int.MaxValue</c> times the
    /// page size overflows into a negative offset that PostgreSQL refuses.
    /// </summary>
    private static int? OffsetFor(int page)
    {
        var offset = (long)(Math.Max(page, 1) - 1) * PageSize;
        return offset > int.MaxValue ? null : (int)offset;
    }
}
