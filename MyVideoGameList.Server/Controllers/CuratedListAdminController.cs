using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.Controllers;

/// <summary>
/// The admin page's curated lists card: the site's own lists there are, and one pasted block made into another
/// (<c>specs/custom-lists.md</c> §13.2, ADR 0118).
/// </summary>
/// <remarks>
/// Behind <see cref="AdminPolicy"/> from the class and <c>no-store</c>, as every admin controller is. The one
/// thing here that sets <see cref="CustomList.IsCurated"/>. The list is the admin's own row, so this keeps
/// ADR 0042's rule: no other member's is touched. Everything after the making, publishing included, is
/// <see cref="CustomListsController"/>'s, as for any list, and hiding one, whoever's account it sits under, is
/// <see cref="ModerationAdminController"/>'s.
/// </remarks>
[ApiController]
[Route("api/admin/curated-lists")]
[Authorize(Policy = AdminPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class CuratedListAdminController(
    ICustomListService lists,
    AdminAccounts admins,
    UserManager<ApplicationUser> userManager) : ControllerBase
{
    /// <summary>Every curated list, under whichever account, the newest made first.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CuratedListDto>>> List(CancellationToken cancellationToken) =>
        Ok(await lists.GetCuratedAsync(cancellationToken));

    /// <summary>
    /// Makes the list, private, or answers 400 with every problem in the block under <c>block</c>, each
    /// naming its line, and makes nothing.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<OwnCustomListDto>> Create(
        [FromBody] CuratedListInputDto input, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        var result = await lists.CreateCuratedAsync(
            userId, input.Block, CustomListPolicy.CapFor(admins.IsAdmin(userId)), cancellationToken);

        if (result.List is { } list)
        {
            return CreatedAtAction(
                nameof(CustomListsController.GetList), "CustomLists", new { listId = list.ListId }, list);
        }

        // Not through this action's ModelState, which stops taking errors at two hundred, fewer than a block
        // can have.
        var problem = ProblemDetailsFactory.CreateValidationProblemDetails(
            HttpContext, new ModelStateDictionary(), StatusCodes.Status400BadRequest);
        problem.Errors["block"] = [.. result.Problems];
        return BadRequest(problem);
    }
}
