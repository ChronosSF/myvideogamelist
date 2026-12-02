using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;

namespace MyVideoGameList.Server.Controllers;

/// <summary>
/// How the signed-in account signs in, for its settings: whether it has a password, which providers are linked,
/// and taking one off (ADR 0113 §5).
/// </summary>
/// <remarks>
/// A password is set through the reset link, which an account with none is sent as any other is: it proves the
/// inbox, where a form here would prove only the session, and a session alone must not be able to give an account
/// the password that deleting it asks for. So there is no endpoint here that sets one.
/// </remarks>
[ApiController]
[Route("api/user/sign-in")]
[Authorize]
public class SignInMethodsController(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIns,
    SignInProviders providers,
    ILogger<SignInMethodsController> logger) : ControllerBase
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<SignInMethodsDto>> Get()
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();

        return Ok(await MethodsAsync(user));
    }

    /// <summary>
    /// Takes a provider off the account. Refused where it is the only way in: no password, and no other provider.
    /// </summary>
    /// <remarks>
    /// Identity changes the security stamp as it removes a link, which would end this session at the next stamp
    /// check, so the session is renewed under the new stamp, as a rename's is (ADR 0027). Other sessions end at
    /// Identity's own check, as a rename's do (ADR 0077 §4).
    /// </remarks>
    [HttpDelete("{provider}")]
    public async Task<ActionResult<SignInMethodsDto>> Unlink(string provider, CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Unauthorized();

        var logins = await users.GetLoginsAsync(user);
        var scheme = providers.ById(provider)?.Scheme ?? provider;
        var login = logins.FirstOrDefault(each => string.Equals(each.LoginProvider, scheme, StringComparison.OrdinalIgnoreCase));
        if (login is null) return NotFound(new AuthMessageDto("Your account is not linked to that."));

        if (!await users.HasPasswordAsync(user) && logins.Count == 1)
        {
            return Conflict(new AuthMessageDto(
                $"{login.ProviderDisplayName ?? login.LoginProvider} is the only way you sign in. Set a password first."));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var result = await users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
        if (!result.Succeeded)
            return Conflict(new AuthMessageDto("Your account changed at the same moment. Please try again."));

        await signIns.RefreshSignInAsync(user);
        logger.LogInformation("Account {UserId} took {Provider} off its sign-in.", user.Id, login.LoginProvider);

        return Ok(await MethodsAsync(user));
    }

    private async Task<SignInMethodsDto> MethodsAsync(ApplicationUser user)
    {
        var linked = (await users.GetLoginsAsync(user)).Select(login => login.LoginProvider).ToHashSet();

        // A link to a provider this deployment no longer offers is still shown, so it can be taken off.
        var offered = providers.On.Select(provider => new LinkedProviderDto(provider.Id, provider.DisplayName, linked.Contains(provider.Scheme)));
        var unoffered = linked
            .Where(scheme => providers.ByScheme(scheme) is null)
            .Select(scheme => new LinkedProviderDto(scheme.ToLowerInvariant(), scheme, true));

        return new SignInMethodsDto(await users.HasPasswordAsync(user), [.. offered, .. unoffered]);
    }
}
