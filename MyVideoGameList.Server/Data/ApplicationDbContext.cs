using System.Globalization;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.Data;

/// <summary>
/// Stores user-owned data only. Game metadata is not modelled here: IGDB is the source of
/// truth, and <see cref="UserGameEntry.GameId"/> holds an IGDB id rather than a local key.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ListStatuses"/> and <see cref="PlaythroughTypes"/> are the exceptions to "user-owned
/// data only": both are small system-owned lookups seeded by a migration, and they are what the
/// other tables key against.
/// </para>
/// <para>
/// <see cref="CachedGames"/> is the third exception and a different kind: a copy of what IGDB
/// answered, keyed on IGDB's own id, so that a shelf of somebody's games renders while IGDB is
/// unreachable. It is not a catalogue and nothing keys against it.
/// </para>
/// <para>
/// <see cref="CuratedEvents"/> and <see cref="ShowcaseNames"/> are the last: the release calendar's
/// reference data, entered by an admin rather than seeded, because what they hold — a store's sale
/// dates, the names of the shows worth watching — changes too often for a migration.
/// <see cref="ComingSoonPicks"/> is the home page's, of the same kind: the games the admin pinned to
/// its Coming soon panel or hid from it (ADR 0071).
/// </para>
/// </remarks>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<CachedGame> CachedGames { get; set; }
    public DbSet<ComingSoonPick> ComingSoonPicks { get; set; }
    public DbSet<ContentReport> ContentReports { get; set; }
    public DbSet<CuratedEvent> CuratedEvents { get; set; }
    public DbSet<CustomList> CustomLists { get; set; }
    public DbSet<CustomListItem> CustomListItems { get; set; }
    public DbSet<ImportJob> ImportJobs { get; set; }
    public DbSet<ImportRow> ImportRows { get; set; }
    public DbSet<ListStatus> ListStatuses { get; set; }
    public DbSet<PlaythroughType> PlaythroughTypes { get; set; }
    public DbSet<Review> Reviews { get; set; }
    public DbSet<ShowcaseName> ShowcaseNames { get; set; }
    public DbSet<Tag> Tags { get; set; }
    public DbSet<UserFavourite> UserFavourites { get; set; }
    public DbSet<UserGameEntry> UserGameEntries { get; set; }
    public DbSet<UserGameEntryTag> UserGameEntryTags { get; set; }
    public DbSet<UserGameEvent> UserGameEvents { get; set; }
    public DbSet<UserGamePlaythrough> UserGamePlaythroughs { get; set; }
    public DbSet<UserListSetting> UserListSettings { get; set; }
    public DbSet<UserListSortPreference> UserListSortPreferences { get; set; }
    public DbSet<UserWishlistItem> UserWishlistItems { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ConfigureApplicationUsers(modelBuilder);
        ConfigureCachedGames(modelBuilder);
        ConfigureListStatuses(modelBuilder);
        ConfigurePlaythroughTypes(modelBuilder);
        ConfigureReleaseCalendar(modelBuilder);
        ConfigureComingSoon(modelBuilder);

        // UserGameEntry: surrogate PK, with (UserId, GameId) kept unique by index rather than by
        // being the key. Children — playthroughs, reviews, tag links — hang off the single column;
        // cascade delete when the user is deleted.
        modelBuilder.Entity<UserGameEntry>().HasKey(e => e.Id);

        // An alternate key on (Id, UserId), which is what lets a child point at the entry *and*
        // its owner in one foreign key. Uniqueness is already guaranteed by Id alone, so this
        // constrains nothing new; it exists only to be referenced.
        modelBuilder.Entity<UserGameEntry>().HasAlternateKey(e => new { e.Id, e.UserId });

        modelBuilder.Entity<UserGameEntry>().HasIndex(e => new { e.UserId, e.GameId }).IsUnique();
        modelBuilder.Entity<UserGameEntry>()
            .HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Restrict, not cascade: statuses are seeded reference data and deleting one would take
        // every entry using it with it. Adding a status is fine; removing one should fail loudly.
        modelBuilder.Entity<UserGameEntry>()
            .HasOne(e => e.Status)
            .WithMany()
            .HasForeignKey(e => e.StatusId)
            .OnDelete(DeleteBehavior.Restrict);

        // A score out of 10 and an ownership from the known set, both enforced by the database as
        // well as by the API — the columns outlive any one validation attribute. The notes are
        // bounded to the playthrough notes' length, for the same reason.
        modelBuilder.Entity<UserGameEntry>().Property(e => e.Ownership).HasMaxLength(16);
        modelBuilder.Entity<UserGameEntry>().Property(e => e.Notes).HasMaxLength(2000);

        // The default is stated to the database as well as in the CLR property, for the reason
        // ProfileVisibility's is: a row inserted by a fixture or a support script should carry the
        // honest value rather than an empty one. No check constraint on purpose — see
        // `EntryOrigins`, whose set is open by construction because every new import preset adds a
        // value, and a constraint would turn each one into a migration (ADR 0037).
        modelBuilder.Entity<UserGameEntry>()
            .Property(e => e.Origin)
            .HasMaxLength(32)
            .HasDefaultValue(EntryOrigins.Manual);
        modelBuilder.Entity<UserGameEntry>()
            .ToTable(t =>
            {
                t.HasCheckConstraint(
                    "CK_UserGameEntries_Score_Range", "\"Score\" IS NULL OR (\"Score\" >= 1 AND \"Score\" <= 10)");
                t.HasCheckConstraint(
                    "CK_UserGameEntries_Ownership",
                    "\"Ownership\" IS NULL OR \"Ownership\" IN ('owned', 'subscription', 'borrowed')");

                // The hand order's bounds, for the reason the score has its: `HandOrder` promises that
                // any two stored positions can be added or subtracted without overflow, and only a
                // constraint makes that true of every row rather than of the rows the API wrote.
                t.HasCheckConstraint("CK_UserGameEntries_Position_Range", PositionInRange);

                // A score's moment belongs to the score beside it, so there is no moment without
                // one. Clearing a score clears both, and the history reads only rows that pass
                // this: a date left behind by a cleared score would be shown against whatever an
                // import put in the column next, as though it had been given then (ADR 0062).
                t.HasCheckConstraint(
                    "CK_UserGameEntries_ScoredAt_HasScore", "\"ScoredAt\" IS NULL OR \"Score\" IS NOT NULL");
            });

        // Sorting a list by "recently added" or "recently moved" is the default view, so both
        // sort keys are indexed per user.
        modelBuilder.Entity<UserGameEntry>().HasIndex(e => new { e.UserId, e.AddedAt });
        modelBuilder.Entity<UserGameEntry>().HasIndex(e => new { e.UserId, e.StatusChangedAt });

        // One game across every user — the question every community read asks, and the one no
        // other index here can answer: they all lead with UserId, so without this each of those
        // reads walks the whole table. GameId leads so the member reviews and the community times
        // can select a game's entries and join in from them; Score rides along so the score
        // distribution is read from the index alone. See ADR 0028.
        modelBuilder.Entity<UserGameEntry>().HasIndex(e => new { e.GameId, e.Score });

        ConfigureUserGameEvents(modelBuilder);
        ConfigureUserGamePlaythroughs(modelBuilder);
        ConfigureReviews(modelBuilder);
        ConfigureContentReports(modelBuilder);
        ConfigureImports(modelBuilder);
        ConfigureTags(modelBuilder);
        ConfigureCustomLists(modelBuilder);

        // UserListSortPreference: one row per (user, status); no row means the default sort
        modelBuilder.Entity<UserListSortPreference>().HasKey(p => new { p.UserId, p.StatusId });
        modelBuilder.Entity<UserListSortPreference>().Property(p => p.SortKey).HasMaxLength(32);
        modelBuilder.Entity<UserListSortPreference>()
            .HasOne(p => p.User)
            .WithMany()
            .HasForeignKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<UserListSortPreference>()
            .HasOne(p => p.Status)
            .WithMany()
            .HasForeignKey(p => p.StatusId)
            .OnDelete(DeleteBehavior.Restrict);

        // UserListSetting: the sort preference's shape — one row per (user, status), and no row means
        // the default name. Restrict on the status for the same reason: renaming a list must never be
        // a way to delete one.
        modelBuilder.Entity<UserListSetting>().HasKey(s => new { s.UserId, s.StatusId });
        modelBuilder.Entity<UserListSetting>().Property(s => s.DisplayName).HasMaxLength(ListNamePolicy.MaxLength);
        modelBuilder.Entity<UserListSetting>()
            .HasOne(s => s.User)
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<UserListSetting>()
            .HasOne(s => s.Status)
            .WithMany()
            .HasForeignKey(s => s.StatusId)
            .OnDelete(DeleteBehavior.Restrict);

        // UserWishlistItem: an axis of its own, so no foreign key to UserGameEntry — a wishlisted
        // game usually has no entry yet. Composite PK is what makes wishlisting idempotent.
        modelBuilder.Entity<UserWishlistItem>().HasKey(w => new { w.UserId, w.GameId });
        modelBuilder.Entity<UserWishlistItem>()
            .HasOne(w => w.User)
            .WithMany()
            .HasForeignKey(w => w.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The wishlist has one order that matters — most recently wanted first.
        modelBuilder.Entity<UserWishlistItem>().HasIndex(w => new { w.UserId, w.AddedAt });

        // UserFavourite: the wishlist's shape, for the same reasons — an axis of its own, so no foreign
        // key to the entry, and a composite PK that makes favouriting idempotent — and a hand-ordered
        // position besides, checked below.
        modelBuilder.Entity<UserFavourite>().HasKey(f => new { f.UserId, f.GameId });
        modelBuilder.Entity<UserFavourite>()
            .HasOne(f => f.User)
            .WithMany()
            .HasForeignKey(f => f.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Read in one order, by the owner and by their public profile alike: the placed by position,
        // then the rest newest first (`FavouriteService.InShowcaseOrder`). Every read is one user's
        // whole set, which this index finds; a showcase is small enough to sort as it is read, so the
        // position has no index of its own, as the entry's has none.
        modelBuilder.Entity<UserFavourite>().HasIndex(f => new { f.UserId, f.AddedAt });

        // The showcase's hand order keeps to the bounds the backlog's does, for the same reason.
        modelBuilder.Entity<UserFavourite>()
            .ToTable(t => t.HasCheckConstraint("CK_UserFavourites_Position_Range", PositionInRange));
    }

    /// <summary>
    /// The check every hand-ordered position is held to: null, or within the bounds the API accepts.
    /// One expression for every table that has a hand order, so the backlog's and the showcase's cannot
    /// drift apart. See <see cref="HandOrder"/>.
    /// </summary>
    /// <remarks>
    /// Formatted in the invariant culture, because an interpolated number is not a constant: in a
    /// culture whose minus sign is U+2212 the lower bound would read <c>−1000000000</c>, a model that no
    /// longer matches the migrations, and the next migration would drop and re-add both checks with SQL
    /// PostgreSQL refuses.
    /// </remarks>
    private static readonly string PositionInRange = string.Create(
        CultureInfo.InvariantCulture,
        $"\"Position\" IS NULL OR (\"Position\" >= {HandOrder.MinPosition} AND \"Position\" <= {HandOrder.MaxPosition})");

    /// <summary>
    /// The MVGL columns on Identity's user row.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>UserName</c> itself is left exactly as Identity declares it. It carries the public handle
    /// (ADR 0027) rather than a second column doing the same job, which means the case-insensitive
    /// unique index Identity already maintains over <c>NormalizedUserName</c> <em>is</em> the
    /// namespace constraint — there is no second uniqueness rule here to drift out of step with it.
    /// The shape rules live in <see cref="UserNamePolicy"/> and are enforced by Identity's own
    /// validator, which <c>Program.cs</c> configures from the same constants.
    /// </para>
    /// <para>
    /// The visibility check constraint is the counterpart of the one on <c>Reviews</c>: the column
    /// outlives any one validation attribute, and a row saying something other than public or
    /// private would silently be treated as private by every read that compares against a literal.
    /// </para>
    /// <para>
    /// The avatar's constraint is the same argument with less in it. Its host list changes, so that
    /// stays in <see cref="AvatarUrlPolicy"/>, where adding a host is not a migration; what never
    /// changes is that a public page loads it over HTTPS, and that much the database says too (ADR
    /// 0056).
    /// </para>
    /// </remarks>
    private static void ConfigureApplicationUsers(ModelBuilder modelBuilder)
    {
        var users = modelBuilder.Entity<ApplicationUser>();

        // The default is stated to the database as well as in the CLR property, so a row inserted
        // by anything that is not this application — a fixture, a support script — is private too.
        // Defaulting to public in one of those places and private in the other is the shape of
        // mistake that publishes somebody's library without them ever being asked.
        users.Property(u => u.ProfileVisibility)
            .HasMaxLength(16)
            .HasDefaultValue(Models.ProfileVisibility.Private);

        // The profile's address (ADR 0096). Unique, because it is the one thing a profile is looked up
        // by. The application always sends one, drawn by PublicIdPolicy; the database's default draws
        // its own for a row inserted without, one per row: the revision still serving while a release
        // migrates registers accounts with no such column, and so would a fixture or a support script.
        // The function is the migration's, since a default may not hold a subquery.
        users.Property(u => u.PublicId)
            .HasMaxLength(PublicIdPolicy.Length)
            .HasDefaultValueSql(PublicIdPolicy.DatabaseDefaultSql);
        users.HasIndex(u => u.PublicId).IsUnique();

        // Bounded to what each policy allows. The policies count UTF-16 code units and PostgreSQL
        // counts characters, so a value the API accepts always fits.
        users.Property(u => u.DisplayName).HasMaxLength(DisplayNamePolicy.MaxLength);
        users.Property(u => u.AvatarUrl).HasMaxLength(AvatarUrlPolicy.MaxLength);
        users.Property(u => u.Bio).HasMaxLength(BioPolicy.MaxLength);

        // The look (ADR 0082): names the stylesheet knows, and a custom palette's two colours, which are
        // there exactly when the palette is custom. The lists are LookPolicy's, so a palette or a pattern
        // added there is added here by the migration that carries it.
        users.Property(u => u.Theme).HasMaxLength(LookPolicy.NameMaxLength).HasDefaultValue(LookPolicy.DefaultPalette);
        users.Property(u => u.ThemeBackground).HasMaxLength(LookPolicy.ColourLength);
        users.Property(u => u.ThemeAccent).HasMaxLength(LookPolicy.ColourLength);
        users.Property(u => u.BackgroundPattern).HasMaxLength(LookPolicy.NameMaxLength).HasDefaultValue(LookPolicy.DefaultPattern);
        users.Property(u => u.PatternTint).HasMaxLength(LookPolicy.NameMaxLength).HasDefaultValue(LookPolicy.DefaultTint);

        users.ToTable(t =>
        {
            t.HasCheckConstraint("CK_AspNetUsers_Theme", $"\"Theme\" IN ({SqlList(LookPolicy.Palettes)})");
            t.HasCheckConstraint("CK_AspNetUsers_BackgroundPattern", $"\"BackgroundPattern\" IN ({SqlList(LookPolicy.Patterns)})");
            t.HasCheckConstraint("CK_AspNetUsers_PatternTint", $"\"PatternTint\" IN ({SqlList(LookPolicy.Tints)})");
            t.HasCheckConstraint(
                "CK_AspNetUsers_ThemeColours",
                $"(\"Theme\" = '{LookPolicy.CustomPalette}') = (\"ThemeBackground\" IS NOT NULL AND \"ThemeAccent\" IS NOT NULL)"
                + " AND (\"ThemeBackground\" IS NULL OR \"ThemeBackground\" ~ '^#[0-9a-f]{6}$')"
                + " AND (\"ThemeAccent\" IS NULL OR \"ThemeAccent\" ~ '^#[0-9a-f]{6}$')");

            t.HasCheckConstraint(
                "CK_AspNetUsers_ProfileVisibility",
                "\"ProfileVisibility\" IN ('public', 'private')");

            // Every id the length and alphabet PublicIdPolicy says. The invalidation path for a profile
            // is its id followed by a `*`, so an id of another length could be the prefix of somebody
            // else's (ADR 0096).
            t.HasCheckConstraint("CK_AspNetUsers_PublicId", PublicIdPolicy.CheckConstraintSql);

            // ILIKE because the address is stored as given, and `HTTPS://` is a spelling of it.
            t.HasCheckConstraint(
                "CK_AspNetUsers_AvatarUrl_Https",
                "\"AvatarUrl\" IS NULL OR \"AvatarUrl\" ILIKE 'https://%'");
        });
    }

    /// <summary>A list of names as an SQL <c>IN</c> list: <c>'ink', 'slate'</c>. The names are LookPolicy's constants.</summary>
    private static string SqlList(IEnumerable<string> names) => string.Join(", ", names.Select(name => $"'{name}'"));

    private static void ConfigureListStatuses(ModelBuilder modelBuilder)
    {
        var statuses = modelBuilder.Entity<ListStatus>();

        // Ids are assigned here rather than generated: they are seeded constants referenced by
        // migrations and by the event log, so they must be stable across every environment.
        statuses.Property(s => s.Id).ValueGeneratedNever();
        statuses.Property(s => s.Key).HasMaxLength(32);
        statuses.Property(s => s.DefaultName).HasMaxLength(64);
        statuses.HasIndex(s => s.Key).IsUnique();

        statuses.HasData(
            new ListStatus
            {
                Id = 1, Key = ListStatusKeys.Backlog, DefaultName = "Backlog", SortOrder = 1,
                IsStarted = false, IsTerminal = false, CountsAsCompletion = false
            },
            new ListStatus
            {
                Id = 2, Key = ListStatusKeys.Playing, DefaultName = "Playing", SortOrder = 2,
                IsStarted = true, IsTerminal = false, CountsAsCompletion = false
            },
            new ListStatus
            {
                Id = 3, Key = ListStatusKeys.OnHold, DefaultName = "On Hold", SortOrder = 3,
                IsStarted = true, IsTerminal = false, CountsAsCompletion = false
            },
            new ListStatus
            {
                Id = 4, Key = ListStatusKeys.Finished, DefaultName = "Finished", SortOrder = 4,
                IsStarted = true, IsTerminal = true, CountsAsCompletion = true
            },
            new ListStatus
            {
                Id = 5, Key = ListStatusKeys.Dropped, DefaultName = "Dropped", SortOrder = 5,
                IsStarted = true, IsTerminal = true, CountsAsCompletion = false
            });
    }

    private static void ConfigureCachedGames(ModelBuilder modelBuilder)
    {
        var games = modelBuilder.Entity<CachedGame>();

        // The IGDB id, assigned rather than generated: this table copies their keyspace and never
        // invents one of its own.
        games.HasKey(g => g.GameId);
        games.Property(g => g.GameId).ValueGeneratedNever();

        // jsonb rather than text: it is the shape PostgreSQL indexes and queries if a later
        // feature needs to read inside the document, and it validates what is written.
        games.Property(g => g.Payload).HasColumnType("jsonb");

        games.Property(g => g.Title).HasMaxLength(512);
        games.Property(g => g.CoverImageUrl).HasMaxLength(512);

        // What a refresh job will order by, and what answers "how stale is this shelf".
        games.HasIndex(g => g.RefreshedAt);
    }

    private static void ConfigurePlaythroughTypes(ModelBuilder modelBuilder)
    {
        var types = modelBuilder.Entity<PlaythroughType>();

        // Assigned rather than generated, exactly as ListStatus is: these ids are seeded constants
        // referenced by every playthrough row, so they must be stable across every environment.
        types.Property(t => t.Id).ValueGeneratedNever();
        types.Property(t => t.Key).HasMaxLength(32);
        types.Property(t => t.DefaultName).HasMaxLength(64);
        types.HasIndex(t => t.Key).IsUnique();

        types.HasData(
            new PlaythroughType
            {
                Id = 1, Key = PlaythroughTypeKeys.Rushed, DefaultName = "Rushed", SortOrder = 1
            },
            new PlaythroughType
            {
                Id = 2, Key = PlaythroughTypeKeys.Normally, DefaultName = "Normally", SortOrder = 2
            },
            new PlaythroughType
            {
                Id = 3, Key = PlaythroughTypeKeys.Completionist, DefaultName = "Completionist", SortOrder = 3
            });
    }

    /// <summary>
    /// The release calendar's reference data: the dates an admin enters, and the showcase names an
    /// IGDB event is matched against (<c>specs/release-timeline-and-calendar.md</c> §5–§7).
    /// </summary>
    /// <remarks>
    /// Neither table is anybody's data, and neither grows: a few dozen events a year and a dozen
    /// names. So there is no index beyond the key and the one uniqueness rule below — a scan of
    /// either is cheaper than keeping one.
    /// </remarks>
    private static void ConfigureComingSoon(ModelBuilder modelBuilder)
    {
        var picks = modelBuilder.Entity<ComingSoonPick>();

        // IGDB's id, as given: never generated here.
        picks.HasKey(p => p.GameId);
        picks.Property(p => p.GameId).ValueGeneratedNever();
        picks.Property(p => p.Kind).HasMaxLength(8);
        picks.Property(p => p.Title).HasMaxLength(ComingSoonPick.TitleMaxLength);

        // The kind decides whether the panel shows a game or never shows it, so the database refuses one
        // it does not know as well as the API does.
        picks.ToTable(t => t.HasCheckConstraint(
            "CK_ComingSoonPicks_Kind",
            "\"Kind\" IN ('pin', 'hide')"));
    }

    private static void ConfigureReleaseCalendar(ModelBuilder modelBuilder)
    {
        var events = modelBuilder.Entity<CuratedEvent>();

        events.HasKey(e => e.Id);
        events.Property(e => e.Kind).HasMaxLength(16);
        events.Property(e => e.Store).HasMaxLength(16);
        events.Property(e => e.Name).HasMaxLength(CuratedEvent.NameMaxLength);
        events.Property(e => e.Url).HasMaxLength(CuratedEvent.UrlMaxLength);

        events.ToTable(t =>
        {
            // The kind decides how the calendar draws an event, so the database refuses one it does
            // not know as well as the API does.
            t.HasCheckConstraint(
                "CK_CuratedEvents_Kind",
                "\"Kind\" IN ('sale', 'fest', 'showcase')");

            // So is the store, for the edit form's sake: it offers the stores it knows, so it could
            // only show any other as none, and clear it on saving. See CuratedEventStores.
            t.HasCheckConstraint(
                "CK_CuratedEvents_Store",
                "\"Store\" IS NULL OR \"Store\" IN ('steam', 'epic', 'playstation', 'xbox', 'nintendo', 'gog')");

            // A last day before the first is a typo, and one the calendar would draw as a bar
            // running backwards.
            t.HasCheckConstraint(
                "CK_CuratedEvents_Days",
                "\"EndsOn\" >= \"StartsOn\"");
        });

        var names = modelBuilder.Entity<ShowcaseName>();

        names.HasKey(n => n.Id);
        names.Property(n => n.Prefix).HasMaxLength(ShowcaseName.PrefixMaxLength);
        names.Property(n => n.NormalizedPrefix).HasMaxLength(ShowcaseName.PrefixMaxLength);

        // The same name twice is a form submitted twice, never a second show — and "twice" ignores
        // letter case, as the match against IGDB's event names does. Hence the normalised column: an
        // index on Prefix let two adds of one name in different cases both in at once.
        names.HasIndex(n => n.NormalizedPrefix).IsUnique();
    }

    private static void ConfigureUserGamePlaythroughs(ModelBuilder modelBuilder)
    {
        var playthroughs = modelBuilder.Entity<UserGamePlaythrough>();

        playthroughs.HasKey(p => p.Id);
        playthroughs.Property(p => p.Notes).HasMaxLength(2000);

        // A direct foreign key to the account, even though the entry already leads there. The
        // ownership guard selects user-owned entities by the presence of a `UserId` property and
        // then insists on a cascading foreign key tied to that column; a child keyed only through
        // the entry would carry no such column and escape both the cascade and the export
        // registration without failing anything. See ADR 0024.
        playthroughs.HasOne(p => p.User)
            .WithMany()
            .HasForeignKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // The entry, referenced by (Id, UserId) rather than by Id alone. That makes "this
        // playthrough's owner is the entry's owner" a database constraint rather than a promise
        // the service has to keep — a row pointing at somebody else's entry cannot be written at
        // all. PostgreSQL is happy with the two overlapping cascade paths this creates.
        playthroughs.HasOne(p => p.Entry)
            .WithMany()
            .HasForeignKey(p => new { p.UserGameEntryId, p.UserId })
            .HasPrincipalKey(e => new { e.Id, e.UserId })
            .OnDelete(DeleteBehavior.Cascade);

        // Restrict, as for statuses: types are seeded reference data, and deleting one should fail
        // loudly rather than take every playthrough that used it.
        playthroughs.HasOne(p => p.Type)
            .WithMany()
            .HasForeignKey(p => p.TypeId)
            .OnDelete(DeleteBehavior.Restrict);

        // Enforced by the database as well as by the input DTO, because the column outlives any
        // one validation attribute. The bound is UserGamePlaythrough.MaxMinutesPlayed's, formatted
        // in the invariant culture for the reason PositionInRange gives.
        playthroughs.ToTable(t =>
        {
            t.HasCheckConstraint(
                "CK_UserGamePlaythroughs_MinutesPlayed_Range",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"\"MinutesPlayed\" IS NULL OR (\"MinutesPlayed\" >= 1 AND \"MinutesPlayed\" <= {UserGamePlaythrough.MaxMinutesPlayed})"));
            t.HasCheckConstraint(
                "CK_UserGamePlaythroughs_Dates_Order",
                "\"StartedOn\" IS NULL OR \"FinishedOn\" IS NULL OR \"FinishedOn\" >= \"StartedOn\"");
        });

        // The user's own playthroughs, which is every read the panel makes.
        playthroughs.HasIndex(p => new { p.UserId, p.UserGameEntryId });

        // The community aggregate's access path is the one that is not obvious, so it is worth
        // stating: it asks about one *game* across all users, and the game id lives on the entry
        // rather than here. So it selects the entries for that game — through the entry's own
        // (GameId, Score) index — and joins in on UserGameEntryId. No index is declared for that
        // join here on purpose — the composite foreign key above already gets one on
        // (UserGameEntryId, UserId), which serves it as a leading-column prefix. A second index on
        // UserGameEntryId alone would be pure duplication.
    }

    private static void ConfigureReviews(ModelBuilder modelBuilder)
    {
        var reviews = modelBuilder.Entity<Review>();

        reviews.HasKey(r => r.Id);
        reviews.Property(r => r.Body).HasMaxLength(10000);
        reviews.Property(r => r.Visibility).HasMaxLength(16);

        // One review per user per game. The entry is already unique on (UserId, GameId), so a
        // unique index on the entry id is the whole of that constraint.
        reviews.HasIndex(r => r.UserGameEntryId).IsUnique();

        // The same two foreign keys a playthrough carries, for the same two reasons: the guard
        // keys on the UserId column, and the composite key makes "this review's owner is the
        // entry's owner" a database constraint rather than a service's promise.
        reviews.HasOne(r => r.User)
            .WithMany()
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        reviews.HasOne(r => r.Entry)
            .WithMany()
            .HasForeignKey(r => new { r.UserGameEntryId, r.UserId })
            .HasPrincipalKey(e => new { e.Id, e.UserId })
            .OnDelete(DeleteBehavior.Cascade);

        // SetNull rather than Cascade: deleting the record of one run must not take the prose
        // somebody wrote about the game with it. The pointer was optional to begin with.
        reviews.HasOne(r => r.Playthrough)
            .WithMany()
            .HasForeignKey(r => r.PlaythroughId)
            .OnDelete(DeleteBehavior.SetNull);

        // Enforced by the database as well as by the input DTO, because the column outlives any
        // one validation attribute. A third value — `friends`, once following exists — is one
        // additive migration away.
        reviews.ToTable(t => t.HasCheckConstraint(
            "CK_Reviews_Visibility",
            "\"Visibility\" IN ('public', 'private')"));

        // The admin page's list of hidden reviews, newest hidden first. Partial, so the index holds only
        // the few an admin has hidden rather than a null for every review there is.
        reviews.HasIndex(r => r.HiddenAt).HasFilter("\"HiddenAt\" IS NOT NULL");
    }

    /// <summary>
    /// What readers reported, until an admin answers it (ADR 0076).
    /// </summary>
    /// <remarks>
    /// The reporter's own rows, by <c>UserId</c>, so they cascade from the reporter's account and are in
    /// the reporter's export, as the guard requires. What is reported is one of three optional pointers,
    /// all cascading: a review or a list its author deletes, or an account deleted, leaves nothing to
    /// moderate. The list is the third since ADR 0117.
    /// </remarks>
    private static void ConfigureContentReports(ModelBuilder modelBuilder)
    {
        var reports = modelBuilder.Entity<ContentReport>();

        reports.HasKey(r => r.Id);
        reports.Property(r => r.Reason).HasMaxLength(16);
        reports.Property(r => r.Note).HasMaxLength(ContentReport.NoteMaxLength);

        reports.HasOne(r => r.User)
            .WithMany()
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        reports.HasOne(r => r.Review)
            .WithMany()
            .HasForeignKey(r => r.ReviewId)
            .OnDelete(DeleteBehavior.Cascade);

        reports.HasOne(r => r.ProfileUser)
            .WithMany()
            .HasForeignKey(r => r.ProfileUserId)
            .OnDelete(DeleteBehavior.Cascade);

        reports.HasOne(r => r.CustomList)
            .WithMany()
            .HasForeignKey(r => r.CustomListId)
            .OnDelete(DeleteBehavior.Cascade);

        // One report of each thing per reader: reporting it again replaces the reason and the note.
        // A partial index per pointer rather than one over all of them, because PostgreSQL holds two
        // nulls distinct, so a single index would let a reader report one profile any number of times.
        // The admin's reads, every report of one review, profile or list, go through the indexes each
        // pointer's foreign key has of its own.
        reports.HasIndex(r => new { r.UserId, r.ReviewId })
            .IsUnique()
            .HasFilter("\"ReviewId\" IS NOT NULL");
        reports.HasIndex(r => new { r.UserId, r.ProfileUserId })
            .IsUnique()
            .HasFilter("\"ProfileUserId\" IS NOT NULL");
        reports.HasIndex(r => new { r.UserId, r.CustomListId })
            .IsUnique()
            .HasFilter("\"CustomListId\" IS NOT NULL");

        reports.ToTable(t =>
        {
            // About one thing: a review, a profile or a list, and never two of them or none. Counted rather
            // than compared, since a `<>` between two nulls' tests says "exactly one" only of two pointers.
            t.HasCheckConstraint(
                "CK_ContentReports_OneSubject",
                "num_nonnulls(\"ReviewId\", \"ProfileUserId\", \"CustomListId\") = 1");
            t.HasCheckConstraint(
                "CK_ContentReports_Reason",
                $"\"Reason\" IN ({string.Join(", ", ReportReason.All.Select(reason => $"'{reason}'"))})");
        });
    }

    /// <summary>
    /// The two import tables, which have the entry-and-child shape the playthroughs use.
    /// </summary>
    /// <remarks>
    /// Both are user-owned and both are registered in the export manifest. A row reaches its job
    /// through <c>(ImportJobId, UserId)</c> rather than through the job id alone, so that "this
    /// row's owner is the job's owner" is a database constraint rather than a promise the service
    /// has to keep — the same composite key a playthrough and a review carry (ADR 0025).
    /// </remarks>
    private static void ConfigureImports(ModelBuilder modelBuilder)
    {
        var jobs = modelBuilder.Entity<ImportJob>();

        jobs.HasKey(j => j.Id);
        jobs.Property(j => j.Source).HasMaxLength(32);
        jobs.Property(j => j.State).HasMaxLength(16);

        // Long enough for any real filename and short enough that a pathological one cannot be
        // used to bloat the row. Never a path — see ImportJob.FileName.
        jobs.Property(j => j.FileName).HasMaxLength(260);

        // The alternate key a row's composite foreign key points at. Uniqueness is already
        // guaranteed by Id alone; this exists only to be referenced, exactly as the entry's does.
        jobs.HasAlternateKey(j => new { j.Id, j.UserId });

        jobs.HasOne(j => j.User)
            .WithMany()
            .HasForeignKey(j => j.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // CompletedAt says whether a job is over; State says how it ended. That is two columns and
        // one fact, and the database is what keeps them agreeing: ImportService counts unfinished
        // jobs against MaxPendingJobs by CompletedAt and ImportRetention chooses its window from
        // the same column, so a row where the two disagree either holds a slot the sweep never
        // frees or is deleted under the rule written for the other kind.
        //
        // The terminal states are named rather than the whole set, so ImportJobStates keeps its
        // promise: adding `mapping` or `matching` for a preset that needs one is still additive
        // and free, because a state that is not terminal simply has no completion. Adding a new
        // *terminal* state is the one case that needs a migration, and it should be deliberate.
        jobs.ToTable(t => t.HasCheckConstraint(
            "CK_ImportJobs_Completion",
            "(\"State\" IN ('done', 'cancelled')) = (\"CompletedAt\" IS NOT NULL)"));

        // The only order anybody reads jobs in. Written when the retention sweep was still
        // hypothetical and guessed wrong about it: the sweep's predicate names no user at all, so
        // a UserId-leading index cannot serve it, and ADR 0038 decides deliberately that none
        // should — the table it scans is kept small by the sweep itself.
        jobs.HasIndex(j => new { j.UserId, j.CreatedAt });

        var rows = modelBuilder.Entity<ImportRow>();

        rows.HasKey(r => r.Id);
        rows.Property(r => r.SourceRef).HasMaxLength(64);
        rows.Property(r => r.Title).HasMaxLength(512);
        rows.Property(r => r.MatchKind).HasMaxLength(16);
        rows.Property(r => r.Decision).HasMaxLength(16);

        // jsonb for the reason CachedGame.Payload is: it is a document rather than a set of
        // columns, and PostgreSQL validates what is written to it.
        rows.Property(r => r.Payload).HasColumnType("jsonb");

        // Left to Npgsql's native integer[] rather than given jsonb like the payload beside it:
        // this is a list of ids, not a document, and nothing has to parse it to read one.

        rows.HasOne(r => r.User)
            .WithMany()
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        rows.HasOne(r => r.Job)
            .WithMany()
            .HasForeignKey(r => new { r.ImportJobId, r.UserId })
            .HasPrincipalKey(j => new { j.Id, j.UserId })
            .OnDelete(DeleteBehavior.Cascade);

        // Reading one job's rows is every query this table gets. No second index on ImportJobId
        // alone: the composite foreign key above already gets one that serves as its prefix, which
        // is the same reason the playthroughs declare none.
        rows.HasIndex(r => new { r.ImportJobId, r.Title });
    }

    /// <summary>
    /// A user's tags and the games they are on: the entry-and-child shape again, with the link a child of
    /// two parents at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both tables are user-owned, cascade from the account through their own <c>UserId</c>, and are in
    /// the export manifest (ADR 0024). The link reaches the entry by <c>(UserGameEntryId, UserId)</c> and
    /// the tag by <c>(TagId, UserId)</c>, so one account's game can only ever carry that account's tags —
    /// a database constraint rather than a promise, as for a playthrough (ADR 0025). Deleting the game's
    /// entry or the tag takes the link with it; PostgreSQL has no objection to the three cascade paths
    /// that meet here. See ADR 0065.
    /// </para>
    /// <para>
    /// No check constraint on a tag's name. Its rules — the length after normalising, no control
    /// characters — are enforced by <see cref="TagNamePolicy"/> on the way in, and the column's own
    /// length is the bound the database holds; a constraint restating NFC or whitespace folding in SQL
    /// would be a second copy of the policy to drift from the first.
    /// </para>
    /// </remarks>
    private static void ConfigureTags(ModelBuilder modelBuilder)
    {
        var tags = modelBuilder.Entity<Tag>();

        tags.HasKey(t => t.Id);
        tags.Property(t => t.Name).HasMaxLength(TagNamePolicy.MaxLength);
        tags.Property(t => t.NormalizedName).HasMaxLength(TagNamePolicy.MaxLength);

        // One tag of each name per account, whatever its letter case — and the index every lookup by
        // name goes through.
        tags.HasIndex(t => new { t.UserId, t.NormalizedName }).IsUnique();

        // The alternate key a link's composite foreign key points at. Uniqueness is already guaranteed by
        // Id alone; this exists only to be referenced, as the entry's does.
        tags.HasAlternateKey(t => new { t.Id, t.UserId });

        tags.HasOne(t => t.User)
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        var links = modelBuilder.Entity<UserGameEntryTag>();

        // A tag is on a game once or not at all, so the pair is the key and a second insert of it is
        // refused rather than counted twice.
        links.HasKey(l => new { l.UserGameEntryId, l.TagId });

        links.HasOne(l => l.User)
            .WithMany()
            .HasForeignKey(l => l.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        links.HasOne(l => l.Entry)
            .WithMany()
            .HasForeignKey(l => new { l.UserGameEntryId, l.UserId })
            .HasPrincipalKey(e => new { e.Id, e.UserId })
            .OnDelete(DeleteBehavior.Cascade);

        links.HasOne(l => l.Tag)
            .WithMany()
            .HasForeignKey(l => new { l.TagId, l.UserId })
            .HasPrincipalKey(t => new { t.Id, t.UserId })
            .OnDelete(DeleteBehavior.Cascade);

        // The reads are "every link of this account" (the lists, the counts, the export) and "this tag's
        // links" (a delete). The foreign keys already index (TagId, UserId) and (UserGameEntryId, UserId),
        // and the account's own foreign key indexes UserId, so nothing more is declared.
    }

    /// <summary>
    /// A member's own lists of games and what is on them: the entry-and-child shape once more (ADR 0117).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both tables are user-owned, cascade from the account through their own <c>UserId</c>, and are in the
    /// export manifest (ADR 0024). An item reaches its list by <c>(CustomListId, UserId)</c>, so a game on
    /// one account's list is always that account's row, as a tag's link is (ADR 0025). No foreign key from
    /// an item to an entry: a list may hold a game its owner never logged.
    /// </para>
    /// <para>
    /// No check constraint on the words. Their rules are <see cref="CustomListPolicy"/>'s on the way in and
    /// the columns' lengths are what the database holds, as for a tag's name.
    /// </para>
    /// </remarks>
    private static void ConfigureCustomLists(ModelBuilder modelBuilder)
    {
        var lists = modelBuilder.Entity<CustomList>();

        lists.HasKey(l => l.Id);
        lists.Property(l => l.Name).HasMaxLength(CustomListPolicy.NameMaxLength);
        lists.Property(l => l.Description).HasMaxLength(CustomListPolicy.DescriptionMaxLength);

        // A list's address. Unique, because it is the one thing a list is looked up by, and always sent by
        // the application, drawn by PublicIdPolicy as a profile's is. No default: nothing but this release
        // and later ones writes a list.
        lists.Property(l => l.PublicId).HasMaxLength(PublicIdPolicy.Length);
        lists.HasIndex(l => l.PublicId).IsUnique();

        // The default stated to the database as well as in the service, for the reason the profile's is: a
        // row a fixture or a support script inserts is private too.
        lists.Property(l => l.Visibility)
            .HasMaxLength(16)
            .HasDefaultValue(CustomListVisibility.Private);

        // A default in the database because the revision still serving while the migration runs inserts lists
        // without naming the column, and every one it makes is a member's.
        lists.Property(l => l.IsCurated).HasDefaultValue(false);

        // The alternate key an item's composite foreign key points at. Uniqueness is already guaranteed by
        // Id alone; this exists only to be referenced, as the entry's does.
        lists.HasAlternateKey(l => new { l.Id, l.UserId });

        lists.HasOne(l => l.User)
            .WithMany()
            .HasForeignKey(l => l.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // An account's lists, the owner's read and the profile's, in the order they are shown. The account's
        // own foreign key would index UserId alone; this one leads with it and serves both.
        lists.HasIndex(l => new { l.UserId, l.CreatedAt });

        lists.ToTable(t =>
        {
            // As the review's: the column outlives any one validation attribute, and a row saying something
            // else would be treated as private by every read that compares against a literal.
            t.HasCheckConstraint("CK_CustomLists_Visibility", "\"Visibility\" IN ('public', 'private')");

            // Every id the length and alphabet PublicIdPolicy says, as a profile's is held.
            t.HasCheckConstraint("CK_CustomLists_PublicId", PublicIdPolicy.CheckConstraintSql);

            // A public list was stamped the first time it was made public, so every public read can carry the
            // moment without a fallback that would date it to the year one.
            t.HasCheckConstraint("CK_CustomLists_Published", "\"Visibility\" <> 'public' OR \"PublishedAt\" IS NOT NULL");
        });

        // The admin page's list of hidden lists, as the reviews' has. Partial, so it holds only those.
        lists.HasIndex(l => l.HiddenAt).HasFilter("\"HiddenAt\" IS NOT NULL");

        var items = modelBuilder.Entity<CustomListItem>();

        // A game is on a list once or not at all, so the pair is the key and adding it again is refused
        // rather than counted twice — which is what makes the add idempotent.
        items.HasKey(i => new { i.CustomListId, i.GameId });
        items.Property(i => i.Note).HasMaxLength(CustomListPolicy.NoteMaxLength);

        items.HasOne(i => i.User)
            .WithMany()
            .HasForeignKey(i => i.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        items.HasOne(i => i.List)
            .WithMany()
            .HasForeignKey(i => new { i.CustomListId, i.UserId })
            .HasPrincipalKey(l => new { l.Id, l.UserId })
            .OnDelete(DeleteBehavior.Cascade);

        // Every list that holds one game, the question the game page's section and the browser's "by game"
        // will ask (spec §10.3). Nothing else here leads with the game.
        items.HasIndex(i => i.GameId);

        // The third hand order keeps to the bounds the backlog's and the showcase's do (ADR 0054, 0064).
        items.ToTable(t => t.HasCheckConstraint("CK_CustomListItems_Position_Range", PositionInRange));
    }

    private static void ConfigureUserGameEvents(ModelBuilder modelBuilder)
    {
        var events = modelBuilder.Entity<UserGameEvent>();

        events.HasKey(e => e.Id);

        events.HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // No foreign key to UserGameEntry on purpose — a removal is an event, so the log has to
        // survive the deletion of the entry it describes.
        events.HasOne(e => e.FromStatus)
            .WithMany()
            .HasForeignKey(e => e.FromStatusId)
            .OnDelete(DeleteBehavior.Restrict);

        events.HasOne(e => e.ToStatus)
            .WithMany()
            .HasForeignKey(e => e.ToStatusId)
            .OnDelete(DeleteBehavior.Restrict);

        // One index per question the log gets asked: a user's own activity, a game's activity
        // across all users, and site-wide counts of arrivals at a given status.
        events.HasIndex(e => new { e.UserId, e.OccurredAt });
        events.HasIndex(e => new { e.GameId, e.OccurredAt });
        events.HasIndex(e => new { e.ToStatusId, e.OccurredAt });
    }
}
