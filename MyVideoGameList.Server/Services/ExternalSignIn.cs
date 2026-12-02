using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;

namespace MyVideoGameList.Server.Services;

/// <summary>Where a sign-in through a provider stands, once its answer and the accounts have been read.</summary>
public enum ExternalStep
{
    /// <summary>An account is linked to this provider's account: it is signed in.</summary>
    SignIn,

    /// <summary>
    /// No account is linked, and the provider proves control of the address of a confirmed account that has
    /// no link to it yet: it is linked, and signed in.
    /// </summary>
    Link,

    /// <summary>No account holds the address: a new one, once its owner has chosen a name.</summary>
    ChooseName,

    /// <summary>
    /// A confirmed account with a password holds the address, which the provider vouches for without proving
    /// control of it now: its password links it.
    /// </summary>
    Password,

    /// <summary>
    /// An account holds the address and has never confirmed it. Nothing is linked to it and nothing about it
    /// changes; a reset, which proves the inbox, is how its owner claims it.
    /// </summary>
    Unconfirmed,

    /// <summary>
    /// A confirmed account with no password holds the address, which the provider vouches for without proving
    /// control of it now. It signs in with another provider, which is how its owner gets in.
    /// </summary>
    OtherMethod,

    /// <summary>The account that holds the address is linked to a different account of this same provider.</summary>
    LinkedElsewhere,

    /// <summary>The provider gave no address it vouches for, and no account is linked: nothing to sign in to.</summary>
    NoAddress,
}

/// <summary>What is known of an account a provider's answer might belong to.</summary>
/// <param name="Confirmed">Whether its address is confirmed.</param>
/// <param name="HasPassword">Whether it has a password.</param>
/// <param name="HasThisProvider">Whether it is linked to an account of the provider that answered.</param>
/// <param name="OtherProviders">The other providers it is linked to, by name.</param>
public sealed record AccountFacts(bool Confirmed, bool HasPassword, bool HasThisProvider, IReadOnlyList<string> OtherProviders);

/// <summary>
/// What a provider's answer may do, decided once, over what the answer proves and what the accounts are, and
/// over nothing else (ADR 0113 §2 and §3).
/// </summary>
public static class ExternalSignInRules
{
    /// <param name="vouched">The provider says the address is verified (<see cref="SignInClaims.Vouched"/>).</param>
    /// <param name="authoritative">
    /// The provider is the address's mail provider, so it proves control of it now (<see cref="SignInClaims.Authoritative"/>).
    /// </param>
    /// <param name="byLogin">The account linked to the provider's account, if any.</param>
    /// <param name="byAddress">The account holding the provider's address, if any and if asked for.</param>
    public static ExternalStep Decide(bool vouched, bool authoritative, AccountFacts? byLogin, AccountFacts? byAddress)
    {
        // A link is the provider's own id for the person, which outlives any address. It signs in whatever the
        // provider says of the address today. Every account a provider was linked to was confirmed when it was,
        // so an unconfirmed one here is a database somebody edited by hand, and gets no session.
        if (byLogin is not null) return byLogin.Confirmed ? ExternalStep.SignIn : ExternalStep.Unconfirmed;

        // An address the provider does not vouch for is not used for anything: not to find an account, and not
        // to make one, since an account made through a provider is confirmed by it and sends no email of its own.
        if (!vouched) return ExternalStep.NoAddress;

        if (byAddress is null) return ExternalStep.ChooseName;

        // Somebody registered the address and never confirmed it, which anybody can do with anybody's address.
        // Linking it, or confirming it, would hand whoever chose its password a share of the owner's account.
        if (!byAddress.Confirmed) return ExternalStep.Unconfirmed;

        if (byAddress.HasThisProvider) return ExternalStep.LinkedElsewhere;

        // Proof of the inbox now is what a reset link gives, and a reset link already lets its holder in.
        if (authoritative) return ExternalStep.Link;

        // A provider that verified the address once may be speaking for somebody who no longer holds it.
        return byAddress.HasPassword ? ExternalStep.Password : ExternalStep.OtherMethod;
    }

    /// <summary>The step's name on the wire, which the page draws itself by.</summary>
    public static string Name(ExternalStep step) => JsonNamingPolicy.KebabCaseLower.ConvertName(step.ToString());
}

