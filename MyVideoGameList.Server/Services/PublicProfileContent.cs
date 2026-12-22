using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.Services;

/// <summary>
/// What a public profile shows, as the rows behind it: the one place that decides which entries a
/// public figure counts, and which profiles have anything on them at all.
/// </summary>
/// <remarks>
/// <para>
/// <b>A custom list is shown only through <see cref="PublishedLists"/></b>, three gates in one predicate
/// (spec §6), and counts towards a listed profile once it holds a game.
/// </para>
/// <para>
/// <b>An entry counts publicly only when it holds something the page shows</b>: a status, a score, a
/// playthrough, or a review published on it. Notes and an ownership are the owner's alone (ADR 0030
/// §3), and so are tags (ADR 0065 §7) and a private review; an entry holding nothing else is a fact
/// nobody published. Counting it would let a private act move a public number, and could turn an
/// empty profile into a listed one, so it is left out of both (#346). The owner's own statistics still
/// count every entry: <see cref="StatsService"/> reads the table and not this.
/// </para>
/// <para>
/// <b>One test of an empty profile, run in two places.</b> The sitemap lists
/// <see cref="ListedProfiles"/>, and the public profile carries whether its account is among them, so
/// the page marks <c>noindex</c> exactly the profiles the sitemap leaves out rather than restating the
/// test in TypeScript. A sitemap that lists a page marked <c>noindex</c> is an error in every search
/// console (ADR 0036 §4).
/// </para>
/// <para>
/// Queries rather than predicates, so that every caller composes the same SQL: EF inlines a captured
/// <see cref="IQueryable{T}"/> as a subquery. None says <c>AsNoTracking</c>, since each is also a
/// subquery of another; a caller that reads entities says it. PostgreSQL runs them in the integration
/// suite's <c>PublicFiguresFlowTests</c>.
/// </para>
/// </remarks>
internal static class PublicProfileContent
{
    /// <summary>
    /// Every review a public profile shows, of every account: public, and not hidden by an admin
    /// (ADR 0076). Whether the profile itself is public is the caller's gate.
    /// </summary>
    public static IQueryable<Review> PublishedReviews(ApplicationDbContext db) =>
        db.Reviews
            .Where(r => r.Visibility == ReviewVisibility.Public && r.HiddenAt == null);

    /// <summary>
    /// Every custom list anybody but its owner may see: public, its owner's profile public, and not hidden
    /// by an admin (spec §6, ADR 0117). The one predicate every public read of a list draws, in its query.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="PublishedReviews"/>, the profile's gate is in it. A review is only ever read
    /// through a profile that has already been found public; a list is also read by its own address, by
    /// the sitemap and by the report endpoint, and each of those would otherwise have to remember the
    /// owner. Drawn again under a profile that is already public, it costs a join and changes nothing.
    /// <para>
    /// <b>A curated list is not asked for its profile</b>: it names the site and not its owner (spec §13), so
    /// the admin's profile can stay private. Whoever reads through this must therefore not answer with a
    /// curated list's owner, and a read that is about an owner goes through <see cref="ProfileLists"/>.
    /// </para>
    /// </remarks>
    public static IQueryable<CustomList> PublishedLists(ApplicationDbContext db) =>
        db.CustomLists
            .Where(l => l.Visibility == CustomListVisibility.Public
                && l.HiddenAt == null
                && (l.IsCurated || l.User.ProfileVisibility == ProfileVisibility.Public));

    /// <summary>
    /// The published lists that are their owner's to be known by: every one but the curated, whose owner no
    /// public answer names. What a profile shows and counts, and what can be reported. Finding a curated list
    /// through its owner, or its owner through a report of it, would say whose account the site's lists are.
    /// </summary>
    public static IQueryable<CustomList> ProfileLists(ApplicationDbContext db) =>
        PublishedLists(db).Where(l => !l.IsCurated);

    /// <summary>
    /// Every published list that holds a game, the curated included: what the sitemap lists. A list's own
    /// page and its owner's profile show an empty one; neither asks to have it indexed.
    /// </summary>
    public static IQueryable<CustomList> ListedLists(ApplicationDbContext db) =>
        PublishedLists(db).Where(l => db.CustomListItems.Any(i => i.CustomListId == l.Id));

    /// <summary>
    /// Every entry, of every account, that holds something a public profile shows. Scope it to one
    /// account with a further <c>Where</c> on <see cref="UserGameEntry.UserId"/>.
    /// </summary>
    public static IQueryable<UserGameEntry> ShownEntries(ApplicationDbContext db)
    {
        var published = PublishedReviews(db);

        // Keyed on the entry alone: a playthrough and a review reach their entry by a composite key
        // that includes the owner (ADR 0025 §3), so one with this entry's id is this entry's owner's.
        return db.UserGameEntries
            .Where(e => e.StatusId != null
                || e.Score != null
                || db.UserGamePlaythroughs.Any(p => p.UserGameEntryId == e.Id)
                || published.Any(r => r.UserGameEntryId == e.Id));
    }

    /// <summary>
    /// The profiles worth a place in a search index: public, named, and with something on them — an
    /// entry from <see cref="ShownEntries"/>, a favourite, which needs no entry (ADR 0029), or a published
    /// list that holds a game, which needs none either (spec §10.4). A curated list is not on the profile and
    /// does not count. A wishlist alone is not enough: its
    /// size is all a profile shows of it.
    /// </summary>
    public static IQueryable<ApplicationUser> ListedProfiles(ApplicationDbContext db)
    {
        var shown = ShownEntries(db);
        var lists = ListedLists(db).Where(l => !l.IsCurated);

        return db.Users
            .Where(u => u.ProfileVisibility == ProfileVisibility.Public && u.UserName != null)
            .Where(u => shown.Any(e => e.UserId == u.Id)
                || db.UserFavourites.Any(f => f.UserId == u.Id)
                || lists.Any(l => l.UserId == u.Id));
    }
}
