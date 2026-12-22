using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyVideoGameList.Server.Data;
using MyVideoGameList.Server.DTOs;
using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Security;
using MyVideoGameList.Server.Services;
using MyVideoGameList.Server.Services.Edge;

namespace MyVideoGameList.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class UserController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ApplicationDbContext db,
    IStatsService stats,
    IHistoryService history,
    IUserDataExporter exporter,
    ILibraryResetService libraryReset,
    IUserNameClaimService claims,
    ITrackedNewsService trackedNews,
    IListNameService listNames,
    AdminAccounts admins,
    ProfileWithdrawals withdrawals,
    RepublishLimits republish,
    TimeProvider clock) : ControllerBase
{
    /// <summary>
    /// How long an account must wait between renames.
    /// </summary>
    /// <remarks>
    /// A rename releases the old name for somebody else to claim, so a stream of renames is how a
    /// namespace gets churned by a squatter cycling names. It no longer breaks a link, since a profile
    /// is addressed by its public id (ADR 0096), which was ADR 0027's other reason. Thirty days is long
    /// enough to make squatting pointless and short enough that somebody who mistyped their name at
    /// signup is not stuck with it for a year. The first choice is free: <c>UserNameChangedAt</c> is
    /// null until the first rename.
    /// </remarks>
    private static readonly TimeSpan RenameCooldown = TimeSpan.FromDays(30);

    /// <summary>
    /// Claims a different username.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The shape and the reserved list are settled by <c>[UserName]</c> before this runs. What is
    /// left are the two things an attribute cannot know: whether the name is free, and whether this
    /// account is allowed to change again yet. Both come back as a
    /// <see cref="ValidationProblemDetails"/> naming the field, so they land beside the input the
    /// same way a malformed name does.
    /// </para>
    /// <para>
    /// Availability is not checked here before the write. A "is it free" query followed by an
    /// update is two statements with a gap in between, and the gap is exactly where two people
    /// claiming the same name at once both get told yes. Identity makes that read itself inside
    /// <c>SetUserNameAsync</c>, which is what reports the ordinary "taken" as
    /// <c>DuplicateUserName</c>; the pair who both pass it are settled by the unique index over
    /// <c>NormalizedUserName</c>, and <see cref="IUserNameClaimService"/> reports the loser the
    /// same way rather than letting the index violation surface as a 500.
    /// </para>
    /// </remarks>
    [HttpPut("username")]
    public async Task<ActionResult<UserProfileDto>> UpdateUserName([FromBody] UpdateUserNameDto dto)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Unauthorized();

        // Renaming to what you already are is not a rename, and must not start a cooldown. The
        // comparison is case-insensitive because the namespace is: `Alex` and `alex` are one name.
        if (string.Equals(user.UserName, dto.UserName, StringComparison.OrdinalIgnoreCase))
        {
            // A change of letter case is a change worth allowing — it is how somebody fixes a name
            // they capitalised wrongly — and it cannot collide with anybody, so it skips the
            // cooldown as well.
            if (user.UserName != dto.UserName)
            {
                // On a public profile each change of case goes to the edge at once, and can be
                // repeated with nothing in between, so it is the one rename limited per account
                // (ADR 0081 §4). A private profile sends nothing and is not counted. Handed back
                // unless the change is saved.
                using var permit = user.ProfileVisibility == ProfileVisibility.Public
                    ? republish.Take(Republish.NameCase, user.Id)
                    : null;
                if (permit is { IsGranted: false }) return TooOften(Republish.NameCase, permit.RetryAfter);

                user.UserName = dto.UserName;
                var saved = await userManager.UpdateAsync(user);
                if (!saved.Succeeded) return NotSaved(saved);
                permit?.Keep();

                // It still invalidates, though it releases no name: the edge holds the page under the
                // old spelling, which is a redirect to the new one now, and the sitemap lists the old
                // one (ADR 0096).
                if (user.ProfileVisibility == ProfileVisibility.Public)
                    await withdrawals.ProfileRenamedAsync(user.Id, user.PublicId);
            }

            return Ok(Profile(user));
        }

        if (user.UserNameChangedAt is DateTimeOffset last)
        {
            var free = last + RenameCooldown;
            if (clock.GetUtcNow() < free)
            {
                ModelState.AddModelError(
                    nameof(UpdateUserNameDto.UserName),
                    $"You can change your username again on {free.UtcDateTime:d MMMM yyyy}.");
                return ValidationProblem(ModelState);
            }
        }

        var previous = user.UserName;
        var previousChangedAt = user.UserNameChangedAt;
        user.UserNameChangedAt = clock.GetUtcNow();

        var result = await claims.RenameAsync(user, dto.UserName);
        if (!result.Succeeded)
        {
            // Nothing was written, but the in-memory user was mutated on the way here, so both
            // fields are put back as they were rather than left to be picked up by an unrelated
            // later save. Back to what they were, note, not to null: an account that has renamed
            // before still carries its last rename date, and a restore that dropped it would be a
            // restore to the wrong state.
            user.UserNameChangedAt = previousChangedAt;
            user.UserName = previous;

            ModelState.AddModelError(
                nameof(UpdateUserNameDto.UserName),
                result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName))
                    ? "That username is taken."
                    : string.Join(" ", result.Errors.Select(e => e.Description)));

            return ValidationProblem(ModelState);
        }

        // The edge would go on serving this profile's page under the old name, which is released
        // for anybody to claim, where the origin now answers with a redirect to the new one. The
        // profile's one path takes it, with the sitemap that lists the old address. A private profile
        // has nothing at the edge to take.
        if (user.ProfileVisibility == ProfileVisibility.Public)
            await withdrawals.ProfileRenamedAsync(user.Id, user.PublicId);

        // SetUserNameAsync rotates the security stamp, and the cookie this request arrived with
        // carries the old one. Identity's SecurityStampValidator re-checks the cookie against the
        // account every thirty minutes and signs out on a mismatch, so without a reissued cookie a
        // rename reads, half an hour later, as "the site logged me out for no reason". The
        // case-only path above goes through UpdateAsync, which leaves the stamp alone.
        await signInManager.RefreshSignInAsync(user);

        return Ok(Profile(user));
    }

    /// <summary>
    /// Turns the public profile at <c>/u/{publicId}/{userName}</c> on or off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Its own endpoint rather than a field on a general settings update, because it is the one
    /// preference here whose effect is on other people. Turning it off does not delete anything: a
    /// private profile is a 404 to every reader, and turning it back on restores the same page.
    /// </para>
    /// <para>
    /// Turning it off is a withdrawal of consent, so the page and the sitemap that lists it are
    /// taken off the edge once the change is saved, rather than served from there until their TTL
    /// runs out (ADR 0058). Turning it on publishes, and invalidates nothing.
    /// </para>
    /// <para>
    /// Turning it on is limited per account, and turning it off never is. Making it private goes to
    /// the edge at once and costs two paths, and it can be repeated only by making the profile public
    /// again, so that is what stops one account spending the day's invalidations in a loop (ADR 0081).
    /// </para>
    /// </remarks>
    [HttpPut("privacy")]
    public async Task<ActionResult<UserProfileDto>> UpdatePrivacy(
        [FromBody] UpdateProfileVisibilityDto dto)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Unauthorized();

        var wasPublic = user.ProfileVisibility == ProfileVisibility.Public;

        // Counted before the save and handed back unless it is saved: a lost race is not a
        // publication, and must not cost one of the day's allowance.
        using var permit = !wasPublic && dto.ProfileVisibility == ProfileVisibility.Public
            ? republish.Take(Republish.ProfilePublic, user.Id)
            : null;
        if (permit is { IsGranted: false }) return TooOften(Republish.ProfilePublic, permit.RetryAfter);

        user.ProfileVisibility = dto.ProfileVisibility;
        var saved = await userManager.UpdateAsync(user);
        if (!saved.Succeeded) return NotSaved(saved);
        permit?.Keep();

        if (wasPublic && user.ProfileVisibility != ProfileVisibility.Public)
            await withdrawals.ProfileMadePrivateAsync(user.Id, user.PublicId);

        return Ok(Profile(user));
    }

    /// <summary>
    /// Replaces the account's look: its palette, a custom palette's two colours, the background pattern
    /// and its tint, all at once (ADR 0082).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The colours are kept only for a custom palette, and in lower case, as the table's check has them; a
    /// preset sends none, and choosing one clears the last custom palette's. Nothing about the look reaches
    /// anybody else, so nothing is taken off the edge.
    /// </para>
    /// <para>
    /// Admins only, for now (<see cref="LookPolicy.CanChoose"/>), behind the admin policy: what is guarded
    /// is the admin's own preference, not anybody else's data. Everybody else is refused with a 403, and
    /// the profile's <c>CanChooseLook</c> tells the settings page so beforehand.
    /// </para>
    /// </remarks>
    [HttpPut("look")]
    [Authorize(Policy = AdminPolicy.Name)]
    public async Task<ActionResult<UserProfileDto>> UpdateLook([FromBody] UpdateLookDto dto)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Unauthorized();

        var custom = dto.Palette == LookPolicy.CustomPalette;
        user.Theme = dto.Palette;
        user.ThemeBackground = custom ? dto.Background?.ToLowerInvariant() : null;
        user.ThemeAccent = custom ? dto.Accent?.ToLowerInvariant() : null;
        user.BackgroundPattern = dto.Pattern;
        user.PatternTint = dto.Tint;

        var saved = await userManager.UpdateAsync(user);
        if (!saved.Succeeded) return NotSaved(saved);

        return Ok(Profile(user));
    }

    /// <summary>
    /// Replaces the display name, the avatar and the bio, all three at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each was judged by its attribute before this runs, as it will be stored; what is written is
    /// that stored form, so the response hands back exactly what the public profile will show. A
    /// blank clears its field. Saving them on a private profile publishes nothing: they reach
    /// <c>/u/{publicId}/{userName}</c> only while the profile is public, with everything else on it.
    /// </para>
    /// <para>
    /// Rewriting or clearing one of them on a public profile takes back something the page
    /// published, as editing a review on it does, so once saved the page leaves the edge (ADR 0056,
    /// 0058). Setting one for the first time publishes, and waits out the window like any new
    /// content; saving them again unchanged takes nothing back and sends nothing.
    /// </para>
    /// <para>
    /// The avatar's address is stored and never requested from here (ADR 0056). No cancellation
    /// token, as for the rename and the privacy switch: neither <see cref="UserManager{TUser}"/>
    /// call here takes one.
    /// </para>
    /// </remarks>
    [HttpPut("profile")]
    public async Task<ActionResult<UserProfileDto>> UpdateProfileDetails(
        [FromBody] UpdateProfileDetailsDto dto)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Unauthorized();

        var displayName = DisplayNamePolicy.Normalise(dto.DisplayName);
        var avatarUrl = AvatarUrlPolicy.Normalise(dto.AvatarUrl);
        var bio = BioPolicy.Normalise(dto.Bio);

        // Decided from the state before the save, as every withdrawal is: only a value the page has
        // shown can be taken back.
        // The name and the picture are drawn on every published list's page too; the bio is not (ADR 0117).
        var besideHandle = TakesBack(user.DisplayName, displayName) || TakesBack(user.AvatarUrl, avatarUrl);
        var takesBack = besideHandle || TakesBack(user.Bio, bio);

        user.DisplayName = displayName;
        user.AvatarUrl = avatarUrl;
        user.Bio = bio;

        var saved = await userManager.UpdateAsync(user);
        if (!saved.Succeeded) return NotSaved(saved);

        if (takesBack && user.ProfileVisibility == ProfileVisibility.Public)
            await withdrawals.ProfileDetailsChangedAsync(user.Id, user.PublicId, besideHandle);

        return Ok(Profile(user));

        static bool TakesBack(string? shown, string? saving) => shown is not null && shown != saving;
    }

    /// <summary>
    /// The list-view preferences, fetched by the lists page alongside the lists themselves.
    /// Deliberately not folded into the profile endpoint, which is called on every page load and
    /// has no use for them.
    /// </summary>
    [HttpGet("list-preferences")]
    public async Task<ActionResult<ListPreferencesDto>> GetListPreferences(CancellationToken cancellationToken)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();

        // Only the lists the user has actually changed have rows; the rest fall back to the
        // client's default.
        var sorts = await db.UserListSortPreferences
            .Where(p => p.UserId == user.Id)
            .Join(db.ListStatuses, p => p.StatusId, s => s.Id, (p, s) => new { s.Key, p.SortKey, p.Descending })
            .ToListAsync(cancellationToken);

        return Ok(new ListPreferencesDto(
            user.ListView,
            sorts.ToDictionary(x => x.Key, x => new ListSortDto(x.SortKey, x.Descending)),
            await listNames.GetNamesAsync(user.Id, cancellationToken)));
    }

    /// <summary>
    /// Renames the user's lists, all five at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Its own endpoint rather than a field on <see cref="UpdateListPreferences"/>, which is sent on
    /// every change of sort and layout: folding the names in would mean every sort click resending
    /// five names, and a names form saving the sorts it was never shown.
    /// </para>
    /// <para>
    /// A refused name comes back as a <see cref="ValidationProblemDetails"/> keyed by status, so each
    /// message lands beside the input it is about. Nothing is written unless all five pass.
    /// </para>
    /// </remarks>
    [HttpPut("list-names")]
    public async Task<ActionResult<ListNamesDto>> UpdateListNames(
        [FromBody] UpdateListNamesDto dto, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        var result = await listNames.ReplaceAsync(userId, dto.Names, cancellationToken);
        if (result.Succeeded) return Ok(new ListNamesDto(result.Names!));

        foreach (var (status, message) in result.Errors)
            ModelState.AddModelError(status, message);

        return ValidationProblem(ModelState);
    }

    [HttpPut("list-preferences")]
    public async Task<IActionResult> UpdateListPreferences(
        [FromBody] UpdateListPreferencesDto dto, CancellationToken cancellationToken)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Unauthorized();

        user.ListView = dto.View;
        var saved = await userManager.UpdateAsync(user);
        if (!saved.Succeeded) return NotSaved(saved);

        // Replace wholesale: the client owns the full set and sends it, so there is no
        // partial-update ambiguity.
        var existing = await db.UserListSortPreferences
            .Where(p => p.UserId == user.Id)
            .ToListAsync(cancellationToken);

        db.UserListSortPreferences.RemoveRange(existing);

        var statusIds = await db.ListStatuses
            .ToDictionaryAsync(s => s.Key, s => s.Id, cancellationToken);

        var rows = (dto.Sorts ?? [])
            .Where(sort => statusIds.ContainsKey(sort.Status))
            .GroupBy(sort => sort.Status)
            .Select(group => group.Last())
            .Select(sort => new UserListSortPreference
            {
                UserId = user.Id,
                StatusId = statusIds[sort.Status],
                SortKey = sort.SortKey,
                Descending = sort.Descending
            });

        await db.UserListSortPreferences.AddRangeAsync(rows, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return NoContent();
    }

    /// <summary>
    /// What the signed-in user has tracked and done, for their own profile.
    /// </summary>
    /// <remarks>
    /// The id comes from the claims principal rather than from a lookup, because that is all this
    /// needs — and from the principal rather than from the route, which is what keeps one user's
    /// figures out of another's response.
    /// </remarks>
    [HttpGet("stats")]
    public async Task<ActionResult<UserStatsDto>> GetStats(CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        return Ok(await stats.GetStatsAsync(userId, cancellationToken));
    }

    /// <summary>
    /// A page of the signed-in user's history, newest first: their status changes, their scores and
    /// their playthroughs' dates as one list.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The owner's own, and only from the principal, like the figures above. There is no public
    /// counterpart: the public profile publishes counts, and a dated list of what somebody did with
    /// which game is not one (ADR 0062).
    /// </para>
    /// <para>
    /// Paged by cursor, as a game's reviews are (ADR 0028): each page ends with the <c>after</c> for
    /// the next, encrypted. The attribute refuses anything not shaped like a token; one that is
    /// shaped right and does not decrypt is the same 400, from the service.
    /// </para>
    /// <para>
    /// <c>no-store</c>, for the reason <see cref="GetNews"/> gives: it differs per account, and
    /// nothing between here and the browser should keep one person's history for the next.
    /// </para>
    /// </remarks>
    [HttpGet("history")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<HistoryPageDto>> GetHistory(
        CancellationToken cancellationToken,
        // Absent for the first page; otherwise the `next` the previous page returned. The page shows
        // a refusal's sentence, so the shape check says the same as the key ring's below rather than
        // reciting the pattern.
        [FromQuery][RegularExpression(HistoryCursor.Pattern, ErrorMessage = NotAPage)] string? after = null)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        try
        {
            return Ok(await history.GetHistoryAsync(userId, after, cancellationToken));
        }
        catch (ArgumentException e) when (e.ParamName == nameof(after))
        {
            // The one rule an attribute cannot express, since it takes the key ring to check. Beside
            // the parameter, in the shape every other 400 has. Filtered on the parameter, so that any
            // other ArgumentException — an ArgumentOutOfRangeException is one — stays the 500 it is
            // rather than telling the reader their page was the problem.
            ModelState.AddModelError(nameof(after), NotAPage);
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>What a refused history cursor tells the reader, whichever check refused it.</summary>
    private const string NotAPage = "That is not a page of this history. Start again from the first.";

    /// <summary>
    /// Steam news for the games the signed-in user tracks, newest first — the <c>/news</c> page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Here with the other reads of the signed-in user's own things rather than on
    /// <c>NewsController</c>, whose one endpoint gives every caller the same answer. This one differs
    /// per account, so it also says <c>no-store</c>: nothing between here and the browser should keep
    /// one person's news for the next.
    /// </para>
    /// <para>
    /// Always 200. Tracking nothing, tracking only games with no Steam presence, and Steam or IGDB
    /// being down all come back as an empty list, which is what the page has to explain anyway.
    /// </para>
    /// </remarks>
    [HttpGet("news")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<IReadOnlyList<NewsItemDto>>> GetNews(CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        return Ok(await trackedNews.GetNewsAsync(userId, cancellationToken));
    }

    /// <summary>
    /// Everything the signed-in user has entered, as one JSON document.
    /// </summary>
    /// <remarks>
    /// Free, and it stays free — data portability is a right rather than a feature, so it must not
    /// sit behind a subscription. The paid export in the monetisation table is a nicer
    /// <em>format</em> on top of this one (CSV, column selection, a schedule), not access to the data
    /// itself. Importing this document back is free too, as the other half of leaving with your data.
    /// See <c>docs/decisions/0024-the-ownership-contract.md</c> and <c>0083-*</c>.
    /// </remarks>
    [HttpGet("export")]
    public async Task<ActionResult<UserDataExportDto>> Export(CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User);
        if (userId is null) return Unauthorized();

        // So a browser saves the document instead of rendering it in a tab. Still
        // application/json — this says what to do with the body, not what the body is. The
        // filename is fixed rather than stamped with the date, because the document carries
        // `exportedAt` and a browser deduplicates repeat downloads for us.
        Response.Headers.ContentDisposition = "attachment; filename=\"myvideogamelist-export.json\"";

        return Ok(await exporter.ExportAsync(userId, cancellationToken));
    }

    /// <summary>
    /// Deletes the signed-in user's account, and with it everything they have entered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One <c>DeleteAsync</c>, deliberately. Every user-owned table cascades from
    /// <c>AspNetUsers</c> through its own <c>UserId</c> column, so the account row going away takes
    /// the entries, the event log, the wishlist and the sort preferences with it — in one
    /// transaction, with no list of tables here to fall out of date. What makes that safe is not
    /// this method but the model: <c>UserOwnedDataTests</c> fails the build if a
    /// user-owned entity is ever added without that cascade. See
    /// <c>docs/decisions/0024-the-ownership-contract.md</c>.
    /// </para>
    /// <para>
    /// No cancellation token: <see cref="UserManager{TUser}"/> takes none, and a deletion abandoned
    /// halfway is not a state worth inviting.
    /// </para>
    /// </remarks>
    [HttpDelete]
    public async Task<IActionResult> DeleteAccount([FromBody] PasswordConfirmationDto dto)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Unauthorized();

        // The confirmation. A valid cookie says this browser signed in at some point; the password
        // says the account holder is here now, which is the bar an irreversible act should clear.
        if (!await userManager.HasPasswordAsync(user)) return NoPasswordToConfirm();
        if (!await PasswordConfirmedAsync(user, dto.Password))
            return Unauthorized(new { message = "Password is incorrect." });

        // Taken while the account still exists: a public profile is about to stop existing, and
        // the edge has to be told under the id it is cached by (ADR 0058, 0096).
        var publicId = user.ProfileVisibility == ProfileVisibility.Public ? user.PublicId : null;

        // And its published lists, whose pages have addresses of their own and go with it (ADR 0117): read
        // now, since the delete takes them. Asked whatever the profile is, because a curated list is shown
        // under a private one (spec §13).
        var listIds = await withdrawals.ShownListsAsync(user.Id);

        var result = await userManager.DeleteAsync(user);
        if (!result.Succeeded)
            return Problem(string.Join(" ", result.Errors.Select(e => e.Description)));

        withdrawals.AccountDeleted(user.Id, publicId, listIds);

        // The account is gone, so the cookie now authenticates nothing. Clearing it here saves the
        // client from holding a credential for a user that cannot be looked up. A cookie for it held
        // anywhere else is refused, and cleared, on the next request it makes (ADR 0077).
        await signInManager.SignOutAsync();

        return NoContent();
    }

    /// <summary>
    /// Empties the signed-in user's library and keeps their account: "Start over".
    /// </summary>
    /// <remarks>
    /// <para>
    /// For somebody whose import went wrong, who until now could get back to an empty library only by
    /// deleting their account. Every game goes, with its list, score, playthroughs, review and tags,
    /// and so do the wishlist, the favourites and the event log; the account, its profile, look, tags,
    /// list names and import receipts stay. See <see cref="LibraryResetService"/> and
    /// <c>docs/decisions/0095-*</c>.
    /// </para>
    /// <para>
    /// The password is the confirmation, as for deleting the account (ADR 0024 §7), because nothing it
    /// deletes can be put back: the event log least of all (ADR 0018).
    /// </para>
    /// </remarks>
    [HttpDelete("library")]
    public async Task<ActionResult<StartOverResultDto>> StartOver(
        [FromBody] PasswordConfirmationDto dto, CancellationToken cancellationToken)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Unauthorized();

        if (!await userManager.HasPasswordAsync(user)) return NoPasswordToConfirm();
        if (!await PasswordConfirmedAsync(user, dto.Password))
            return Unauthorized(new { message = "Password is incorrect." });

        return Ok(await libraryReset.StartOverAsync(user.Id, cancellationToken));
    }

    /// <summary>
    /// What an account with no password is told when an irreversible act asks for one: it was made through a
    /// provider, and has none to type (ADR 0113 §5).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A 409 and a flag, before anything is counted: there is no password to guess. The page offers the reset
    /// link, which sets a password through the inbox, and the act asks for that password afterwards like any
    /// other account's.
    /// </para>
    /// <para>
    /// Not the session alone, which would let anybody holding the cookie delete the account; and not a fresh
    /// sign-in with the provider, which would be a second confirmation to keep in step with this one. The reset
    /// proves what account recovery proves, and it already exists.
    /// </para>
    /// </remarks>
    private ConflictObjectResult NoPasswordToConfirm() => Conflict(new
    {
        message = "Your account has no password yet, because you sign in with another service. Set one first: we can email you a link.",
        noPassword = true,
    });

    /// <summary>
    /// Whether the password typed to confirm an irreversible act is the account's, counted as a
    /// sign-in counts it.
    /// </summary>
    /// <remarks>
    /// A wrong one counts towards Identity's lockout, and a locked account is refused as a wrong
    /// password is, as <c>AuthController</c> does for the sign-in and the unconfirmed account.
    /// Without it, a session that is not its owner's could guess the password here without limit:
    /// through a start over, a right guess would even leave the account and its session standing
    /// (ADR 0095).
    /// </remarks>
    private async Task<bool> PasswordConfirmedAsync(ApplicationUser user, string password)
    {
        if (await userManager.IsLockedOutAsync(user)) return false;

        if (!await userManager.CheckPasswordAsync(user, password))
        {
            await userManager.AccessFailedAsync(user);
            return false;
        }

        await userManager.ResetAccessFailedCountAsync(user);
        return true;
    }

    /// <summary>
    /// The response for an Identity update that did not persist.
    /// </summary>
    /// <remarks>
    /// <c>UpdateAsync</c> reports a lost concurrency-stamp race — two tabs saving the same account
    /// at once — as a failed result rather than an exception, and an endpoint that ignored it would
    /// hand back the in-memory object as though it had been written. For the privacy switch that
    /// would tell somebody a consent change had taken effect while the database still says
    /// otherwise. A 409, because the row was changed by another request between this one's read
    /// and its write, and the user tries again. Its detail is Identity's wording, written for a log:
    /// the profile details form says it in words of its own.
    /// </remarks>
    private ObjectResult NotSaved(IdentityResult result) =>
        Problem(
            detail: string.Join(" ", result.Errors.Select(e => e.Description)),
            statusCode: StatusCodes.Status409Conflict);

    /// <summary>
    /// The refusal of a write that would let the account repeat a withdrawal sent at once, once it
    /// has done so as often as a day allows (ADR 0081 §4).
    /// </summary>
    /// <remarks>
    /// A 429 with the wait in <c>Retry-After</c>, as the auth limiter's has, and a sentence the
    /// settings page shows as it arrives: what was refused, when it can be done again, and that
    /// making the profile private is never what is refused. Built by MVC's problem details factory,
    /// so it carries the trace id every error does.
    /// </remarks>
    private ObjectResult TooOften(Republish act, TimeSpan wait)
    {
        Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return Problem(
            detail: RepublishLimits.Refusal(act, wait),
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Too many requests");
    }

    /// <summary>
    /// The same projection <c>AuthController</c> returns, so an endpoint that changes part of the
    /// profile hands back the whole of it in the shape the client already holds — the admin flag
    /// included, or a rename would take the admin page's link out of the navbar.
    /// </summary>
    private UserProfileDto Profile(ApplicationUser user) =>
        UserProfileDto.For(user, admins.IsAdmin(user.Id));
}