/// <summary>A provider's answer, as this browser holds it until the reader's last step.</summary>
/// <param name="Provider">The provider that answered.</param>
/// <param name="Key">The provider's id for the person's account with it: Google's <c>sub</c>.</param>
/// <param name="Address">The address it gave, whether or not it vouches for it.</param>
/// <param name="Vouched">Whether it vouches for the address.</param>
/// <param name="Authoritative">Whether it proves control of the address now.</param>
/// <param name="ReturnUrl">The local address the reader set out from.</param>
/// <param name="Remember">Whether the session should outlive the browser, as the dialog's box said.</param>
public sealed record ExternalAnswer(
    SignInProvider Provider,
    string Key,
    string? Address,
    bool Vouched,
    bool Authoritative,
    string ReturnUrl,
    bool Remember)
{
    public UserLoginInfo Login => new(Provider.Scheme, Key, Provider.DisplayName);

    /// <summary>The address, where the provider vouches for it, and null where it does not.</summary>
    public string? VouchedAddress => Vouched ? Address : null;
}

/// <summary>
/// What a provider's answer led to: the step, the account it found, what is known of the accounts, and where
/// the reader set out from.
/// </summary>
public sealed record ExternalResolution(ExternalStep Step, ApplicationUser? Account, AccountFacts? Facts);

