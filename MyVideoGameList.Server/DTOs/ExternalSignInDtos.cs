using System.ComponentModel.DataAnnotations;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.DTOs;

/// <summary>A provider this deployment offers, as the sign-in and sign-up dialogs draw its button (ADR 0113).</summary>
/// <param name="Id">The provider's id in the API's addresses: <c>/api/auth/external/{id}</c>.</param>
/// <param name="Name">What a person knows it by.</param>
public record SignInProviderDto(string Id, string Name);

/// <summary>
/// A sign-in through a provider that needs the reader before it can finish, as <c>/continue-sign-in</c> draws it.
/// </summary>
/// <remarks>
/// Read from the provider's answer this browser holds, and from the accounts as they are now: never stored, so
/// a reload shows what is true at the reload. The address is the provider's, shown to the browser the provider
/// gave it to, so that its owner can see which account is meant.
/// </remarks>
/// <param name="Provider">The provider's id.</param>
/// <param name="ProviderName">What a person knows it by.</param>
/// <param name="Email">The address the provider gave, or null where it gave none it vouches for.</param>
/// <param name="Step">What the reader is asked: see <c>ExternalStep</c>, in kebab case.</param>
/// <param name="OtherProviders">
/// For <c>other-method</c>, the providers the account holding the address signs in with.
/// </param>
public record ExternalPendingDto(
    string Provider,
    string ProviderName,
    string? Email,
    string Step,
    IReadOnlyList<string> OtherProviders);

/// <summary>The name a new account made through a provider claims (ADR 0027: chosen, never derived).</summary>
public record ExternalAccountDto([Required][UserName] string UserName);

/// <summary>The password of the account a provider's address belongs to, typed to link the provider to it.</summary>
public record ExternalLinkDto([Required] string Password);

/// <summary>
/// A sign-in through a provider that finished: the account, and the local address the reader set out from.
/// </summary>
public record ExternalSignedInDto(UserProfileDto Profile, string ReturnUrl);

/// <summary>
/// Why a step was refused: a sentence, and the step the reader is at now, which the page redraws itself for.
/// </summary>
public record ExternalRefusedDto(string Message, string Step);

/// <summary>How the signed-in account signs in: whether it has a password, and the providers linked to it.</summary>
public record SignInMethodsDto(bool HasPassword, IReadOnlyList<LinkedProviderDto> Providers);

/// <summary>A provider this deployment offers, and whether the account is linked to it.</summary>
public record LinkedProviderDto(string Id, string Name, bool Linked);
