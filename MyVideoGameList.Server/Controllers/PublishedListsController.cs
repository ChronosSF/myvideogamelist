using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.Controllers;

/// <summary>
/// A published custom list, read by anybody by its own public id: what the page at <c>/list/{listId}/{name}</c>
/// renders (ADR 0117).
/// </summary>
/// <remarks>
/// <para>
/// A route of its own, apart from <see cref="CustomListsController"/>, which is the owner's and signed in, and
/// from <see cref="ListsController"/> at <c>api/lists</c>, which is the five statuses. Only the list's id is
/// looked up, never its owner's or a name.
/// </para>
/// <para>
/// Anonymous on purpose, as <see cref="UsersController"/> is: the page renders for a crawler with no cookie, and
/// the answer is the same for every reader, its owner included, which is what lets the page be kept at the edge.
/// A private list, a hidden one, one on a private profile, an id nobody holds and one that cannot be an id are
/// one 404, so this cannot be used to ask whether a list exists (spec §6).
/// </para>
/// </remarks>
[ApiController]
[Route("api/published-lists")]
[AllowAnonymous]
public class PublishedListsController(IPublicProfileService profiles) : ControllerBase
{
    /// <remarks>No length attribute on the id: a 400 for one too long would answer it apart from the 404 every other id that cannot be one gets.</remarks>
    [HttpGet("{listId}")]
    public async Task<ActionResult<PublicCustomListDto>> GetList(string listId, CancellationToken cancellationToken)
    {
        var list = await profiles.GetPublishedListAsync(listId, cancellationToken);
        return list is null ? NotFound() : Ok(list);
    }
}