/// <summary>
/// Signing in through a provider: reading its answer back, finding the account it belongs to, and each of the
/// ways that can end (ADR 0113).
/// </summary>
/// <remarks>
/// <para>
/// <b>Every step reads the answer and the accounts again</b> and decides again, through
/// <see cref="ExternalSignInRules"/>. Nothing the page sends says which step it is on: a name chosen for an
/// address that an account has claimed since makes no second account, and a password typed for an account that
/// has since been linked links nothing twice.
/// </para>
/// <para>
/// <b>No log line holds an address</b>, nor a provider's key. A line says which provider, which step, and which
/// account by its id.
/// </para>
/// <para>
/// <b>The lockout guards the password and nothing else.</b> A provider's sign-in guesses no password, so a
/// locked account still signs in through a provider linked to it, and the failures stand. Only the step that
/// takes a password, <see cref="LinkWithPasswordAsync"/>, counts and answers as the sign-in does (ADR 0033 §1).
/// </para>
/// </remarks>
public sealed class ExternalSignIn(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIns,
    IUserNameClaimService claims,
    SignInProviders providers,
    ILogger<ExternalSignIn> logger)
{
    /// <summary>Where the provider's handler sends the browser once it has the answer.</summary>
    public const string DonePath = "/api/auth/external/done";

    private const string ReturnItem = ".mvgl.return";
    private const string RememberItem = ".mvgl.remember";

    /// <summary>The properties a challenge carries to the provider and back: where to, and how long to stay.</summary>
    public AuthenticationProperties Challenge(SignInProvider provider, string returnUrl, bool remember)
    {
        var properties = signIns.ConfigureExternalAuthenticationProperties(provider.Scheme, DonePath);
        properties.Items[ReturnItem] = returnUrl;
        properties.Items[RememberItem] = remember ? "1" : "0";
        return properties;
    }

    /// <summary>The provider's answer this browser holds, or null when it holds none or holds a stale one.</summary>
    public async Task<ExternalAnswer?> AnswerAsync()
    {
        var info = await signIns.GetExternalLoginInfoAsync();
        if (info is null || providers.ByScheme(info.LoginProvider) is not { } provider) return null;

        string? Item(string key) =>
            info.AuthenticationProperties?.Items.TryGetValue(key, out var value) == true ? value : null;

        return new ExternalAnswer(
            provider,
            info.ProviderKey,
            info.Principal.FindFirstValue(ClaimTypes.Email),
            SignInClaims.Says(info.Principal, SignInClaims.Vouched),
            SignInClaims.Says(info.Principal, SignInClaims.Authoritative),
            LocalReturn.Of(Item(ReturnItem)),
            Item(RememberItem) == "1");
    }

    /// <summary>Reads the accounts the answer might belong to, and decides.</summary>
    public async Task<ExternalResolution> ResolveAsync(ExternalAnswer answer)
    {
        var linked = await users.FindByLoginAsync(answer.Provider.Scheme, answer.Key);
        if (linked is not null)
        {
            var facts = await FactsAsync(linked, answer.Provider);
            return new(ExternalSignInRules.Decide(answer.Vouched, answer.Authoritative, facts, null), linked, facts);
        }

        var byAddress = answer.VouchedAddress is { } address ? await users.FindByEmailAsync(address) : null;
        var addressFacts = byAddress is null ? null : await FactsAsync(byAddress, answer.Provider);
        return new(
            ExternalSignInRules.Decide(answer.Vouched, answer.Authoritative, null, addressFacts),
            byAddress,
            addressFacts);
    }

    /// <summary>
    /// What the provider's callback leads to, as the browser comes back from it: a session, for an account
    /// linked or linked now, or the step the page asks the reader about.
    /// </summary>
    /// <returns>The local address to send the browser to.</returns>
    public async Task<string> CompleteAsync()
    {
        if (await AnswerAsync() is not { } answer) return ExternalSignInPage.Failed(ExternalSignInFailure.Expired);

        var resolution = await ResolveAsync(answer);
        switch (resolution.Step)
        {
            case ExternalStep.SignIn:
                await FinishAsync(answer, resolution.Account!, "signed in");
                return answer.ReturnUrl;

            case ExternalStep.Link:
                if (!(await users.AddLoginAsync(resolution.Account!, answer.Login)).Succeeded)
                {
                    // Another tab linked it, or a reset changed the account, between the read and the write: the
                    // answer is decided again, as the two steps the reader answers decide it. Linked to this same
                    // account now, the sign-in finishes; anything else is the page's to ask about.
                    var now = await ResolveAsync(answer);
                    if (now.Step != ExternalStep.SignIn || now.Account!.Id != resolution.Account!.Id)
                        return ExternalSignInPage.Path;
                }

                await FinishAsync(answer, resolution.Account!, "linked by its address, and signed in");
                return answer.ReturnUrl;

            default:
                logger.LogInformation(
                    "A {Provider} sign-in needs the reader before it can finish: {Step}.",
                    answer.Provider.DisplayName, ExternalSignInRules.Name(resolution.Step));
                return ExternalSignInPage.Path;
        }
    }

    /// <summary>
    /// Makes the account a provider's answer leads to, under the name its owner chose, linked to the provider,
    /// its address confirmed by it, and signs it in.
    /// </summary>
    /// <returns>
    /// The account, or the step the answer leads to now where that is not a new account, or Identity's refusal of
    /// the name.
    /// </returns>
    public async Task<(ApplicationUser? Account, ExternalStep Step, IdentityResult? Refusal)> CreateAccountAsync(
        ExternalAnswer answer, string userName)
    {
        var resolution = await ResolveAsync(answer);

        // Signed in already, from another tab or a second press: nothing to make.
        if (resolution.Step == ExternalStep.SignIn)
        {
            await FinishAsync(answer, resolution.Account!, "signed in");
            return (resolution.Account, resolution.Step, null);
        }

        if (resolution.Step != ExternalStep.ChooseName) return (null, resolution.Step, null);

        // Private, as every new account is (ADR 0025), and confirmed: the provider vouched for the address, and
        // nothing is sent to it, so there is no link to wait for (ADR 0113 §3).
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = answer.VouchedAddress,
            EmailConfirmed = true,
            ProfileVisibility = ProfileVisibility.Private,
        };

        var result = await claims.RegisterWithLoginAsync(user, answer.Login);
        if (!result.Succeeded)
        {
            // Another tab may have made the account, or the address been claimed, between the read and the write:
            // the answer is decided again. Signed in by the other tab's account, which is the provider's account's
            // own; somewhere else now, for the page to redraw; and only a refusal with the step unchanged is about
            // the name.
            var now = await ResolveAsync(answer);
            if (now.Step == ExternalStep.SignIn)
            {
                await FinishAsync(answer, now.Account!, "signed in");
                return (now.Account, now.Step, null);
            }

            return now.Step == ExternalStep.ChooseName ? (null, now.Step, result) : (null, now.Step, null);
        }

        await FinishAsync(answer, user, "made a new account, and signed in");
        return (user, ExternalStep.SignIn, null);
    }

    /// <summary>
    /// Links the provider to the account its address belongs to, on that account's password, and signs it in.
    /// </summary>
    /// <remarks>
    /// The password is checked as the sign-in checks one: a locked account is refused as a wrong password is,
    /// and a wrong password counts towards the lockout (ADR 0033 §1, ADR 0095 §1).
    /// </remarks>
    /// <returns>The account, or null and the step, where the password was wrong or the answer leads elsewhere now.</returns>
    public async Task<(ApplicationUser? Account, ExternalStep Step, bool WrongPassword)> LinkWithPasswordAsync(
        ExternalAnswer answer, string password)
    {
        var resolution = await ResolveAsync(answer);

        if (resolution.Step == ExternalStep.SignIn)
        {
            await FinishAsync(answer, resolution.Account!, "signed in");
            return (resolution.Account, resolution.Step, false);
        }

        if (resolution.Step != ExternalStep.Password) return (null, resolution.Step, false);

        var account = resolution.Account!;
        if (await users.IsLockedOutAsync(account)) return (null, resolution.Step, true);

        if (!await users.CheckPasswordAsync(account, password))
        {
            await users.AccessFailedAsync(account);
            return (null, resolution.Step, true);
        }

        await users.ResetAccessFailedCountAsync(account);

        if (!(await users.AddLoginAsync(account, answer.Login)).Succeeded)
        {
            // Another tab linked it between the read and the write. Only to this account, whose password was just
            // typed, does this request finish; linked anywhere else, the page is told where things stand now, and
            // signing in there is that answer's own, not this password's.
            var now = await ResolveAsync(answer);
            if (now.Step != ExternalStep.SignIn || now.Account!.Id != account.Id)
                return (null, now.Step == ExternalStep.SignIn ? ExternalStep.LinkedElsewhere : now.Step, false);
        }

        await FinishAsync(answer, account, "linked by its password, and signed in");
        return (account, ExternalStep.SignIn, false);
    }

    /// <summary>Forgets the provider's answer this browser holds.</summary>
    public Task ForgetAsync() => signIns.Context.SignOutAsync(IdentityConstants.ExternalScheme);

    /// <summary>
    /// The session, as the reader asked for it, and the provider's answer forgotten: it has done its work, and a
    /// cookie holding somebody's address should not outlive that.
    /// </summary>
    private async Task FinishAsync(ExternalAnswer answer, ApplicationUser account, string what)
    {
        await signIns.SignInAsync(account, answer.Remember, answer.Provider.Scheme);
        await ForgetAsync();
        logger.LogInformation(
            "A {Provider} sign-in {What}: account {UserId}.", answer.Provider.DisplayName, what, account.Id);
    }

    private async Task<AccountFacts> FactsAsync(ApplicationUser account, SignInProvider provider)
    {
        var logins = await users.GetLoginsAsync(account);
        return new AccountFacts(
            await users.IsEmailConfirmedAsync(account),
            await users.HasPasswordAsync(account),
            logins.Any(login => login.LoginProvider == provider.Scheme),
            logins
                .Where(login => login.LoginProvider != provider.Scheme)
                .Select(login => providers.ByScheme(login.LoginProvider)?.DisplayName ?? login.ProviderDisplayName ?? login.LoginProvider)
                .Distinct()
                .ToList());
    }
}

