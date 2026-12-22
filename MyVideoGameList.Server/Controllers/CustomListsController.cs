using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.Controllers;

/// <summary>
/// The signed-in member's own lists of games: making them, their words, who can see them, and the games on
/// them in an order (ADR 0117).
/// </summary>
/// <remarks>
/// <para>
/// A route of its own, <c>api/custom-lists</c>, because <c>api/lists</c> is the five statuses
/// (<see cref="ListsController"/>), which these are not. A list is named by its public id, the only id that
/// leaves the server; another account's is simply not found, so nothing here says whether an id exists.
/// </para>
/// <para>
/// <c>no-store</c> on everything, like every answer about one person. Published lists are read by anybody
/// by their own id through <see cref="PublishedListsController"/>, and a profile's through
/// <see cref="UsersController"/>, only when all three gates pass.
/// </para>
/// <para>
/// One of the site's own lists is changed only by an admin (spec §13.1): its owner, no longer one, gets a 403
/// from every write here but making it private and deleting it.
/// </para>
/// </remarks>
[ApiController]
[Route("api/custom-lists")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class CustomListsController(
    ICustomListService lists,
    AdminAccounts admins,
    UserManager<ApplicationUser> userManager) : ControllerBase
{
    /// <summary>Every list of the account's, oldest first, with the games on each and the account's cap.</summary>
    [HttpGet]
    public async Task<ActionResult<OwnCustomListsDto>> GetLists(CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        return Ok(await lists.GetListsAsync(userId, CustomListPolicy.CapFor(admins.IsAdmin(userId)), cancellationToken));
    }

    /// <summary>One list with its games, for the editor.</summary>
    [HttpGet("{listId}")]
    public async Task<ActionResult<OwnCustomListDetailDto>> GetList(
        [StringLength(PublicIdPolicy.Length)] string listId, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        var list = await lists.GetListAsync(userId, listId, cancellationToken);
        return list is null ? NotFound() : Ok(list);
    }

    /// <summary>
    /// Makes a private list. Past the account's cap the refusal comes back beside the name, as a tag's does.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<OwnCustomListDto>> Create(
        [FromBody] NewCustomListDto input, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        var result = await lists.CreateAsync(userId, input, CustomListPolicy.CapFor(admins.IsAdmin(userId)), cancellationToken);
        if (result.Problem is { } problem) return Refused(result.Field!, problem);

        return CreatedAtAction(nameof(GetList), new { listId = result.List!.ListId }, result.List);
    }

    /// <summary>Writes the list's name, description, ranking and visibility, all four at once.</summary>
    [HttpPut("{listId}")]
    public async Task<ActionResult<OwnCustomListDto>> Update(
        [StringLength(PublicIdPolicy.Length)] string listId,
        [FromBody] CustomListDetailsDto input,
        CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        var result = await lists.UpdateAsync(userId, listId, input, cancellationToken);
        if (result.Missing) return NotFound();
        if (result.AdminsOnly) return AdminsOnly();
        if (result.Problem is { } problem) return Refused(result.Field!, problem);

        return Ok(result.List);
    }

    /// <summary>Deletes the list and everything on it.</summary>
    [HttpDelete("{listId}")]
    public async Task<IActionResult> Delete(
        [StringLength(PublicIdPolicy.Length)] string listId, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        return await lists.DeleteAsync(userId, listId, cancellationToken) ? NoContent() : NotFound();
    }

    /// <summary>
    /// Puts a game on the list. <c>PUT</c> because it is idempotent: doing it twice changes nothing, and
    /// answers with the moment and the place the game already has.
    /// </summary>
    [HttpPut("{listId}/games/{gameId:int}")]
    public async Task<ActionResult<CustomListItemAddedDto>> AddGame(
        [StringLength(PublicIdPolicy.Length)] string listId,
        [Range(1, int.MaxValue)] int gameId,
        CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        var result = await lists.AddGameAsync(userId, listId, gameId, cancellationToken);
        if (result.Missing) return NotFound();
        if (result.AdminsOnly) return AdminsOnly();
        if (result.Problem is { } problem) return Refused("gameId", problem);

        return Ok(result.Item);
    }

    [HttpDelete("{listId}/games/{gameId:int}")]
    public async Task<IActionResult> RemoveGame(
        [StringLength(PublicIdPolicy.Length)] string listId,
        [Range(1, int.MaxValue)] int gameId,
        CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        return Answer(await lists.RemoveGameAsync(userId, listId, gameId, cancellationToken));
    }

    /// <summary>Writes the note beside a game on the list; an empty one clears it.</summary>
    [HttpPut("{listId}/games/{gameId:int}/note")]
    public async Task<IActionResult> SetNote(
        [StringLength(PublicIdPolicy.Length)] string listId,
        [Range(1, int.MaxValue)] int gameId,
        [FromBody] CustomListNoteDto input,
        CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        return Answer(await lists.SetNoteAsync(userId, listId, gameId, input.Note, cancellationToken));
    }

    /// <summary>
    /// Puts some of the list's games where the owner arranged them: the backlog's and the showcase's write,
    /// on the third table that has a hand order (ADR 0054, 0064).
    /// </summary>
    [HttpPatch("{listId}/positions")]
    [RequestSizeLimit(HandOrder.MaxRequestBytes)]
    public async Task<IActionResult> SetPositions(
        [StringLength(PublicIdPolicy.Length)] string listId,
        [FromBody] SetPositionsDto input,
        CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        return Answer(await lists.SetPositionsAsync(userId, listId, input.Positions, cancellationToken));
    }

    private IActionResult Answer(CustomListItemWrite write) => write switch
    {
        CustomListItemWrite.Done => NoContent(),
        CustomListItemWrite.AdminsOnly => AdminsOnly(),
        _ => NotFound(),
    };

    /// <summary>
    /// The refusal of a write to one of the site's own lists by an owner who is not an admin (spec §13.1). A 403
    /// as the admin policy's own refusal is, and not the 404 another account's list gets: they own it, read it
    /// here and can still withdraw it. With a sentence, which the policy's has not, for the editor to show.
    /// </summary>
    private ObjectResult AdminsOnly() => Problem(
        statusCode: StatusCodes.Status403Forbidden,
        title: "Only an admin can change this list.",
        detail: "This is one of the site’s own lists, so only an admin can change it. You can still make it private or delete it.");

    /// <summary>A refusal the service decided, in the shape every other 400 here takes.</summary>
    private ActionResult Refused(string field, string problem)
    {
        ModelState.AddModelError(field, problem);
        return ValidationProblem(ModelState);
    }
}
