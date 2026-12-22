using System.ComponentModel.DataAnnotations;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.DTOs;

/// <summary>
/// A reader's report of something published: a review, a profile's name, picture and bio (ADR 0076), or a
/// custom list (ADR 0117).
/// </summary>
/// <remarks>
/// Named the way the page names it, by the profile's public id and the game it is about, because nothing a
/// public page sends carries a review's id (ADR 0028 §7). A review is the one its author wrote of that game;
/// a list is named by its own public id under its owner's; with neither it is the profile. The id rather than the handle the reader sees, because a handle can
/// change hands between the page's render and the report, and the report would then name somebody else
/// (ADR 0096).
/// </remarks>
/// <param name="PublicId">The author's profile's public id, or the profile's.</param>
/// <param name="GameId">The game the review is about, or null to report the profile itself.</param>
/// <param name="Reason">One of <see cref="ReportReason"/>.</param>
/// <param name="Note">What the reader adds for the admin: plain text, optional.</param>
/// <param name="ListId">The custom list's public id, to report the list: its name, description and notes.</param>
public record ReportInputDto(
    [Required][StringLength(PublicIdPolicy.Length)] string PublicId,
    [Range(1, int.MaxValue)] int? GameId,
    [Required]
    [AllowedValues(
        ReportReason.Spam,
        ReportReason.Abuse,
        ReportReason.Impersonation,
        ReportReason.Illegal,
        ReportReason.Rights,
        ReportReason.Other)]
    string Reason,
    [StringLength(ContentReport.NoteMaxLength)] string? Note,
    [StringLength(PublicIdPolicy.Length)] string? ListId = null) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (GameId is not null && ListId is not null)
            yield return new ValidationResult("Report a review or a list, not both at once.", [nameof(ListId)]);
    }
}

/// <summary>
/// What the admin page's moderation card shows: what readers reported, and what was hidden.
/// </summary>
/// <remarks>
/// Each list is a page from its start, oldest report first for the reports and newest first for the
/// hidden reviews, with its total beside it so the card can say how many more wait.
/// </remarks>
public record ModerationQueueDto(
    IReadOnlyList<ReportedReviewDto> Reviews,
    int ReviewsTotal,
    IReadOnlyList<ReportedProfileDto> Profiles,
    int ProfilesTotal,
    IReadOnlyList<HiddenReviewDto> Hidden,
    int HiddenTotal,
    IReadOnlyList<ReportedListDto> Lists,
    int ListsTotal,
    IReadOnlyList<HiddenListDto> HiddenLists,
    int HiddenListsTotal);

/// <summary>One reader's report, without the reader: the admin page never says who reported (ADR 0076 §2).</summary>
public record ReportDto(string Reason, string? Note, DateTimeOffset ReportedAt);

/// <summary>
/// A review readers reported, as it reads now, with every open report of it. Each item here carries its
/// author's public id beside the name, which the card links to the profile by (ADR 0096).
/// </summary>
/// <param name="ReviewId">What the admin's action names, so a rename between the report and it cannot move it.</param>
/// <param name="GameTitle">From the game cache, or null when it has nothing for the game.</param>
/// <param name="Published">
/// Whether a reader would see it now: public, on a public profile, and not hidden. False when its author
/// has withdrawn it since, which leaves the report nothing to act on.
/// </param>
public record ReportedReviewDto(
    int ReviewId,
    string PublicId,
    string UserName,
    string? DisplayName,
    int GameId,
    string? GameTitle,
    string Body,
    bool HasSpoilers,
    bool Published,
    IReadOnlyList<ReportDto> Reports);

/// <summary>A profile readers reported, with what its owner wrote about themselves now.</summary>
/// <param name="AccountId">What the admin's action names, for the reason <see cref="ReportedReviewDto.ReviewId"/> gives.</param>
/// <param name="Published">Whether the profile is public now.</param>
public record ReportedProfileDto(
    string AccountId,
    string PublicId,
    string UserName,
    string? DisplayName,
    string? AvatarUrl,
    string? Bio,
    bool Published,
    IReadOnlyList<ReportDto> Reports);

/// <summary>A review an admin hid, which an admin can show again.</summary>
public record HiddenReviewDto(
    int ReviewId,
    string PublicId,
    string UserName,
    int GameId,
    string? GameTitle,
    string Body,
    bool HasSpoilers,
    DateTimeOffset HiddenAt);

/// <summary>
/// A custom list readers reported, as it reads now: every word its owner wrote on it, and every open report
/// of it (ADR 0117). Named by its public id, which the admin's act names too.
/// </summary>
/// <param name="Notes">Every note on it, in its order: a member's words on the page as much as its name is.</param>
/// <param name="Published">
/// Whether a reader would see it now: public, on a public profile, and not hidden. False once its owner has
/// withdrawn it, which leaves the report nothing to act on.
/// </param>
public record ReportedListDto(
    string ListId,
    string PublicId,
    string UserName,
    string? DisplayName,
    string Name,
    string? Description,
    IReadOnlyList<string> Notes,
    bool Published,
    IReadOnlyList<ReportDto> Reports);

/// <summary>A custom list an admin hid, which an admin can show again.</summary>
public record HiddenListDto(
    string ListId,
    string PublicId,
    string UserName,
    string Name,
    string? Description,
    DateTimeOffset HiddenAt);

/// <summary>Which of a profile's three fields an admin clears. At least one.</summary>
public record ClearProfileDto(bool DisplayName, bool AvatarUrl, bool Bio) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!DisplayName && !AvatarUrl && !Bio)
            yield return new ValidationResult("Choose the name, the picture or the bio to clear.", [nameof(DisplayName)]);
    }
}