/// <summary>
/// The local address a reader is sent back to once a sign-in through a provider finishes, from whatever the
/// page asked for: a path on this site, or the home page. Never another host, never the API, and never the page
/// that finishes the sign-in itself.
/// </summary>
/// <remarks>
/// Stricter than the framework's <c>IsLocalUrl</c>, which also allows <c>~/</c>. A backslash anywhere is
/// refused, because a browser reads <c>/\evil.example</c> as <c>//evil.example</c>, another host.
/// </remarks>
public static class LocalReturn
{
    public const string Home = "/";

    private const int MaxLength = 2048;

    public static string Of(string? wanted) =>
        wanted is { Length: > 0 and <= MaxLength }
        && wanted[0] == '/'
        && (wanted.Length == 1 || wanted[1] != '/')
        && !wanted.Contains('\\')
        && !wanted.Any(char.IsControl)
        && !IsUnder(wanted, "/api")
        && !IsUnder(wanted, ExternalSignInPage.Path)
            ? wanted
            : Home;

    /// <summary>The path itself, or anything beneath it, by whatever follows it: a slash, a query or a fragment.</summary>
    private static bool IsUnder(string wanted, string path) =>
        wanted.StartsWith(path, StringComparison.OrdinalIgnoreCase)
        && (wanted.Length == path.Length || wanted[path.Length] is '/' or '?' or '#' or '.');
}
