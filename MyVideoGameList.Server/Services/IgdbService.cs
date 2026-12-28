using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models.Igdb;
using MyVideoGameList.Server.Services.Releases;

namespace MyVideoGameList.Server.Services;

public class IgdbService(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    IMemoryCache cache,
    ILogger<IgdbService> logger) : IIgdbService
{
    private const string TokenCacheKey = "igdb_access_token";
    private const string ImageBaseUrl = "https://images.igdb.com/igdb/image/upload";

    /// <summary>
    /// IGDB's API, under which every endpoint below is a path, unless <c>Igdb:BaseUrl</c> names
    /// another address.
    /// </summary>
    private const string DefaultBaseUrl = "https://api.igdb.com/v4";

    /// <summary>
    /// Where Twitch issues the token IGDB accepts, unless <c>Igdb:TokenUrl</c> names another address.
    /// </summary>
    private const string DefaultTokenUrl = "https://id.twitch.tv/oauth2/token";

    private const string GamesEndpoint = "games";
    private const string ReleaseDatesEndpoint = "release_dates";
    private const string ExternalGamesEndpoint = "external_games";
    private const string PopularityEndpoint = "popularity_primitives";
    private const string TimeToBeatEndpoint = "game_time_to_beats";
    private const string EventsEndpoint = "events";

    // Buffer (in seconds) subtracted from the token's reported expiry so we refresh before it actually expires
    private const int TokenExpiryBufferSeconds = 120;

    /// <summary>IGDB caps a single response at 500 rows.</summary>
    private const int MaxBatchSize = 500;

    /// <summary>
    /// Hard ceiling on pagination. At 500 rows per page this covers 5000 release rows, far more than
    /// any realistic window, and stops a bad filter from paging forever against IGDB's rate limit.
    /// </summary>
    private const int MaxPages = 10;

    /// <summary>
    /// The IGDB <c>external_game_source</c> identifying a Steam store entry. This replaced the
    /// old <c>category</c> field, which no longer exists — filtering on it matches nothing.
    /// </summary>
    private const int SteamExternalSource = 1;

    /// <summary>
    /// The IGDB <c>age_rating_organizations</c> id for the ESRB. This replaced the old
    /// <c>age_ratings.category</c> field, which no longer exists — asking for it returns nothing.
    /// </summary>
    private const int EsrbOrganization = 1;

    /// <summary>
    /// One of the ESRB's ratings: its <c>age_rating_categories</c> id, the code its badge shows, and
    /// the <see cref="EsrbRatingKeys"/> key the browse filter names it by, if it offers it.
    /// </summary>
    internal sealed record EsrbRating(int Category, string Code, string? Key);

    /// <summary>
    /// The categories IGDB lists under the ESRB, as its <c>age_rating_categories</c> endpoint returned
    /// them on 17 October 2026, in the order a game's rating is chosen by: Rating Pending first, since
    /// any rating outranks a pending one, then from the youngest audience to the oldest.
    /// </summary>
    /// <remarks>
    /// The ids are the ESRB's alone — the other six boards' categories run from 8 to 40 — so a
    /// category names its board as well as its rating.
    /// </remarks>
    internal static readonly IReadOnlyList<EsrbRating> EsrbRatings =
    [
        new(1, "RP", Key: null),
        new(2, "EC", EsrbRatingKeys.EC),
        new(3, "E", EsrbRatingKeys.E),
        new(4, "E10+", EsrbRatingKeys.E10),
        new(5, "T", EsrbRatingKeys.T),
        new(6, "M", EsrbRatingKeys.M),
        new(7, "AO", EsrbRatingKeys.AO),
    ];

    /// <summary>
    /// The IGDB <c>website_types</c> id "Official Website", read from a website's <c>type</c>. This
    /// replaced the old <c>websites.category</c> field, which no longer exists — asking for it returns
    /// nothing.
    /// </summary>
    private const int OfficialWebsiteType = 1;

    /// <summary>
    /// IGDB <c>popularity_type</c> 5, "24hr Peak Players", sourced from Steam.
    /// </summary>
    /// <remarks>
    /// Chosen over the IGDB-native types after comparing their live output. Type 1 ("Visits")
    /// returns zero-valued rows mixed with junk and adult titles, and type 9 ("Global Top
    /// Sellers") returns near-identical values whose ordering is not meaningful. Type 5 returns
    /// well-separated values over recognisable titles, and — being Steam-sourced — every game in
    /// it has a Steam feed, which is what makes the news rail reliably non-empty.
    /// </remarks>
    private const int SteamPeakPlayersPopularityType = 5;

    /// <summary>
    /// IGDB <c>popularity_type</c> 34, "24hr Hours Watched", sourced from Twitch — read from
    /// <c>popularity_types</c> live on 2026-10-25, with its rows calculated the day before.
    /// </summary>
    /// <remarks>
    /// The Just out panel's ranking (ADR 0073). Twitch carries every platform, where type 5 is Steam's
    /// alone. Its top is long-running streams — Tibia, Marbles on Stream — which is why it is only ever read
    /// for games out in the last ninety days, where it reads as the new games people are playing.
    /// </remarks>
    private const int TwitchHoursWatchedPopularityType = 34;

    /// <summary>
    /// Critics a game needs before its <c>aggregated_rating</c> is treated as a ranking signal for
    /// the browse listing. Eight is low enough to keep the catalogue deep and high enough to drop
    /// the single-review entries that would otherwise fill the first pages with perfect scores.
    /// </summary>
    private const int MinAggregatedRatingCount = 8;

    /// <summary>
    /// Ratings — critics' and players' together — a game needs before any browse order that is not the
    /// critic score will list it.
    /// </summary>
    /// <remarks>
    /// Without a floor, newest first is a page of games released today that nobody has heard of, and
    /// A to Z fills with shovelware. Ten was checked against live IGDB: it keeps the last month's
    /// reviewed releases, which held between twelve and thirty ratings, and still admits a series of
    /// cat-collecting games at twelve to sixteen — which is why the orders that rank by nothing about
    /// the game also require a critic. See ADR 0032.
    /// </remarks>
    private const int MinListedRatingCount = 10;

    private const string GenresEndpoint = "genres";

    /// <summary>
    /// Games per <c>external_games</c> lookup. Deliberately well below <see cref="MaxBatchSize"/>:
    /// a game can have several Steam rows (regional entries, demos), so asking for 500 games could
    /// overflow the 500-row response cap and silently drop mappings.
    /// </summary>
    private const int ExternalGamesChunkSize = 200;

    private static readonly JsonSerializerOptions SnakeCaseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// What every game query asks for. Both score fields come with their counts, since a score
    /// without a sample size cannot be displayed honestly.
    /// </summary>
    private const string GameListFieldList =
        "id,name,summary,first_release_date," +
        "cover.image_id," +
        "artworks.image_id," +
        "videos.video_id," +
        "websites.url,websites.type," +
        "rating,aggregated_rating,aggregated_rating_count," +
        "total_rating,total_rating_count," +
        "age_ratings.organization,age_ratings.rating_category," +
        "genres.id,genres.name," +
        "platforms.id,platforms.name,platforms.abbreviation," +
        "involved_companies.company.id,involved_companies.company.name," +
        "involved_companies.developer,involved_companies.publisher";

    /// <summary>
    /// The extra fields only the detail page uses. Kept out of the listing queries on purpose:
    /// screenshots, language tables and three sets of related games multiply by the page size,
    /// and a grid of cover art has no use for any of them.
    /// </summary>
    /// <remarks>
    /// The store links read the websites the listing already asks for, and add the game's
    /// <c>external_games</c> here. Those carry a row per regional retail listing as well — Elden Ring
    /// has 49 from Amazon alone — which a page of twenty games would multiply for nothing.
    /// The game's type and the series of the game it is a version of are for the related games alone: an
    /// edition seldom names a series of its own, so its rail is asked by its original's (ADR 0084).
    /// </remarks>
    private const string GameDetailFieldList =
        "game_type,version_parent.collections," +
        "external_games.url,external_games.external_game_source," +
        "screenshots.image_id," +
        "themes.name,player_perspectives.name,game_modes.name,game_engines.name," +
        "collections.name,franchises.name," +
        "multiplayer_modes.*," +
        "language_supports.language.name,language_supports.language_support_type.name," +
        "similar_games.name,similar_games.cover.image_id," +
        "dlcs.name,dlcs.cover.image_id," +
        "expansions.name,expansions.cover.image_id," +
        "parent_game.name,parent_game.cover.image_id";

    private static readonly string GameFields = $"fields {GameListFieldList};";

    private static readonly string GameDetailFields =
        $"fields {GameListFieldList},{GameDetailFieldList};";

    private string ClientId
    {
        get
        {
            var clientId = configuration["Igdb:ClientId"];
            return string.IsNullOrWhiteSpace(clientId)
                ? throw new InvalidOperationException("IGDB ClientId is not configured.")
                : clientId;
        }
    }

    private string ClientSecret
    {
        get
        {
            var clientSecret = configuration["Igdb:ClientSecret"];
            return string.IsNullOrWhiteSpace(clientSecret)
                ? throw new InvalidOperationException("IGDB ClientSecret is not configured.")
                : clientSecret;
        }
    }

    /// <summary>
    /// Where the queries go: IGDB's own address unless configuration names another. No deployment
    /// names one. The browser smoke test does, so that a stand-in on the same machine answers over
    /// HTTP and this class runs exactly as it does against IGDB (ADR 0060).
    /// </summary>
    private string BaseUrl => Configured("Igdb:BaseUrl") ?? DefaultBaseUrl;

    /// <summary>Where the token request goes, on the same terms as <see cref="BaseUrl"/>.</summary>
    private string TokenUrl => Configured("Igdb:TokenUrl") ?? DefaultTokenUrl;

    /// <summary>A configured address without its trailing slash, or null when none is set.</summary>
    private string? Configured(string key) =>
        configuration[key] is { } address && !string.IsNullOrWhiteSpace(address)
            ? address.Trim().TrimEnd('/')
            : null;

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(TokenCacheKey, out string? cached) && cached is not null)
            return cached;

        var client = httpClientFactory.CreateClient("Igdb");
        using var content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("client_id", ClientId),
                new KeyValuePair<string, string>("client_secret", ClientSecret),
                new KeyValuePair<string, string>("grant_type", "client_credentials")
            ]);
        var response = await client.PostAsync(TokenUrl, content, cancellationToken);

        response.EnsureSuccessStatusCode();

        var tokenResponse = await response.Content
                .ReadFromJsonAsync<TwitchTokenResponse>(SnakeCaseOptions, cancellationToken)
            ?? throw new InvalidOperationException("Failed to deserialize IGDB token response.");

        var cacheLifetimeSeconds = Math.Max(30, tokenResponse.ExpiresIn - TokenExpiryBufferSeconds);
        cache.Set(TokenCacheKey, tokenResponse.AccessToken, TimeSpan.FromSeconds(cacheLifetimeSeconds));

        return tokenResponse.AccessToken;
    }

    /// <summary>
    /// Issues a single Apicalypse query and deserializes the result. Every IGDB call funnels
    /// through here so auth headers, content type and cancellation stay consistent.
    /// </summary>
    private async Task<List<T>> QueryAsync<T>(string endpoint, string query, CancellationToken cancellationToken)
    {
        var accessToken = await GetAccessTokenAsync(cancellationToken);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/{endpoint}");
        request.Headers.Add("Client-ID", ClientId);
        request.Headers.Add("Authorization", $"Bearer {accessToken}");
        request.Content = new StringContent(query, Encoding.UTF8, "text/plain");

        var client = httpClientFactory.CreateClient("Igdb");
        var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<List<T>>(SnakeCaseOptions, cancellationToken) ?? [];
    }

    public async Task<PagedGamesResponse> GetGamesAsync(
        int offset = 0,
        int limit = 20,
        string? search = null,
        GameBrowseQuery? browse = null,
        CancellationToken cancellationToken = default)
    {
        browse ??= GameBrowseQuery.Default;

        // Every input that changes the query is in the key. The clock that newest-first reads is not:
        // a page cached for half an hour can miss a game released in that half hour, which is the
        // same staleness every other page here has.
        var cacheKey = $"igdb_games|{limit}|{offset}|{search ?? string.Empty}|{browse.Sort}|"
            + $"{browse.PlatformId}|{browse.GenreId}|{browse.Year}|{browse.MinScore}|{browse.Esrb}";
        if (cache.TryGetValue(cacheKey, out PagedGamesResponse? cached) && cached is not null)
            return cached;

        var igdbGames = await QueryAsync<IgdbGame>(
            GamesEndpoint, BuildQuery(offset, limit, search, browse, DateTimeOffset.UtcNow), cancellationToken);

        // The query can only ask for the games holding a row of the chosen rating, and a game IGDB
        // holds two ESRB ratings for is shown with the stricter: Monster Train 2 is E10+ and T, and its
        // badge says T. Under E10+ that would be a page filtered to one rating with a badge for another,
        // so a game is listed under the rating its badge shows and no other. That is about one game in
        // a thousand, so a page is now and then a game short; whether there is more is still read from
        // the page IGDB returned. See docs/decisions/0067-*.
        var esrb = browse.Esrb is { } esrbKey ? EsrbFilter(esrbKey) : null;

        var games = igdbGames
            .Where(g => esrb is null || EsrbRatingOf(g.AgeRatings) == esrb)
            .Select(MapToGameDto)
            .ToList();
        var result = new PagedGamesResponse(games, igdbGames.Count == limit);

        cache.Set(cacheKey, result, TimeSpan.FromMinutes(30));
        return result;
    }

    public async Task<IReadOnlyList<GenreDto>> GetGenresAsync(CancellationToken cancellationToken = default)
    {
        const string cacheKey = "igdb_genres";
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<GenreDto>? cached) && cached is not null)
            return cached;

        // IGDB has a couple of dozen genres and adds one rarely, so a day is fresh enough.
        var rows = await QueryAsync<IgdbGenre>(
            GenresEndpoint, "fields id,name; sort name asc; limit 100;", cancellationToken);

        IReadOnlyList<GenreDto> result = rows
            .Where(g => !string.IsNullOrWhiteSpace(g.Name))
            .Select(g => new GenreDto(g.Id, g.Name, null))
            .ToList();

        cache.Set(cacheKey, result, TimeSpan.FromHours(24));
        return result;
    }

    public async Task<GameDto?> GetGameByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        var cacheKey = $"igdb_game|{id}";
        if (cache.TryGetValue(cacheKey, out GameDetail? cached))
            return cached is null ? null : await WithPartsAsync(cached, cancellationToken);

        // Everybody who opens one game at once waits on one read of it, and it has one page's turn: a link posted
        // where many people see it would otherwise spend the share on a single game (ADR 0034 §6).
        return await gameReads.JoinAsync(id, abandoned => ReadGameAsync(id, cacheKey, abandoned), cancellationToken);
    }

    /// <summary>The reads of a game's page now under way, by the game's id.</summary>
    private readonly SharedReads<int, GameDto?> gameReads = new();

    /// <summary>What game pages may spend of IGDB's calls. One for the process, as this service is.</summary>
    private readonly GamePageShare gamePages = new();

    /// <summary>A game as IGDB has it now, with its parts, once it is a page's turn.</summary>
    private async Task<GameDto?> ReadGameAsync(int id, string cacheKey, CancellationToken cancellationToken)
    {
        await gamePages.TakeAsync(cancellationToken);

        var query = new StringBuilder()
            .AppendLine(GameDetailFields)
            .AppendLine($"where id = {id};")
            .AppendLine("limit 1;")
            .ToString();

        var igdbGames = await QueryAsync<IgdbGame>(GamesEndpoint, query, cancellationToken);
        var igdbGame = igdbGames.FirstOrDefault();

        if (igdbGame is null)
        {
            // Cache misses briefly too, so a bad ID cannot hammer IGDB on repeat requests
            cache.Set<GameDetail?>(cacheKey, null, TimeSpan.FromMinutes(5));
            return null;
        }

        var editionOf = RelatedGames.EditionOf(igdbGame.GameType, igdbGame.VersionParent?.Id);
        var seriesIds = (igdbGame.Collections ?? []).Select(c => c.Id)
            .Concat(editionOf is null ? [] : igdbGame.VersionParent?.Collections ?? [])
            .ToList();
        var details = MapToDetailsDto(igdbGame);
        var detail = new GameDetail(MapToGameDto(igdbGame) with { Details = details }, details, editionOf, seriesIds);
        cache.Set(cacheKey, detail, GameLifetime);

        return await WithPartsAsync(detail, cancellationToken);
    }

    /// <summary>How long a game is kept as the detail query answered it, and its completion times.</summary>
    private static readonly TimeSpan GameLifetime = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A game as the detail query reads it, with what its related games are asked by: the game it is an edition
    /// of, if it is one, and the ids of its series and of that game's.
    /// </summary>
    private sealed record GameDetail(GameDto Game, GameDetailsDto Details, int? EditionOf, IReadOnlyList<int> SeriesIds);

    /// <summary>
    /// The game with the two parts of its page that are kept apart from it: its completion times and its related
    /// games. Each needs only what the detail query answered, so they go out together, and a page nobody has asked
    /// for lately waits on one more request, not two. Neither throws for IGDB's failure: each answers null for its
    /// part of the page, which the page reads as a render to keep off the edge.
    /// </summary>
    private async Task<GameDto> WithPartsAsync(GameDetail detail, CancellationToken cancellationToken)
    {
        var id = detail.Game.Id;
        var timeToBeat = GetTimeToBeatAsync(id, cancellationToken);
        var related = GetRelatedGamesAsync(id, detail.EditionOf, detail.SeriesIds, cancellationToken);
        await Task.WhenAll(timeToBeat, related);

        return detail.Game with
        {
            Details = detail.Details with { TimeToBeat = await timeToBeat, Related = await related },
        };
    }

    /// <summary>How long a game's related games are kept. A series and a game's children change seldom.</summary>
    private static readonly TimeSpan RelatedGamesLifetime = TimeSpan.FromHours(6);

    /// <summary>
    /// How long a failed read of a part of the game page, its completion times or its related games, is kept:
    /// long enough that a page nobody may cache, read over and over, does not ask IGDB again on every render, and
    /// short enough that the part is soon back.
    /// </summary>
    private static readonly TimeSpan PartFailureLifetime = TimeSpan.FromMinutes(1);

    /// <summary>
    /// A game's community completion times (ADR 0017). Supplementary to the page, so a failure degrades to null
    /// rather than taking the game down with it, and is deliberately caught here: the page renders without them,
    /// and reads the null as a render to keep off the edge. A game IGDB has no times for is
    /// <see cref="TimeToBeatDto.None"/>, an answer like any other, kept as long as one with times.
    /// </summary>
    /// <remarks>
    /// Kept apart from the game's own entry, and a failure for a minute only. Until #352 they were kept with the
    /// game and a failure answered as a game with no times does, so one failed request left the page without
    /// them for the game's half hour, and shared at the edge as whole for up to a day.
    /// </remarks>
    private async Task<TimeToBeatDto?> GetTimeToBeatAsync(int gameId, CancellationToken cancellationToken)
    {
        var cacheKey = $"igdb_time_to_beat|{gameId}";
        if (cache.TryGetValue(cacheKey, out TimeToBeatDto? cached))
            return cached;

        var query = new StringBuilder()
            .AppendLine("fields game_id,hastily,normally,completely,count;")
            .AppendLine($"where game_id = {gameId};")
            .AppendLine("limit 1;")
            .ToString();

        try
        {
            var rows = await QueryAsync<IgdbGameTimeToBeat>(TimeToBeatEndpoint, query, cancellationToken);
            var timeToBeat = MapTimeToBeat(rows.FirstOrDefault());
            cache.Set(cacheKey, timeToBeat, GameLifetime);
            return timeToBeat;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Completion times unavailable for game {GameId}.", gameId);
            cache.Set<TimeToBeatDto?>(cacheKey, null, PartFailureLifetime);
            return null;
        }
    }

    /// <summary>
    /// The rest of a game's series, and its remakes, remasters and editions (#450, ADR 0084). Supplementary to
    /// the page, so a failure degrades to null rather than taking the game down with it, and is deliberately
    /// caught here: the page renders without them, and reads the null as a render to keep off the edge.
    /// </summary>
    /// <remarks>
    /// Kept apart from the game's own entry, and a failure for a minute only: the game is kept for half an hour,
    /// and a failure kept with it would degrade every render of the page for that long, as the completion times'
    /// did until #352.
    /// </remarks>
    private async Task<RelatedGamesDto?> GetRelatedGamesAsync(
        int id, int? editionOf, IReadOnlyCollection<int> seriesIds, CancellationToken cancellationToken)
    {
        var cacheKey = $"igdb_related|{id}";
        if (cache.TryGetValue(cacheKey, out RelatedGamesDto? cached))
            return cached;

        try
        {
            var rows = await QueryAsync<IgdbCalendarGame>(
                GamesEndpoint, RelatedGames.BuildQuery(id, editionOf, seriesIds), cancellationToken);

            if (rows.Count >= RelatedGames.QueryLimit)
            {
                logger.LogWarning(
                    "Related games for game {GameId} reached the {Limit}-row ceiling; the series is cut short.",
                    id, RelatedGames.QueryLimit);
            }

            var related = RelatedGames.Fold(
                id, rows.Select(row => new RelatedCandidate(MapToCalendarGame(row), row.FirstReleaseDate)).ToList());
            cache.Set(cacheKey, related, RelatedGamesLifetime);
            return related;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Related games unavailable for game {GameId}.", id);
            cache.Set<RelatedGamesDto?>(cacheKey, null, PartFailureLifetime);
            return null;
        }
    }

    public async Task<IEnumerable<GameDto>> GetGamesByIdsAsync(
        IEnumerable<int> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.Distinct().ToList();
        if (idList.Count == 0) return [];

        idList.Sort();
        var cacheKey = $"igdb_games_by_ids|{string.Join(',', idList)}";
        if (cache.TryGetValue(cacheKey, out IEnumerable<GameDto>? cached) && cached is not null)
            return cached;

        var result = await FetchGamesByIdsAsync(idList, cancellationToken);

        cache.Set(cacheKey, result, TimeSpan.FromMinutes(30));
        return result;
    }

    public async Task<IReadOnlyList<GameDto>> GetGamesByIdsUncachedAsync(
        IReadOnlyCollection<int> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.Distinct().ToList();
        if (idList.Count == 0) return [];

        return await FetchGamesByIdsAsync(idList, cancellationToken);
    }

    /// <summary>
    /// Fetches full game details for the given IDs, chunked to IGDB's 500-row response cap.
    /// </summary>
    private async Task<List<GameDto>> FetchGamesByIdsAsync(
        List<int> idList, CancellationToken cancellationToken)
    {
        var games = new List<GameDto>(idList.Count);

        foreach (var chunk in idList.Chunk(MaxBatchSize))
        {
            var query = new StringBuilder()
                .AppendLine(GameFields)
                .AppendLine($"where id = ({string.Join(',', chunk)});")
                .AppendLine($"limit {chunk.Length};")
                .ToString();

            var igdbGames = await QueryAsync<IgdbGame>(GamesEndpoint, query, cancellationToken);
            games.AddRange(igdbGames.Select(MapToGameDto));
        }

        return games;
    }

    /// <summary>
    /// The games with the highest current player counts, most popular first.
    /// </summary>
    /// <remarks>
    /// Replaces sorting the catalogue by <c>aggregated_rating</c>, which is a poor proxy for
    /// popularity: it surfaces obscure DLC and re-releases carrying a single perfect review
    /// rather than games anyone recognises.
    /// </remarks>
    public async Task<IEnumerable<GameDto>> GetTrendingAsync(
        int limit, CancellationToken cancellationToken = default)
    {
        if (limit <= 0) return [];

        // Refresh hourly, on a clock-hour key.
        var cacheKey = $"igdb_trending|{limit}|{DateTimeOffset.UtcNow:yyyyMMddHH}";
        if (cache.TryGetValue(cacheKey, out IEnumerable<GameDto>? cached) && cached is not null)
            return cached;

        // Over-fetch: a rail of cover art has to drop games that have no cover, and popularity
        // rows sometimes point at entries that no longer resolve.
        var fetchCount = Math.Min(limit * 3, MaxBatchSize);

        var query = new StringBuilder()
            .AppendLine("fields game_id,value;")
            .AppendLine($"where popularity_type = {SteamPeakPlayersPopularityType};")
            .AppendLine("sort value desc;")
            .AppendLine($"limit {fetchCount};")
            .ToString();

        var primitives = await QueryAsync<IgdbPopularityPrimitive>(
            PopularityEndpoint, query, cancellationToken);

        // Distinct preserves first occurrence, which is the highest-scoring row for that game.
        var rankedIds = primitives
            .Where(p => p.GameId.HasValue)
            .Select(p => p.GameId!.Value)
            .Distinct()
            .ToList();

        if (rankedIds.Count == 0)
        {
            logger.LogWarning("IGDB returned no popularity primitives; the trending rail will be empty.");
            return [];
        }

        var gamesById = (await FetchGamesByIdsAsync(rankedIds, cancellationToken))
            .ToDictionary(g => g.Id);

        // Re-impose the popularity order: the id lookup returns rows in IGDB's own order, not ours.
        IEnumerable<GameDto> result = rankedIds
            .Where(gamesById.ContainsKey)
            .Select(id => gamesById[id])
            .Where(g => !string.IsNullOrWhiteSpace(g.CoverImageUrl))
            .Take(limit)
            .ToList();

        cache.Set(cacheKey, result, TimeSpan.FromHours(1));
        return result;
    }

    /// <summary>
    /// Resolves IGDB game ids onto Steam AppIDs via the <c>external_games</c> endpoint.
    /// </summary>
    /// <remarks>
    /// Games with no Steam presence — console exclusives, most retro titles — are simply absent
    /// from the returned map rather than mapped to a sentinel, so callers can treat a missing key
    /// as "no news available here" and hide the panel entirely.
    /// </remarks>
    public async Task<IReadOnlyDictionary<int, int>> GetSteamAppIdsAsync(
        IEnumerable<int> gameIds, CancellationToken cancellationToken = default)
    {
        var idList = gameIds.Distinct().ToList();
        if (idList.Count == 0) return ReadOnlyDictionary<int, int>.Empty;

        idList.Sort();
        var cacheKey = $"igdb_steam_appids|{string.Join(',', idList)}";
        if (cache.TryGetValue(cacheKey, out IReadOnlyDictionary<int, int>? cached) && cached is not null)
            return cached;

        var map = new Dictionary<int, int>();

        foreach (var chunk in idList.Chunk(ExternalGamesChunkSize))
        {
            var query = new StringBuilder()
                .AppendLine("fields game,uid,external_game_source;")
                .AppendLine($"where game = ({string.Join(',', chunk)}) & external_game_source = {SteamExternalSource};")
                .AppendLine($"limit {MaxBatchSize};")
                .ToString();

            var rows = await QueryAsync<IgdbExternalGame>(ExternalGamesEndpoint, query, cancellationToken);

            foreach (var row in rows)
            {
                // uid is a string even though a Steam AppID is numeric, so parse rather than trust it.
                if (row.Game is { } gameId && int.TryParse(row.Uid, out var appId) && appId > 0)
                    map.TryAdd(gameId, appId);
            }
        }

        // A game's storefront identity effectively never changes, so this caches for a day. Misses
        // are cached with the hits: a console-only library would otherwise re-ask IGDB on every render.
        IReadOnlyDictionary<int, int> result = map;
        cache.Set(cacheKey, result, TimeSpan.FromHours(24));
        return result;
    }

    /// <summary>What the release calendar asks of a game; see <see cref="IgdbCalendarGame"/>.</summary>
    private const string CalendarGameFields =
        "fields id,name,cover.image_id,game_type,parent_game,version_parent,collections.name,first_release_date,game_status;";

    /// <summary>
    /// How long a calendar game is kept. A game's type, parent and series barely change, and its name
    /// and cover rarely; six hours keeps a renamed game from lingering for a day.
    /// </summary>
    private static readonly TimeSpan CalendarGameLifetime = TimeSpan.FromHours(6);

    /// <summary>
    /// The most games one release query names. 1,500 is the largest library measured in a single query
    /// (spec §10: 26 KB, 0.7 s, one page); a bigger one is split rather than sent as a query nobody has
    /// seen IGDB accept.
    /// </summary>
    private const int RelationChunkSize = 1500;

    private static string CalendarGameKey(int id) => $"igdb_calendar_game|{id}";

    public async Task<IReadOnlyDictionary<int, CalendarGame>> GetCalendarGamesAsync(
        IEnumerable<int> ids, CancellationToken cancellationToken = default)
    {
        var found = new Dictionary<int, CalendarGame>();
        var missing = new List<int>();

        // Per game rather than per request: the same games come up for everybody, since a series' next
        // entry is on the calendar of everybody who played its last one.
        foreach (var id in ids.Distinct())
        {
            if (!cache.TryGetValue(CalendarGameKey(id), out CalendarGame? known)) missing.Add(id);
            else if (known is not null) found[id] = known;
        }

        foreach (var chunk in missing.Chunk(MaxBatchSize))
        {
            var query = new StringBuilder()
                .AppendLine(CalendarGameFields)
                .AppendLine($"where id = ({string.Join(',', chunk)});")
                .AppendLine($"limit {chunk.Length};")
                .ToString();

            var answered = (await QueryAsync<IgdbCalendarGame>(GamesEndpoint, query, cancellationToken))
                .ToDictionary(g => g.Id, MapToCalendarGame);

            foreach (var id in chunk)
            {
                // Misses are kept too, for an hour, so a game IGDB has withdrawn is not asked about again
                // on every page load of whoever still has it on a list.
                var game = answered.GetValueOrDefault(id);
                cache.Set(CalendarGameKey(id), game, game is null ? TimeSpan.FromHours(1) : CalendarGameLifetime);
                if (game is not null) found[id] = game;
            }
        }

        return found;
    }

    public async Task<ConnectedReleaseRows> GetConnectedReleaseRowsAsync(
        IReadOnlyCollection<int> gameIds,
        IReadOnlyCollection<int> seriesIds,
        DateOnly from,
        DateOnly to,
        bool withPeriods,
        CancellationToken cancellationToken = default)
    {
        var (rows, truncated) = await ReadReleaseDatesAsync<IgdbConnectedReleaseDate, ReleaseRow>(
            BuildRelationFilters(gameIds, seriesIds)
                .Select(relations => (Func<int, string>)(offset => BuildConnectedReleasesQuery(relations, from, to, withPeriods, offset))),
            MapToReleaseRow,
            row => row.Id,
            cancellationToken);

        if (truncated)
        {
            logger.LogWarning(
                "Connected releases hit the {MaxPages}-page ceiling for {GameCount} games; the answer is partial.",
                MaxPages, gameIds.Count);
        }

        return new ConnectedReleaseRows(rows.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList(), truncated);
    }

    public async Task<ConnectedReleaseRows> GetReleaseRowsAsync(
        IReadOnlyCollection<int> gameIds,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken = default)
    {
        var (rows, truncated) = await ReadReleaseDatesAsync<IgdbConnectedReleaseDate, ReleaseRow>(
            gameIds.Distinct().Order().Chunk(RelationChunkSize)
                .Select(chunk => (Func<int, string>)(offset => BuildReleaseRowsQuery(chunk, from, to, offset))),
            MapToReleaseRow,
            row => row.Id,
            cancellationToken);

        if (truncated)
        {
            logger.LogWarning(
                "Release rows around the calendar hit the {MaxPages}-page ceiling for {GameCount} games; the answer is partial.",
                MaxPages, gameIds.Count);
        }

        return new ConnectedReleaseRows(rows.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList(), truncated);
    }

    public async Task<UndatedReleaseRows> GetUndatedReleaseRowsAsync(
        IReadOnlyCollection<int> gameIds,
        IReadOnlyCollection<int> seriesIds,
        CancellationToken cancellationToken = default)
    {
        var (rows, truncated) = await ReadReleaseDatesAsync<IgdbUndatedReleaseDate, UndatedRow>(
            BuildRelationFilters(gameIds, seriesIds)
                .Select(relations => (Func<int, string>)(offset => BuildUndatedReleasesQuery(relations, offset))),
            MapToUndatedRow,
            row => row.Id,
            cancellationToken);

        if (truncated)
        {
            logger.LogWarning(
                "Undated releases hit the {MaxPages}-page ceiling for {GameCount} games; the answer is partial.",
                MaxPages, gameIds.Count);
        }

        return new UndatedReleaseRows(rows.OrderBy(r => r.Id).ToList(), truncated);
    }

    /// <summary>
    /// Every page of each query, at most <see cref="MaxPages"/> of each, and whether any of them stopped at
    /// that ceiling with more to read.
    /// </summary>
    /// <remarks>
    /// Keyed by the row, because one row can be found by more than one query: the series query finds rows
    /// the games query found too.
    /// </remarks>
    /// <param name="queries">Each query, given the offset of the page it is to read.</param>
    private async Task<(IReadOnlyCollection<TRow> Rows, bool Truncated)> ReadReleaseDatesAsync<TIgdb, TRow>(
        IEnumerable<Func<int, string>> queries,
        Func<TIgdb, TRow?> map,
        Func<TRow, int> idOf,
        CancellationToken cancellationToken)
        where TRow : class
    {
        var rows = new Dictionary<int, TRow>();
        var truncated = false;

        foreach (var query in queries)
        {
            var lastPageWasFull = false;

            for (var page = 0; page < MaxPages; page++)
            {
                var batch = await QueryAsync<TIgdb>(ReleaseDatesEndpoint, query(page * MaxBatchSize), cancellationToken);

                foreach (var row in batch.Select(map).OfType<TRow>())
                    rows.TryAdd(idOf(row), row);

                lastPageWasFull = batch.Count == MaxBatchSize;
                if (!lastPageWasFull) break;
            }

            truncated |= lastPageWasFull;
        }

        return (rows.Values, truncated);
    }

    /// <summary>
    /// The three relations of spec §3.2 as Apicalypse filters: the games themselves, the games whose
    /// <c>parent_game</c> or <c>version_parent</c> is one of them, and the games in their series.
    /// </summary>
    /// <remarks>
    /// One filter — so one query — for any library up to <see cref="RelationChunkSize"/> games, which is
    /// what was measured. A bigger one is split into a filter per chunk of games and per chunk of series,
    /// each its own query, rather than one query longer than any IGDB has been seen to accept.
    /// </remarks>
    internal static List<string> BuildRelationFilters(IReadOnlyCollection<int> gameIds, IReadOnlyCollection<int> seriesIds)
    {
        var byGame = gameIds.Distinct().Order().Chunk(RelationChunkSize)
            .Select(chunk => string.Join(',', chunk))
            .Select(ids => $"game = ({ids}) | game.parent_game = ({ids}) | game.version_parent = ({ids})")
            .ToList();

        var bySeries = seriesIds.Distinct().Order().Chunk(RelationChunkSize)
            .Select(chunk => $"game.collections = ({string.Join(',', chunk)})")
            .ToList();

        if (byGame.Count == 0) return [];

        return byGame.Count == 1 && bySeries.Count <= 1
            ? [string.Join(" | ", byGame.Concat(bySeries))]
            : [.. byGame, .. bySeries];
    }

    /// <summary>
    /// One page of the release query: the rows a relation filter reaches, dated in the window.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row known to the day is selected by its date. A row known only to a month, quarter or year
    /// cannot be: its stored date is a stand-in — the first of the month, the last day of the quarter or
    /// of the year (spec §4) — so a year-only 2027 is the 31st of December 2027, and a window ending in
    /// September 2027 would never reach it. Those rows are asked for across the widest range whose
    /// stand-ins could belong to a period overlapping the window — from a month before it to a year
    /// after — and <see cref="ConnectedReleases"/> keeps the ones that really overlap.
    /// </para>
    /// <para>
    /// Sorted by id, not by date, so that paging is stable: rows sharing a date could otherwise move
    /// between pages and be skipped or read twice.
    /// </para>
    /// </remarks>
    internal static string BuildConnectedReleasesQuery(
        string relations, DateOnly from, DateOnly to, bool withPeriods, int offset)
    {
        // A row with no date_format is an old one, from before IGDB recorded it, and was dated to the day.
        var days = $"(date_format = 0 | date_format = null) & date >= {UnixDay(from)} & date < {UnixDay(to)}";

        // Widened in seconds rather than with AddDays: a window starting on DateOnly's first day, or ending on
        // its last, is one validation accepts, and stepping a month or a year past either end would throw —
        // a 500 for a well-formed request. IGDB is simply asked about seconds no row has.
        var window = withPeriods
            ? $"({days}) | (date_format = (1,2,3,4,5,6) & date >= {UnixDay(from) - 31 * TimeSpan.SecondsPerDay} & date < {UnixDay(to) + 366 * TimeSpan.SecondsPerDay})"
            : days;

        return new StringBuilder()
            .AppendLine("fields game,date,date_format,y,m,status,platform.name,platform.abbreviation;")
            .AppendLine($"where ({relations}) & ({window});")
            .AppendLine("sort id asc;")
            .AppendLine($"limit {MaxBatchSize};")
            .AppendLine($"offset {offset};")
            .ToString();
    }

    /// <summary>
    /// One page of the rows F5 compares a band with where its period runs past the window: every dated row
    /// of the games, and of their editions, stored from one day to another, whatever its precision.
    /// </summary>
    /// <remarks>
    /// Editions as well, because F5 compares the game a row is shown as: the Ultimate Edition's day hides
    /// the game's year (F3). A finer row inside a band's period is stored inside it too — a day on itself, a
    /// month on its first day, a quarter on its last — so the band's own days are the range to ask. A row
    /// with no date is never matched by a comparison with one, which was checked live on 2026-10-08.
    /// </remarks>
    /// <param name="to">Exclusive.</param>
    internal static string BuildReleaseRowsQuery(IReadOnlyCollection<int> gameIds, DateOnly from, DateOnly to, int offset)
    {
        var ids = string.Join(',', gameIds);

        return new StringBuilder()
            .AppendLine("fields game,date,date_format,y,m,status,platform.name,platform.abbreviation;")
            .AppendLine($"where (game = ({ids}) | game.version_parent = ({ids})) & date >= {UnixDay(from)} & date < {UnixDay(to)};")
            .AppendLine("sort id asc;")
            .AppendLine($"limit {MaxBatchSize};")
            .AppendLine($"offset {offset};")
            .ToString();
    }

    /// <summary>
    /// One page of the rows a relation filter reaches that have no date at all (K4), for games IGDB has no
    /// date for anywhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row to be decided is no news about a game that has a date elsewhere. Of 399 games a 300-game library
    /// reached through undated rows on 2026-10-08, 124 had a dated row as well — Far Cry 4 is "to be
    /// decided" on Stadia — so only games with no <c>first_release_date</c> are asked about, which is IGDB's
    /// own word for a game with no date anywhere.
    /// </para>
    /// <para>
    /// No date range: there is nothing to range over. Sorted by id, as every paged query here is.
    /// </para>
    /// </remarks>
    internal static string BuildUndatedReleasesQuery(string relations, int offset) =>
        new StringBuilder()
            .AppendLine("fields game,status,platform.name,platform.abbreviation;")
            .AppendLine($"where ({relations}) & date_format = 7 & game.first_release_date = null;")
            .AppendLine("sort id asc;")
            .AppendLine($"limit {MaxBatchSize};")
            .AppendLine($"offset {offset};")
            .ToString();

    private static UndatedRow? MapToUndatedRow(IgdbUndatedReleaseDate row) =>
        row.Game is int gameId
            ? new UndatedRow(row.Id, gameId, MapToReleasePlatform(row.Platform), row.Status)
            : null;

    /// <summary>A row's platform as the calendar names it: by its abbreviation where IGDB has one.</summary>
    private static PlatformDto? MapToReleasePlatform(IgdbPlatform? platform) =>
        platform is { } p ? new PlatformDto(p.Id, p.Name, p.Abbreviation ?? p.Name, null, null) : null;

    /// <summary>Midnight UTC on the day, which is where IGDB puts a date known to the day.</summary>
    private static long UnixDay(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();

    private static ReleaseRow? MapToReleaseRow(IgdbConnectedReleaseDate row)
    {
        if (row.Game is not int gameId || row.Date is not long seconds) return null;

        return new ReleaseRow(
            row.Id,
            gameId,
            DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime),
            row.DateFormat,
            row.Y,
            row.M,
            MapToReleasePlatform(row.Platform),
            row.Status);
    }

    private static CalendarGame MapToCalendarGame(IgdbCalendarGame g) =>
        new(
            g.Id,
            g.Name,
            g.Cover?.ImageId is { } coverId ? $"{ImageBaseUrl}/t_cover_big/{coverId}.jpg" : null,
            g.GameType,
            g.ParentGame,
            g.VersionParent,
            (g.Collections ?? [])
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => new SeriesRef(c.Id, c.Name!))
                .ToList(),
            Dated: g.FirstReleaseDate is not null,
            g.GameStatus);

    /// <summary>
    /// How long IGDB's events for a window are kept. They are added late — half of a year's events
    /// three days or less before they began (spec §5) — so an hour, not a day.
    /// </summary>
    private static readonly TimeSpan EventsLifetime = TimeSpan.FromHours(1);

    public async Task<IReadOnlyList<GameEvent>> GetEventsAsync(
        DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        // The same for everybody, so one copy per window serves every reader whose day it is.
        var cacheKey = $"igdb_events|{from:yyyy-MM-dd}|{to:yyyy-MM-dd}";
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<GameEvent>? cached) && cached is not null)
            return cached;

        var events = new Dictionary<int, GameEvent>();
        var lastPageWasFull = false;

        for (var page = 0; page < MaxPages; page++)
        {
            var batch = await QueryAsync<IgdbEvent>(
                EventsEndpoint, BuildEventsQuery(from, to, page * MaxBatchSize), cancellationToken);

            foreach (var e in batch.Select(MapToGameEvent).OfType<GameEvent>())
                events.TryAdd(e.Id, e);

            lastPageWasFull = batch.Count == MaxBatchSize;
            if (!lastPageWasFull) break;
        }

        IReadOnlyList<GameEvent> result = events.Values.OrderBy(e => e.StartsAt).ThenBy(e => e.Id).ToList();

        // A year holds about two hundred events, so this is a bug rather than a busy year — and a partial
        // answer is not kept, as a partial set of releases is not.
        if (lastPageWasFull)
        {
            logger.LogWarning("IGDB events hit the {MaxPages}-page ceiling; the answer is partial.", MaxPages);
            return result;
        }

        cache.Set(cacheKey, result, EventsLifetime);
        return result;
    }

    /// <summary>
    /// One page of the events overlapping a window: begun before it ends, and not ended before it starts.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Widened by a day at each end, in UTC, because a reader's day is a local one: the first day of the
    /// window starts at 10:00 UTC the day before in Kiribati and the last ends at noon UTC the day after in
    /// Baker Island. Done in seconds rather than with <c>AddDays</c>, so that a window at either end of what
    /// a <see cref="DateOnly"/> can hold is a number IGDB has no rows for rather than an exception.
    /// </para>
    /// <para>
    /// An event IGDB gave no end is taken to be the instant it starts. Sorted by id so that paging is
    /// stable, as the release query is.
    /// </para>
    /// </remarks>
    internal static string BuildEventsQuery(DateOnly from, DateOnly to, int offset)
    {
        var starts = UnixDay(from) - TimeSpan.SecondsPerDay;
        var ends = UnixDay(to) + TimeSpan.SecondsPerDay;

        return new StringBuilder()
            .AppendLine("fields name,start_time,end_time,live_stream_url;")
            .AppendLine($"where start_time < {ends} & (end_time >= {starts} | (end_time = null & start_time >= {starts}));")
            .AppendLine("sort id asc;")
            .AppendLine($"limit {MaxBatchSize};")
            .AppendLine($"offset {offset};")
            .ToString();
    }

    /// <summary>Null for a row with nothing to show: no name, or no time to put it at.</summary>
    internal static GameEvent? MapToGameEvent(IgdbEvent e)
    {
        if (string.IsNullOrWhiteSpace(e.Name) || e.StartTime is not long starts) return null;

        var startsAt = DateTimeOffset.FromUnixTimeSeconds(starts);

        // An end before the start is a typo, and drawing it would be drawing nothing.
        DateTimeOffset? endsAt = e.EndTime is long ends && ends >= starts ? DateTimeOffset.FromUnixTimeSeconds(ends) : null;

        return new GameEvent(e.Id, e.Name.Trim(), startsAt, endsAt, WebAddress(e.LiveStreamUrl));
    }

    /// <summary>
    /// The address when it is one a link can point at, and null otherwise. The client renders it as a link,
    /// as it does a curated event's, so it is held to the same two schemes.
    /// </summary>
    private static string? WebAddress(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var address)
        && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
            ? address.AbsoluteUri
            : null;

    /// <summary>
    /// What the Coming soon and Just out panels ask of a game; see <see cref="IgdbComingSoonGame"/>.
    /// </summary>
    private const string ComingSoonFields =
        "fields id,name,cover.image_id,game_type,parent_game,version_parent,game_status,first_release_date,hypes,"
        + "release_dates.date,release_dates.date_format,release_dates.y,release_dates.m,release_dates.status,"
        + "release_dates.platform.name,release_dates.platform.abbreviation;";

    /// <summary>
    /// How long the Coming soon panel's candidates are kept: a day, keyed by the UTC day as well, so that a
    /// new day asks again. Release dates move slowly, and the panel's rules run on every composition, so a
    /// game that came out yesterday leaves it however old this is (ADR 0071).
    /// </summary>
    private static readonly TimeSpan ComingSoonLifetime = TimeSpan.FromHours(24);

    public async Task<ComingSoonCandidates> GetComingSoonCandidatesAsync(
        DateOnly today, IReadOnlyCollection<int> pinned, CancellationToken cancellationToken = default)
    {
        var pins = pinned.Distinct().Order().ToList();

        // The same for everybody, so one copy a day serves every reader; a pin changes the question.
        var cacheKey = $"igdb_coming_soon|{today:yyyy-MM-dd}|{string.Join(',', pins)}";
        if (cache.TryGetValue(cacheKey, out ComingSoonCandidates? cached) && cached is not null)
            return cached;

        var games = await QueryAsync<IgdbComingSoonGame>(
            GamesEndpoint, BuildComingSoonQuery(today, pins), cancellationToken);
        var result = new ComingSoonCandidates(
            games.Select(MapToComingSoonCandidate).ToList(), Truncated: games.Count == MaxBatchSize);

        // Ninety games were candidates on 2026-10-25, so this is a bug rather than a busy season. The
        // answer is in follows order, so the panel's ten are still at the top of it, and it is kept.
        if (result.Truncated)
            logger.LogWarning("IGDB's upcoming games filled a page of {MaxBatchSize}; the Coming soon candidates are partial.", MaxBatchSize);

        // What a field IGDB has removed looks like: no rows and no error. Said once a day, since an empty
        // panel is otherwise just a panel that is not drawn. Judged without the pinned games, which are asked
        // for by their id and come back whatever became of the follows: counted with them, one pin would keep
        // this from ever being said.
        if (games.All(g => pins.Contains(g.Id)))
            logger.LogWarning("IGDB answered no upcoming games with {MinHypes} follows or more; the Coming soon panel has only what is pinned.", ComingSoon.MinHypes);

        cache.Set(cacheKey, result, ComingSoonLifetime);
        return result;
    }

    /// <summary>
    /// The Coming soon panel's one query: the new games with a release row stored from this month's first day
    /// to well past the window, with the follows to be shown, most followed first — and the pinned games by
    /// their id, whatever they are, for <see cref="ComingSoon"/> to judge by the same rules.
    /// </summary>
    /// <remarks>
    /// <para>
    /// By a release row in the range, and not by <c>first_release_date</c>, because that is the game's
    /// earliest date of any kind and the rules are about its first full release. On 2026-10-25 it was an
    /// early-access day for every game still in early access — Inzoi's was the 28th of March 2025, with its
    /// full release in Q1 2027 — and it can as well be a month or quarter IGDB never came back to. Selected by
    /// it, those games never reached the rules: four early-access games with a 1.0 in or around the window,
    /// Path of Exile 2's on the 11th of December among them. A row in the range brings in released games that
    /// have a port coming as well, which the rules drop as out already.
    /// </para>
    /// <para>
    /// A row known only to a month or a quarter is stored on a stand-in (spec §4): the month's first day, the
    /// quarter's last. So the range starts on the first of this month, where a row known only to be "October"
    /// is, and ends a quarter's length after the window, where a quarter that starts inside it is.
    /// <see cref="ComingSoon"/> keeps what really falls in the window.
    /// </para>
    /// <para>
    /// The floor of follows is in the query and not only in the rules, so that one page holds every
    /// candidate: there were ninety on 2026-10-25, against a page of five hundred.
    /// </para>
    /// </remarks>
    internal static string BuildComingSoonQuery(DateOnly today, IReadOnlyCollection<int> pinned)
    {
        var from = new DateOnly(today.Year, today.Month, 1);
        var to = today.AddDays(ComingSoon.WindowDays + 93);

        var upcoming = $"game_type = ({string.Join(',', ComingSoon.GameTypes)}) & version_parent = null"
            + $" & hypes >= {ComingSoon.MinHypes}"
            + $" & release_dates.date >= {UnixDay(from)} & release_dates.date < {UnixDay(to)}";

        var where = pinned.Count == 0 ? upcoming : $"({upcoming}) | id = ({string.Join(',', pinned)})";

        return new StringBuilder()
            .AppendLine(ComingSoonFields)
            .AppendLine($"where {where};")
            .AppendLine("sort hypes desc;")
            .AppendLine($"limit {MaxBatchSize};")
            .ToString();
    }

    private static ComingSoonCandidate MapToComingSoonCandidate(IgdbComingSoonGame g) =>
        new(MapToPanelGame(g), g.Hypes ?? 0, MapToPanelRows(g));

    /// <summary>A game as the home page's release panels judge it, without its rows.</summary>
    private static CalendarGame MapToPanelGame(IgdbComingSoonGame g) =>
        MapToCalendarGame(new IgdbCalendarGame(
            g.Id, g.Name, g.Cover, g.GameType, g.ParentGame, g.VersionParent, null, g.FirstReleaseDate, g.GameStatus));

    /// <summary>A game's release rows, each given the game it came nested in, which IGDB leaves out.</summary>
    private static List<ReleaseRow> MapToPanelRows(IgdbComingSoonGame g) =>
        (g.ReleaseDates ?? [])
            .Select(row => MapToReleaseRow(row with { Game = g.Id }))
            .OfType<ReleaseRow>()
            .ToList();

    /// <summary>
    /// How long each of the Just out panel's two lists is kept: a day, keyed by the UTC day, as Coming soon's
    /// candidates are. IGDB calculates its Twitch figures once a day, so asking more often learns nothing.
    /// </summary>
    private static readonly TimeSpan JustOutLifetime = TimeSpan.FromHours(24);

    public async Task<JustOutCandidates> GetJustOutCandidatesAsync(
        DateOnly today, IReadOnlyCollection<int> pinned, CancellationToken cancellationToken = default)
    {
        var pins = pinned.Distinct().Order().ToList();

        // Two lists, asked for, kept and lost apart (ADR 0104 §3): the most watched, and the games people
        // followed ahead of their release, the largest of which IGDB's Twitch figure does not count, with the
        // pinned ones. A list that cannot be asked for is not kept, so the next composition asks for it alone.
        //
        // Degrades on purpose where one fails beside the other: that costs the panel a list and not the
        // panel, and the answer says it is partial, so that the home page is not kept with half of it. What
        // counts as the caller leaving is the caller's token, as in the home composite: somebody else's
        // timeout is an OperationCanceledException too.
        JustOutWatched? watched = null;
        try
        {
            watched = await GetJustOutWatchedAsync(today, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "IGDB could not be asked for the new games most watched on Twitch; the Just out panel is without them.");
        }

        IReadOnlyList<IgdbComingSoonGame>? followed = null;
        try
        {
            followed = await GetJustOutFollowedAsync(today, pins, cancellationToken);
        }
        // Caught only beside the other list. With neither there is no panel to compose, and the failure is the
        // caller's to see.
        catch (Exception ex) when (watched is not null && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "IGDB could not be asked for the new games people followed ahead of their release; the Just out panel is without them and without its pins.");
        }

        // A game both watched and followed came back twice, the same both times, and is one candidate.
        IEnumerable<IgdbComingSoonGame> mostWatched = watched?.Games ?? [];
        var games = mostWatched
            .Concat(followed ?? [])
            .DistinctBy(g => g.Id)
            .Select(g => new JustOutCandidate(
                MapToPanelGame(g), watched?.Figures.GetValueOrDefault(g.Id) ?? 0, MapToPanelRows(g), g.Hypes ?? 0))
            .ToList();

        return new JustOutCandidates(games, Partial: watched is null || followed is null);
    }

    /// <summary>The Just out panel's most watched list, as IGDB answered it.</summary>
    /// <param name="Figures">IGDB's Twitch figure for each of its five hundred most watched games, by game.</param>
    /// <param name="Games">Which of those are new games with a release row in the window.</param>
    private sealed record JustOutWatched(IReadOnlyDictionary<int, double> Figures, IReadOnlyList<IgdbComingSoonGame> Games);

    private async Task<JustOutWatched> GetJustOutWatchedAsync(DateOnly today, CancellationToken cancellationToken)
    {
        // The same for everybody and nothing to do with the pins, so one copy a day serves every reader and a
        // change of pin asks for none of it again.
        var cacheKey = $"igdb_just_out_watched|{today:yyyy-MM-dd}";
        if (cache.TryGetValue(cacheKey, out JustOutWatched? cached) && cached is not null)
            return cached;

        // Two requests, since a popularity row cannot be filtered by its game's release dates: the most
        // watched games first, then which of them came out in the window. Five hundred of the first held
        // seventy that passed the rules on 2026-10-25.
        var primitives = await QueryAsync<IgdbPopularityPrimitive>(
            PopularityEndpoint, BuildJustOutPopularityQuery(), cancellationToken);

        // Sorted most watched first, so the first row for a game is its highest.
        var figures = new Dictionary<int, double>();
        foreach (var p in primitives)
        {
            if (p is { GameId: int id, Value: double value }) figures.TryAdd(id, value);
        }

        IReadOnlyList<IgdbComingSoonGame> games = figures.Count == 0
            ? []
            : await QueryAsync<IgdbComingSoonGame>(GamesEndpoint, BuildJustOutQuery(today, figures.Keys), cancellationToken);

        // What a removed popularity type looks like: no rows and no error. Said once a day, and of this list
        // alone, since a panel short of one of its lists is otherwise just a panel.
        if (games.Count == 0)
            logger.LogWarning("IGDB answered no games watched on Twitch that came out in the last {WindowDays} days; the Just out panel is without its most watched.", JustOut.WindowDays);

        var result = new JustOutWatched(figures, games);
        cache.Set(cacheKey, result, JustOutLifetime);
        return result;
    }

    /// <summary>
    /// The Just out panel's followed list, as IGDB answered it: the new games with a release row in the window
    /// that enough people followed, and the pinned ones.
    /// </summary>
    private async Task<IReadOnlyList<IgdbComingSoonGame>> GetJustOutFollowedAsync(
        DateOnly today, IReadOnlyList<int> pins, CancellationToken cancellationToken)
    {
        // The same for everybody, so one copy a day serves every reader; a pin changes the question.
        var cacheKey = $"igdb_just_out_followed|{today:yyyy-MM-dd}|{string.Join(',', pins)}";
        if (cache.TryGetValue(cacheKey, out IReadOnlyList<IgdbComingSoonGame>? cached) && cached is not null)
            return cached;

        IReadOnlyList<IgdbComingSoonGame> games = await QueryAsync<IgdbComingSoonGame>(
            GamesEndpoint, BuildJustOutAwaitedQuery(today, pins), cancellationToken);

        // What a removed field looks like: no rows and no error. Said once a day, and of this list alone.
        // Judged without the pinned games, which are asked for by their id and come back whatever became of
        // the follows: counted with them, one pin would keep this from ever being said.
        if (games.All(g => pins.Contains(g.Id)))
            logger.LogWarning("IGDB answered no games out in the last {WindowDays} days with {MinHypes} follows or more; the Just out panel is without its most followed.", JustOut.WindowDays, ComingSoon.MinHypes);

        // Sixty-nine on 2026-11-22, against a page of five hundred. The answer is in follows order, so the
        // most followed are still at the top of it, and it is kept.
        if (games.Count == MaxBatchSize)
            logger.LogWarning("IGDB's newly released games with follows filled a page of {MaxBatchSize}; the Just out candidates are partial.", MaxBatchSize);

        cache.Set(cacheKey, games, JustOutLifetime);
        return games;
    }

    /// <summary>The Just out panel's first query: the most watched games on Twitch, most watched first.</summary>
    internal static string BuildJustOutPopularityQuery() =>
        new StringBuilder()
            .AppendLine("fields game_id,value;")
            .AppendLine($"where popularity_type = {TwitchHoursWatchedPopularityType};")
            .AppendLine("sort value desc;")
            .AppendLine($"limit {MaxBatchSize};")
            .ToString();

    /// <summary>
    /// The Just out panel's second query: which of the most watched games are new games with a release row
    /// stored in the window, with every release row, its platform, and the game's follows.
    /// </summary>
    /// <remarks>
    /// By a release row and not by <c>first_release_date</c>, for Coming soon's reason: that is an early-access
    /// day for a game whose full release came later. Only a row known to the day counts, and a day is stored
    /// on itself, so the range is the window's days exactly, up to yesterday. A game with a port in the window
    /// comes back too, and <see cref="JustOut"/> drops it as out before.
    /// </remarks>
    internal static string BuildJustOutQuery(DateOnly today, IEnumerable<int> ids)
    {
        var from = today.AddDays(-JustOut.WindowDays);

        return new StringBuilder()
            .AppendLine(ComingSoonFields)
            .AppendLine($"where id = ({string.Join(',', ids)})"
                + $" & game_type = ({string.Join(',', ComingSoon.GameTypes)}) & version_parent = null"
                + $" & release_dates.date >= {UnixDay(from)} & release_dates.date < {UnixDay(today)};")
            .AppendLine($"limit {MaxBatchSize};")
            .ToString();
    }

    /// <summary>
    /// The Just out panel's third query: the new games with a release row stored in the window that people
    /// followed ahead of their release, most followed first, and the pinned games by their id, whatever they
    /// are, for <see cref="JustOut"/> to judge by the same rules.
    /// </summary>
    /// <remarks>
    /// Coming soon's query turned to face the other way (ADR 0104): the same floor of follows, in the query so
    /// that one page holds every candidate, and the same range by a release row and not by
    /// <c>first_release_date</c>. It is the way in for the games IGDB's Twitch figure does not count. Read on
    /// 2026-11-22, that figure was 0.00000025 for Grand Theft Auto VI, three days out and followed by 1,584,
    /// against 0.000226 for the five-hundredth game, and zero for Grand Theft Auto V, League of Legends and
    /// Fortnite.
    /// </remarks>
    internal static string BuildJustOutAwaitedQuery(DateOnly today, IReadOnlyCollection<int> pinned)
    {
        var from = today.AddDays(-JustOut.WindowDays);

        var awaited = $"game_type = ({string.Join(',', ComingSoon.GameTypes)}) & version_parent = null"
            + $" & hypes >= {ComingSoon.MinHypes}"
            + $" & release_dates.date >= {UnixDay(from)} & release_dates.date < {UnixDay(today)}";

        var where = pinned.Count == 0 ? awaited : $"({awaited}) | id = ({string.Join(',', pinned)})";

        return new StringBuilder()
            .AppendLine(ComingSoonFields)
            .AppendLine($"where {where};")
            .AppendLine("sort hypes desc;")
            .AppendLine($"limit {MaxBatchSize};")
            .ToString();
    }

    public Task<IEnumerable<PlatformDto>> GetActivePlatformsAsync()
    {
        var entries = configuration
            .GetSection("ActivePlatforms")
            .Get<List<ActivePlatformConfig>>() ?? [];

        IEnumerable<PlatformDto> result = entries
            .Select(p => new PlatformDto(p.Id, p.Name, p.Abbreviation, null, null))
            .OrderBy(p => p.Name)
            .ToList();

        return Task.FromResult(result);
    }

    public async Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await QueryAsync<IgdbGame>(GamesEndpoint, "fields id; limit 1;", cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "IGDB readiness check failed.");
            return false;
        }
    }

    private sealed record ActivePlatformConfig(int Id, string Name, string Abbreviation);

    /// <summary>
    /// The Apicalypse query behind one page of the browse listing or of a search.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The filters apply to both, and every value in them is an integer — one the controller has
    /// already range-checked, or the IGDB id this class holds for an ESRB key — so only the search
    /// needs escaping.
    /// </para>
    /// <para>
    /// The order and its floor apply only when nobody is searching. A search must reach every game,
    /// however thinly reviewed (ADR 0016), and IGDB orders search results itself — it answers a
    /// <c>search</c> that also carries a <c>sort</c> with a 406.
    /// </para>
    /// </remarks>
    /// <param name="now">What "released" means for newest first. Passed in so the query is testable.</param>
    internal static string BuildQuery(
        int offset,
        int limit,
        string? search,
        GameBrowseQuery? browse = null,
        DateTimeOffset? now = null)
    {
        browse ??= GameBrowseQuery.Default;

        var sb = new StringBuilder();
        sb.AppendLine(GameFields);

        var where = new List<string>();

        if (browse.PlatformId is int platformId) where.Add($"platforms = ({platformId})");
        if (browse.GenreId is int genreId) where.Add($"genres = ({genreId})");

        if (browse.Year is int year)
        {
            var from = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            var to = new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            where.Add($"first_release_date >= {from}");
            where.Add($"first_release_date < {to}");
        }

        if (browse.MinScore is int minScore)
        {
            // A score floor needs a critic floor, or "80 and above" is every game one critic loved.
            where.Add($"aggregated_rating >= {minScore}");
            where.Add($"aggregated_rating_count >= {MinAggregatedRatingCount}");
        }

        if (browse.Esrb is { } esrbKey)
        {
            // IGDB matches every condition on age_ratings against one row, so these two ask for an
            // ESRB row of this rating; the category alone would do, since it names the board too.
            // A game with no ESRB row is not matched at all. The one-row rule is also why nothing
            // here can say "and no stricter rating": GetGamesAsync drops the games that hold one.
            where.Add($"age_ratings.organization = {EsrbOrganization}");
            where.Add($"age_ratings.rating_category = ({EsrbFilter(esrbKey).Category})");
        }

        string? sort = null;

        if (!string.IsNullOrWhiteSpace(search))
        {
            // Escape backslashes and double-quotes to prevent Apicalypse query injection
            var safeSearch = search.Replace("\\", "\\\\").Replace("\"", "\\\"");
            sb.AppendLine($"search \"{safeSearch}\";");
        }
        else
        {
            switch (browse.Sort)
            {
                case GameSortKeys.Popular:
                    // Ranked by the ratings IGDB holds, which is a ranking by attention in itself, so
                    // it needs no critic: a game players rated heavily and no outlet reviewed belongs
                    // near the top. The floor only keeps the far end of the pages clean.
                    where.Add($"total_rating_count >= {MinListedRatingCount}");
                    sort = "total_rating_count desc";
                    break;

                case GameSortKeys.Newest:
                    // An order by date says nothing about the game, so it takes both floors: enough
                    // ratings, and at least one critic. Unreleased games wait for their date.
                    var released = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
                    where.Add($"first_release_date <= {released}");
                    where.Add($"total_rating_count >= {MinListedRatingCount}");
                    where.Add("aggregated_rating_count >= 1");
                    sort = "first_release_date desc";
                    break;

                case GameSortKeys.Name:
                    where.Add($"total_rating_count >= {MinListedRatingCount}");
                    where.Add("aggregated_rating_count >= 1");
                    sort = "name asc";
                    break;

                default:
                    // Sorting the whole catalogue by aggregated_rating puts the long tail first: obscure
                    // DLC, special editions and console re-releases carrying a single perfect review
                    // all score exactly 100. Requiring a minimum number of contributing critics is what
                    // makes the sort mean anything.
                    where.Add($"aggregated_rating_count >= {MinAggregatedRatingCount}");
                    sort = "aggregated_rating desc";
                    break;
            }
        }

        // Distinct, because a score filter and the critic-score order ask for the same critic floor.
        if (where.Count > 0) sb.AppendLine($"where {string.Join(" & ", where.Distinct())};");
        if (sort is not null) sb.AppendLine($"sort {sort};");

        sb.AppendLine($"limit {limit};");
        sb.AppendLine($"offset {offset};");

        return sb.ToString();
    }

    private static GameDto MapToGameDto(IgdbGame g)
    {
        var coverUrl = g.Cover?.ImageId is { } coverId
            ? $"{ImageBaseUrl}/t_cover_big/{coverId}.jpg"
            : null;

        var backgroundUrl = g.Artworks?.FirstOrDefault(a => a.ImageId is not null)?.ImageId is { } artId
            ? $"{ImageBaseUrl}/t_1080p/{artId}.jpg"
            : null;

        var trailerUrl = g.Videos?.FirstOrDefault(v => v.VideoId is not null)?.VideoId is { } vidId
            ? $"https://www.youtube.com/watch?v={vidId}"
            : null;

        // The official site or nothing. It used to fall back to the first link of any kind, which was
        // every game's answer once IGDB stopped returning `category`: The Witcher 3's "Official Site"
        // was its Facebook page. The stores have a row of their own on the game page now. In id order,
        // as the store links are, so that a game with two gives the same answer on every read.
        var website = g.Websites?
            .Where(w => w.Type == OfficialWebsiteType)
            .OrderBy(w => w.Id)
            .Select(w => WebAddress(w.Url))
            .FirstOrDefault(address => address is not null);

        // The headline score is total_rating - IGDB's blend of critic and user scores - because it
        // is backed by orders of magnitude more opinions than aggregated_rating alone. Falls back
        // to the raw user rating when IGDB has published no blend. Both arrive 0-100 and are shown
        // out of 10.
        var ratingSource = g.TotalRating ?? g.Rating;
        float? rating = ratingSource.HasValue ? (float)Math.Round(ratingSource.Value / 10.0, 1) : null;
        var ratingCount = g.TotalRating.HasValue ? g.TotalRatingCount : null;

        int? criticScore = g.AggregatedRating.HasValue ? (int)Math.Round(g.AggregatedRating.Value) : null;

        var esrbRating = MapEsrbRating(g.AgeRatings);

        DateOnly? releaseDate = g.FirstReleaseDate.HasValue
            ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(g.FirstReleaseDate.Value).UtcDateTime)
            : null;

        var genres = g.Genres?.Select(genre => new GenreDto(genre.Id, genre.Name, null)).ToList()
            ?? [];

        var platforms = g.Platforms?.Select(p => new PlatformDto(
                p.Id, p.Name, p.Abbreviation ?? p.Name, null, null)).ToList()
            ?? [];

        var developers = g.InvolvedCompanies?
                .Where(ic => ic.Developer)
                .Select(ic => new DeveloperDto(ic.Company.Id, ic.Company.Name, null, null, null, null, null))
                .ToList()
            ?? [];

        var publishers = g.InvolvedCompanies?
                .Where(ic => ic.Publisher)
                .Select(ic => new PublisherDto(ic.Company.Id, ic.Company.Name, null, null, null, null, null))
                .ToList()
            ?? [];

        return new GameDto(
            g.Id,
            g.Name,
            g.Summary,
            releaseDate,
            coverUrl,
            backgroundUrl,
            trailerUrl,
            website,
            rating,
            ratingCount,
            criticScore,
            g.AggregatedRatingCount,
            esrbRating,
            platforms,
            genres,
            developers,
            publishers,
            Details: null);
    }

    /// <summary>
    /// Builds the detail-only half of a game. Named entities are flattened to their names - the
    /// page renders them as chips and the ids are not linkable anywhere yet.
    /// </summary>
    /// <remarks>
    /// The completion times and the related games are not the detail query's, and are left null here for
    /// <see cref="WithPartsAsync"/> to fill in.
    /// </remarks>
    internal static GameDetailsDto MapToDetailsDto(IgdbGame g)
    {
        var screenshots = g.Screenshots?
                .Where(sc => sc.ImageId is not null)
                .Select(sc => $"{ImageBaseUrl}/t_screenshot_big/{sc.ImageId}.jpg")
                .ToList()
            ?? [];

        return new GameDetailsDto(
            TimeToBeat: null,
            screenshots,
            MapRelatedGames(g.SimilarGames),
            MapRelatedGames(g.Dlcs),
            MapRelatedGames(g.Expansions),
            MapRelatedGame(g.ParentGame),
            Names(g.GameModes),
            FoldMultiplayerModes(g.MultiplayerModes),
            Names(g.Themes),
            Names(g.PlayerPerspectives),
            Names(g.GameEngines),
            Names(g.Collections),
            Names(g.Franchises),
            MapLanguages(g.LanguageSupports),
            StoreLinks.Map(g.Websites, g.ExternalGames));
    }

    private static List<string> Names(List<IgdbNamedEntity>? entities) =>
        entities?.Select(e => e.Name).OfType<string>().ToList() ?? [];

    /// <summary>
    /// IGDB's row for a game, or <see cref="TimeToBeatDto.None"/> for none, and for a row with no submissions
    /// behind it or no times in it: a zero-count average is not an average.
    /// </summary>
    internal static TimeToBeatDto MapTimeToBeat(IgdbGameTimeToBeat? t)
    {
        if (t is null) return TimeToBeatDto.None;

        var count = t.Count ?? 0;
        if (count <= 0) return TimeToBeatDto.None;
        if (t.Hastily is null && t.Normally is null && t.Completely is null) return TimeToBeatDto.None;

        return new TimeToBeatDto(t.Hastily, t.Normally, t.Completely, count);
    }

    private static List<GameRefDto> MapRelatedGames(List<IgdbRelatedGame>? related) =>
        related?.Select(MapRelatedGame).OfType<GameRefDto>().ToList() ?? [];

    private static GameRefDto? MapRelatedGame(IgdbRelatedGame? r)
    {
        // A related game with no name can be neither rendered nor linked usefully, so it is
        // dropped rather than shown as a blank card.
        if (r is null || string.IsNullOrWhiteSpace(r.Name)) return null;

        var coverUrl = r.Cover?.ImageId is { } coverId
            ? $"{ImageBaseUrl}/t_cover_big/{coverId}.jpg"
            : null;

        return new GameRefDto(r.Id, r.Name, coverUrl);
    }

    /// <summary>
    /// Collapses IGDB's per-platform multiplayer rows into one summary: a capability counts if any
    /// platform offers it, and each ceiling is the most generous on offer. A single summary is what
    /// the page needs; per-platform differences are noise at this altitude.
    /// </summary>
    internal static MultiplayerModesDto? FoldMultiplayerModes(List<IgdbMultiplayerMode>? modes)
    {
        if (modes is null || modes.Count == 0) return null;

        // IGDB uses 0 and 1 to mean "not applicable" as often as a real ceiling, so anything at or
        // below 1 is treated as unknown rather than reported as a one-player maximum.
        static int? BestMax(List<IgdbMultiplayerMode> rows, Func<IgdbMultiplayerMode, int?> select) =>
            rows.Select(select).Where(v => v > 1).DefaultIfEmpty(null).Max();

        return new MultiplayerModesDto(
            modes.Any(m => m.OnlineCoop),
            modes.Any(m => m.OfflineCoop),
            modes.Any(m => m.CampaignCoop),
            modes.Any(m => m.LanCoop),
            modes.Any(m => m.SplitScreen || m.SplitScreenOnline),
            modes.Any(m => m.DropIn),
            BestMax(modes, m => m.OnlineMax),
            BestMax(modes, m => m.OnlineCoopMax),
            BestMax(modes, m => m.OfflineMax),
            BestMax(modes, m => m.OfflineCoopMax));
    }

    /// <summary>
    /// Groups IGDB's one-row-per-combination language table into one entry per language. Elden
    /// Ring returns 29 rows covering roughly a dozen languages, which is unreadable ungrouped.
    /// </summary>
    internal static List<LanguageSupportDto> MapLanguages(List<IgdbLanguageSupport>? supports)
    {
        if (supports is null || supports.Count == 0) return [];

        return supports
            .Where(sup => !string.IsNullOrWhiteSpace(sup.Language?.Name))
            .GroupBy(sup => sup.Language!.Name!)
            .Select(group => new LanguageSupportDto(
                group.Key,
                group
                    .Select(sup => sup.LanguageSupportType?.Name)
                    .OfType<string>()
                    .Distinct()
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToList()))
            .OrderBy(l => l.Language, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The game's ESRB rating as the short code the client shows, or null when IGDB holds none.
    /// </summary>
    internal static string? MapEsrbRating(List<IgdbAgeRating>? ageRatings) => EsrbRatingOf(ageRatings)?.Code;

    /// <summary>
    /// The game's ESRB rating, or null when IGDB holds none: no ESRB row, or none of a category in
    /// <see cref="EsrbRatings"/>.
    /// </summary>
    /// <remarks>
    /// IGDB can hold more than one ESRB row for a game — Monster Train 2 has E10+ and T — and the
    /// strictest is the one that counts, being the one somebody choosing by age needs to know. A
    /// pending rating counts only when there is no other. The browse filter lists a game under this
    /// rating and no other, so a filtered page never carries a badge for a different one.
    /// </remarks>
    internal static EsrbRating? EsrbRatingOf(List<IgdbAgeRating>? ageRatings)
    {
        if (ageRatings is null) return null;

        var categories = ageRatings
            .Where(r => r.Organization == EsrbOrganization)
            .Select(r => r.RatingCategory)
            .ToHashSet();

        return EsrbRatings.LastOrDefault(rating => categories.Contains(rating.Category));
    }

    /// <summary>The ESRB rating a browse filter's key stands for.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// For anything that is not an <see cref="EsrbRatingKeys"/> key. The controller refuses those with a
    /// 400, so one here is a caller that skipped the check, and it is not quietly read as no filter.
    /// </exception>
    internal static EsrbRating EsrbFilter(string key) =>
        EsrbRatings.FirstOrDefault(rating => rating.Key == key)
        ?? throw new ArgumentOutOfRangeException(nameof(key), key, "Not an ESRB rating the browse listing is filtered by.");
}
