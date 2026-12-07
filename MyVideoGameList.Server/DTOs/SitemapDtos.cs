namespace MyVideoGameList.Server.DTOs;

/// <summary>
/// How much the sitemap has to list, so the index in front of it knows how many files to name.
/// </summary>
/// <remarks>
/// <see cref="PageSize"/> travels with the counts rather than being a constant the front end keeps
/// in step: the number of files is <c>ceil(count / pageSize)</c>, and that sum is only right when
/// both halves come from the same place.
/// </remarks>
/// <param name="Lists">The published lists that hold a game (ADR 0117), counted as the profiles are.</param>
public record SitemapSummaryDto(int Games, int Profiles, int PageSize, int Lists);

/// <summary>
/// One public profile the sitemap lists: the two halves of its address, <c>/u/{publicId}/{userName}</c>
/// (ADR 0096).
/// </summary>
/// <param name="UserName">
/// As its owner capitalised it, which is what the profile page builds its canonical address from, so
/// the sitemap and the page write the same string.
/// </param>
public record SitemapProfileDto(string PublicId, string UserName);

/// <summary>
/// One published list the sitemap lists: its owner's two halves of the profile's address, and its own id
/// and name, which the page builds its address from (<c>/u/{publicId}/{userName}/lists/{listId}/{name}</c>).
/// </summary>
/// <param name="Name">As its owner wrote it. The front end makes the address's last segment of it, as the page does.</param>
public record SitemapListDto(string PublicId, string UserName, string ListId, string Name);
