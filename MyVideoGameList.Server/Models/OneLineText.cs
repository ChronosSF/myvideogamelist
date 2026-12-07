using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MyVideoGameList.Server.Models;

/// <summary>
/// The rules a line of a member's own words is held to: a tag's name, a custom list's name, a note beside
/// a game on a list. Normalised one way and refused for the same reasons, so that the policies built on
/// it cannot come to disagree about what an invisible character is.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="TagNamePolicy"/> wrote these first (ADR 0065), and <see cref="CustomListPolicy"/> takes them
/// as they are (ADR 0117): a list's name is shown to other people, so the stricter of the existing
/// policies is the one to share, and it keeps #348's invisible characters out of every list from the
/// start. Each policy still words its own refusals, since "a tag" and "a list" are different sentences.
/// </para>
/// </remarks>
public static partial class OneLineText
{
    /// <summary>
    /// The line as it will be stored: composed to Unicode's NFC, trimmed, and with every run of
    /// whitespace inside it one space. Null for a line that is nothing but whitespace.
    /// </summary>
    /// <remarks>
    /// NFC because "café" typed with a combining accent and "café" pasted from somewhere else are two
    /// strings and one word. A string that is not well-formed UTF-16 — a lone surrogate, which JSON can
    /// carry — cannot be composed and is passed through as it is; <see cref="IsWellFormed"/> refuses it.
    /// </remarks>
    public static string? Normalise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var composed = IsWellFormed(text) ? text.Normalize(NormalizationForm.FormC) : text;
        return Whitespace().Replace(composed.Trim(), " ");
    }

    /// <summary>
    /// Whether a normalised line holds a control character. Whitespace is already folded into spaces, so
    /// anything left in the control range is a character with no business in a label — a NUL, a bell —
    /// rather than a stray line break. A broken surrogate counts, since half a character is nothing
    /// anybody typed.
    /// </summary>
    public static bool HasControl(string normalised) => normalised.Any(char.IsControl) || !IsWellFormed(normalised);

    /// <summary>
    /// Whether a line holds an invisible formatting character — a zero-width space, a byte-order mark, a
    /// direction override — which would make a second name that looks exactly like the first, a chip with
    /// nothing on it, or the text after it read backwards. The joiners are allowed, because emoji are built
    /// with them, and so are the tag characters a subdivision's flag is spelt with.
    /// </summary>
    public static bool HasInvisibleFormat(string text) =>
        text.EnumerateRunes().Any(rune =>
            Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format && !IsAllowedFormat(rune.Value));

    /// <summary>Whether a line is joiners and spaces alone, which is still nothing to see.</summary>
    public static bool HasNothingVisible(string text) =>
        !text.EnumerateRunes().Any(rune =>
            !Rune.IsWhiteSpace(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format);

    /// <summary>
    /// The formatting characters a line may carry: the zero-width non-joiner and joiner, which emoji
    /// sequences and some scripts need, and the tag characters that spell a flag such as England's.
    /// </summary>
    private static bool IsAllowedFormat(int codePoint) =>
        codePoint is 0x200C or 0x200D or (>= 0xE0020 and <= 0xE007F);

    /// <summary>
    /// Every surrogate in its pair. <see cref="string.Normalize()"/> throws on one that is not, and a
    /// half of a character is nothing anybody typed.
    /// </summary>
    public static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return false;
                i++;
            }
            else if (char.IsLowSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
