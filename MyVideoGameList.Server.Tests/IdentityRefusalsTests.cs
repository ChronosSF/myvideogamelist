using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using MyVideoGameList.Server.Errors;

namespace MyVideoGameList.Server.Tests;

/// <summary>
/// Identity's refusal of a sign-up or a new password, beside the field each sentence is about (#273).
/// </summary>
public class IdentityRefusalsTests
{
    private static readonly IdentityErrorDescriber Describer = new();

    [Fact]
    public void FieldOf_EachKindOfRefusalASignUpCanMeet_IsTheFormsFieldForIt()
    {
        // The codes are the describer's own, so a rename in Identity fails here rather than in a page.
        Assert.Equal("UserName", IdentityRefusals.FieldOf(Describer.DuplicateUserName("alex")));
        Assert.Equal("UserName", IdentityRefusals.FieldOf(Describer.InvalidUserName("a lex")));
        Assert.Equal("Email", IdentityRefusals.FieldOf(Describer.DuplicateEmail("alex@test.local")));
        Assert.Equal("Email", IdentityRefusals.FieldOf(Describer.InvalidEmail("alex")));
        Assert.Equal("Password", IdentityRefusals.FieldOf(Describer.PasswordTooShort(8)));
        Assert.Equal("Password", IdentityRefusals.FieldOf(Describer.PasswordRequiresDigit()));
        Assert.Equal("Password", IdentityRefusals.FieldOf(Describer.PasswordRequiresLower()));
    }

    [Fact]
    public void FieldOf_ARefusalAboutNoField_IsAboutTheFormAsAWhole()
    {
        Assert.Equal(string.Empty, IdentityRefusals.FieldOf(Describer.ConcurrencyFailure()));
        Assert.Equal(string.Empty, IdentityRefusals.FieldOf(Describer.DefaultError()));
    }

    [Fact]
    public void AddTo_SeveralRefusals_AreEveryOneOfIdentitysSentencesInTheValidationProblem()
    {
        // A short password without a digit is refused on two counts at once, and the page shows both.
        var modelState = new ModelStateDictionary();

        IdentityRefusals.AddTo(modelState,
        [
            Describer.PasswordTooShort(8),
            Describer.PasswordRequiresDigit(),
            Describer.DuplicateUserName("alex"),
        ]);

        var problem = new ValidationProblemDetails(modelState);
        Assert.Equal(
            [Describer.PasswordTooShort(8).Description, Describer.PasswordRequiresDigit().Description],
            problem.Errors["Password"]);
        Assert.Equal(Describer.DuplicateUserName("alex").Description, Assert.Single(problem.Errors["UserName"]));
        Assert.Equal(2, problem.Errors.Count);
    }
}
