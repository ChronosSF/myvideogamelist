using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Errors;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.Controllers;

/// <summary>
/// Signing in with a provider: which ones are offered, the start of a sign-in, its end, and the two steps that
/// need the reader in between, a name for a new account and a password to link an existing one. See ADR 0113.
/// </summary>
/// <remarks>
/// <para>
/// <b>The start and the end are <c>GET</c>s</b>, because a browser reaches both by navigating: to the provider,
/// and back from it by a redirect. Neither is under the write guard (ADR 0033 §3), and neither needs to be. A page
/// elsewhere that sends somebody's browser to the start can only begin that person's own sign-in with their own
/// provider account. The callback is bound to the browser that began it by the framework's correlation cookie and
/// state, so no other browser's answer can be finished here. What the end does on its own is sign in the account
/// the provider's account is already linked to, or link one whose address the provider proves control of: either
/// way, the person the provider vouches for, to their own account.
/// </para>
/// <para>
/// <b>Every decision the reader makes is a <c>POST</c> from the page</b>, under the write guard: the name, and the
/// password. The password's is rate-limited as the sign-in is, and counts towards the lockout; so is the name's,
/// as registration's is. The start and the end are not limited, for the reason the write guard runs before the
/// limiter: a page anywhere can send a browser to a <c>GET</c>, and each one would spend that visitor's budget.
/// </para>
/// <para>
/// The three actions that answer with a redirect or nothing still declare <see cref="AuthMessageDto"/>, as
/// <c>ConfirmEmail</c> does, so that nothing else can be added to an anonymous answer unseen (<c>TagPrivacyTests</c>).
/// </para>
/// <para>
/// <b>No Turnstile.</b> It is on sign-up because sign-up mails an address a stranger typed (ADR 0092 §1). A sign-up
/// through a provider mails nothing: its address is the provider's, confirmed by it, and the account is made
/// without an email. Each one also costs a provider's account, behind that provider's own checks.
/// </para>
/// </remarks>
[ApiController]
[Route("api/auth")]
public class ExternalSignInController(
    SignInProviders providers,
    ExternalSignIn external,
    AdminAccounts admins) : ControllerBase
{
    /// <summary>
    /// The providers this deployment offers, which the dialogs draw a button for. None where no keys are set.
    /// </summary>
    /// <remarks>
    /// From here rather than built into the page, as Turnstile's site key is (ADR 0092 §4), because one build serves
    /// every environment and each environment's keys are its own.
    /// </remarks>
    [HttpGet("providers")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<IReadOnlyList<SignInProviderDto>> Providers() =>
        Ok(providers.On.Select(provider => new SignInProviderDto(provider.Id, provider.DisplayName)).ToList());

    /// <summary>
    /// Sends the browser to the provider to sign in, and remembers where to bring it back to.
    /// </summary>
    /// <param name="provider">The provider's id, as <see cref="Providers"/> lists it.</param>
    /// <param name="returnUrl">A path on this site; anything else is the home page (<see cref="LocalReturn"/>).</param>
    /// <param name="remember">Whether the session should outlive the browser, as the sign-in dialog's box says.</param>
    [HttpGet("external/{provider}")]
    // A fresh state and a correlation cookie each time: nothing between here and the browser may keep one.
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<AuthMessageDto> Start(string provider, [FromQuery] string? returnUrl, [FromQuery] bool remember = false)
    {
        // A navigation, so a page rather than a JSON 404: the button of a provider switched off since the dialog
        // was drawn, or an address typed by hand.
        if (providers.ById(provider) is not { } offered)
            return LocalRedirect(ExternalSignInPage.Failed(ExternalSignInFailure.NotOffered));

        return Challenge(external.Challenge(offered, LocalReturn.Of(returnUrl), remember), offered.Scheme);
    }

    /// <summary>
    /// Where the provider's handler sends the browser with the provider's answer: signed in, where the answer
    /// leads straight to an account, and otherwise to the page that asks the reader the next step.
    /// </summary>
    [HttpGet("external/done")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<AuthMessageDto>> Done() => LocalRedirect(await external.CompleteAsync());

    /// <summary>
    /// What the page that finishes a sign-in asks the reader: the provider, the address it gave, and the step. A
    /// 204 when this browser holds no answer, or one too old.
    /// </summary>
    [HttpGet("external/pending")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ExternalPendingDto>> Pending()
    {
        if (await external.AnswerAsync() is not { } answer) return NoContent();

        var resolution = await external.ResolveAsync(answer);
        return Ok(new ExternalPendingDto(
            answer.Provider.Id,
            answer.Provider.DisplayName,
            answer.VouchedAddress,
            ExternalSignInRules.Name(resolution.Step),
            resolution.Step == ExternalStep.OtherMethod ? resolution.Facts!.OtherProviders : []));
    }

    /// <summary>
    /// Makes the account a provider's answer leads to, under the name its owner chose, and signs it in.
    /// </summary>
    /// <remarks>
    /// The name is claimed through <see cref="IUserNameClaimService"/>, as registration's is, and refused in the
    /// same words. The answer is read and decided again first, so a name chosen for an address that an account
    /// claimed meanwhile makes nothing, and says what the reader is asked now.
    /// </remarks>
    [HttpPost("external/account")]
    [EnableRateLimiting(RateLimiting.AuthWrites)]
    public async Task<ActionResult<ExternalSignedInDto>> CreateAccount(
        [FromBody] ExternalAccountDto dto, CancellationToken cancellationToken)
    {
        if (await external.AnswerAsync() is not { } answer) return Expired();

        // The only step the reader's leaving cancels: nothing is written before it.
        cancellationToken.ThrowIfCancellationRequested();

        var (account, step, refusal) = await external.CreateAccountAsync(answer, dto.UserName);
        if (refusal is not null)
        {
            IdentityRefusals.AddTo(ModelState, refusal.Errors);
            return ValidationProblem(ModelState);
        }

        return account is null ? Moved(step) : Ok(new ExternalSignedInDto(Profile(account), answer.ReturnUrl));
    }

    /// <summary>
    /// Links the provider to the account its address belongs to, on that account's password, and signs it in.
    /// </summary>
    /// <remarks>
    /// A wrong password and a locked account are one answer, as at sign-in, and the first counts towards the
    /// lockout. Rate-limited with the sign-in, since this guesses a password as the sign-in does.
    /// </remarks>
    [HttpPost("external/link")]
    [EnableRateLimiting(RateLimiting.AuthWrites)]
    public async Task<ActionResult<ExternalSignedInDto>> Link(
        [FromBody] ExternalLinkDto dto, CancellationToken cancellationToken)
    {
        if (await external.AnswerAsync() is not { } answer) return Expired();

        cancellationToken.ThrowIfCancellationRequested();

        var (account, step, wrongPassword) = await external.LinkWithPasswordAsync(answer, dto.Password);
        if (wrongPassword) return Unauthorized(new AuthMessageDto("That password is not this account's."));

        return account is null ? Moved(step) : Ok(new ExternalSignedInDto(Profile(account), answer.ReturnUrl));
    }

    /// <summary>Forgets the provider's answer this browser holds: the page's "Cancel".</summary>
    [HttpDelete("external/pending")]
    public async Task<ActionResult<AuthMessageDto>> Forget()
    {
        await external.ForgetAsync();
        return NoContent();
    }

    /// <summary>The answer is gone: too old, or forgotten in another tab. The page offers to start again.</summary>
    private ConflictObjectResult Expired() => Conflict(new ExternalRefusedDto(
        "That took too long, so we no longer have your sign-in. Please start again.",
        ExpiredStep));

    /// <summary>The answer leads somewhere else now than the step the page was on: the page redraws itself.</summary>
    private ConflictObjectResult Moved(ExternalStep step) => Conflict(new ExternalRefusedDto(
        "Something changed while you were here. Here is where things stand now.",
        ExternalSignInRules.Name(step)));

    private UserProfileDto Profile(ApplicationUser user) => UserProfileDto.For(user, admins.IsAdmin(user.Id));

    /// <summary>The one step the page knows that is not an <see cref="ExternalStep"/>: there is no answer to decide.</summary>
    internal const string ExpiredStep = "expired";
}
