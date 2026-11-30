using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using MyVideoGameList.Server.DTOs;

namespace MyVideoGameList.Server.Errors;

/// <summary>
/// Identity's refusal of a new account or a new password, as the validation problem every other refusal
/// of a form's input already is: each of Identity's sentences, beside the field it is about.
/// </summary>
/// <remarks>
/// <para>
/// Through <c>ValidationProblem</c>, so through MVC's problem details factory, and so with the request's
/// <c>traceId</c> (ADR 0034 §5, ADR 0059). Hand-built, as <c>{ errors: [...] }</c>, it was one of the two
/// refusals of a sign-up, with Cloudflare's, that a report could not be matched to a log line by.
/// </para>
/// <para>
/// Keyed by field, the shape <c>[ApiController]</c>'s own validation gives the same form, so a sign-up
/// refused for a reserved name by the <c>[UserName]</c> attribute and one refused for a taken name by
/// Identity read alike. Identity's sentences are kept as they are: they are written for the person
/// choosing the name or the password.
/// </para>
/// </remarks>
public static class IdentityRefusals
{
    /// <summary>
    /// Adds each of <paramref name="errors"/> to <paramref name="modelState"/>, under the field it is
    /// about, in the order Identity gave them.
    /// </summary>
    public static void AddTo(ModelStateDictionary modelState, IEnumerable<IdentityError> errors)
    {
        foreach (var error in errors)
        {
            modelState.AddModelError(FieldOf(error), error.Description);
        }
    }

    /// <summary>
    /// The form's field an error of Identity's is about: the name, the address or the password, by its code,
    /// which <see cref="IdentityErrorDescriber"/> names after its own methods. Anything else, such as a
    /// <c>ConcurrencyFailure</c>, is about the form as a whole, the empty key.
    /// </summary>
    /// <remarks>
    /// The fields are <see cref="RegisterDto"/>'s. A reset's one field, <see cref="ResetPasswordDto.Password"/>,
    /// has the same name, so a refused new password is keyed as a refused first one.
    /// </remarks>
    internal static string FieldOf(IdentityError error) => error.Code switch
    {
        nameof(IdentityErrorDescriber.DuplicateUserName) or nameof(IdentityErrorDescriber.InvalidUserName)
            => nameof(RegisterDto.UserName),
        nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.InvalidEmail)
            => nameof(RegisterDto.Email),
        // PasswordTooShort, PasswordRequiresDigit and the rest of the rules Program.cs configures.
        _ when error.Code.StartsWith("Password", StringComparison.Ordinal) => nameof(RegisterDto.Password),
        _ => string.Empty,
    };
}
