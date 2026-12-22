using System.ComponentModel.DataAnnotations;

namespace MyVideoGameList.Server.Models;

/// <summary>
/// What a custom list may hold, and how many of them an account may have.
/// </summary>
/// <remarks>
/// <para>
/// One server policy for every limit, restated on the client in <c>@/types/customList</c> and held equal by
/// <c>serverMirrors.test.ts</c>, as the community floors are (spec §4). Every word a list carries is
/// rendered as a text node, never as markup, so what is refused here is only what nobody means to publish:
/// control characters and the invisible ones (#348).
/// </para>
/// <para>
/// The caps bound what one account can make. Two creates in flight together at the cap can each land, as
/// two tags can at theirs: the overshoot is as many as one account has in flight at once, and a lock to
/// prevent it is not worth what it would cost every create.
/// </para>
/// </remarks>
public static class CustomListPolicy
{
    /// <summary>
    /// Room for "Co-op games worth finishing together, and a few to start alone". Counted in UTF-16 units,
    /// as every length here is, which is never fewer than the characters the column counts.
    /// </summary>
    public const int NameMaxLength = 80;

    /// <summary>A paragraph or two, as a bio is (<see cref="BioPolicy.MaxLength"/>).</summary>
    public const int DescriptionMaxLength = 500;

    /// <summary>A sentence beside a game: why it is here, or where it sits in the ranking.</summary>
    public const int NoteMaxLength = 280;

    /// <summary>Past any list somebody reads to the end, and the bound on what one page renders.</summary>
    public const int MaxGames = 250;

    /// <summary>
    /// Three lists an account, as ADR 0010 has the free tier, from the first day: a cap can be raised any
    /// day, and lowering one takes lists away. Counted over every row, private ones included.
    /// </summary>
    public const int MaxListsPerAccount = 3;

    /// <summary>
    /// Past this a line is refused before it is looked at, so that a megabyte of text costs a length check
    /// rather than a pass of the whitespace expression.
    /// </summary>
    internal const int MaxRawLength = 1000;

    /// <summary>The same for a description, which keeps its line breaks and so folds less away.</summary>
    internal const int MaxRawDescriptionLength = 5000;

    /// <summary>
    /// How many lists this account may hold, or null for no cap. An admin has none: the curated lists the
    /// feature opens with are theirs (spec §13). One function, as <see cref="LookPolicy.CanChoose"/> is for
    /// looks, so that a paywall later replaces it and nothing else.
    /// </summary>
    public static int? CapFor(bool isAdmin) => isAdmin ? null : MaxListsPerAccount;

    /// <summary>The name as it will be stored, by <see cref="OneLineText"/>'s rules, or null for nothing but whitespace.</summary>
    public static string? NormaliseName(string? name) => OneLineText.Normalise(name);

    /// <summary>Why a raw name cannot be used, or null when it can.</summary>
    public static string? NameProblem(string? raw)
    {
        if (raw is { Length: > MaxRawLength })
            return $"A list's name can be at most {NameMaxLength} characters.";

        if (NormaliseName(raw) is not { } name) return "A list needs a name.";
        if (name.Length > NameMaxLength) return $"A list's name can be at most {NameMaxLength} characters.";
        if (OneLineText.HasControl(name)) return "A list's name cannot contain control characters.";
        if (OneLineText.HasInvisibleFormat(name)) return "A list's name cannot contain invisible formatting characters.";
        if (OneLineText.HasNothingVisible(name)) return "A list needs a name.";

        return null;
    }

    /// <summary>
    /// The description as it will be stored: <see cref="BioPolicy.Normalise"/>'s, every line ending a
    /// <c>\n</c>, no more than one blank line in a row, trimmed. Null for nothing but whitespace.
    /// </summary>
    public static string? NormaliseDescription(string? description) => BioPolicy.Normalise(description);

    /// <summary>Why a raw description cannot be used, or null when it can. Empty is fine: it clears it.</summary>
    public static string? DescriptionProblem(string? raw)
    {
        if (raw is { Length: > MaxRawDescriptionLength })
            return $"A description can be at most {DescriptionMaxLength} characters.";

        if (NormaliseDescription(raw) is not { } description) return null;
        if (description.Length > DescriptionMaxLength)
            return $"A description can be at most {DescriptionMaxLength} characters.";

        // A line break and a tab are text, as in a bio; nothing else in the control range is.
        if (description.Any(c => char.IsControl(c) && c is not '\n' and not '\t') || !OneLineText.IsWellFormed(description))
            return "A description can contain line breaks and tabs, but no other control characters.";
        if (OneLineText.HasInvisibleFormat(description))
            return "A description cannot contain invisible formatting characters.";

        return null;
    }

    /// <summary>The note as it will be stored, on one line, or null for nothing but whitespace, which clears it.</summary>
    public static string? NormaliseNote(string? note) => OneLineText.Normalise(note);

    /// <summary>Why a raw note cannot be used, or null when it can. Empty is fine: it clears it.</summary>
    public static string? NoteProblem(string? raw)
    {
        if (raw is { Length: > MaxRawLength })
            return $"A note can be at most {NoteMaxLength} characters.";

        if (NormaliseNote(raw) is not { } note) return null;
        if (note.Length > NoteMaxLength) return $"A note can be at most {NoteMaxLength} characters.";
        if (OneLineText.HasControl(note)) return "A note cannot contain control characters.";
        if (OneLineText.HasInvisibleFormat(note)) return "A note cannot contain invisible formatting characters.";
        if (OneLineText.HasNothingVisible(note)) return "A note needs some words, or leave it empty.";

        return null;
    }
}

/// <summary>Which of a list's words a <see cref="ValidListTextAttribute"/> checks.</summary>
public enum ListText
{
    Name,
    Description,
    Note,
}

/// <summary>
/// Validates a list's name, description or a note against <see cref="CustomListPolicy"/>, so that
/// <c>[ApiController]</c> returns the 400 itself and the sentence lands beside the field.
/// </summary>
/// <remarks>
/// A null is passed over: whether a name is required is <c>[Required]</c>'s question, and a description or
/// a note may be left out.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, AllowMultiple = false)]
public sealed class ValidListTextAttribute(ListText text) : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext context)
    {
        if (value is not string raw) return ValidationResult.Success;

        var problem = text switch
        {
            // A blank name is [Required]'s to refuse, so that one empty field has one message.
            ListText.Name => string.IsNullOrWhiteSpace(raw) ? null : CustomListPolicy.NameProblem(raw),
            ListText.Description => CustomListPolicy.DescriptionProblem(raw),
            _ => CustomListPolicy.NoteProblem(raw),
        };

        return problem is null
            ? ValidationResult.Success
            : new ValidationResult(problem, context.MemberName is null ? null : [context.MemberName]);
    }
}
