using System.Globalization;
using System.Text.RegularExpressions;
using MyVideoGameList.Server.Models;

namespace MyVideoGameList.Server.Services;

/// <summary>One game of a block: the line it is on, its IGDB id, and what is said beside it.</summary>
public sealed record CuratedListGame(int Line, int GameId, string? Note);

/// <summary>Something wrong with a block, on one of its lines or, with no line, with the whole of it.</summary>
public sealed record CuratedListProblem(int? Line, string Message)
{
    public string Sentence => Line is int line ? $"Line {line}: {Message}" : Message;
}

/// <summary>
/// The text a curated list is made from, read (<c>specs/custom-lists.md</c> §13.2). The
/// <c>curated-list</c> skill writes these blocks and names this file as the format's authority.
/// </summary>
/// <remarks>
/// <para>
/// A head of <c>name:</c>, <c>description:</c> and <c>ranked:</c>, each once, in any order, the description
/// optional; then a game a line, an IGDB id and optionally <c> | </c> and a note. A line starting with
/// <c>#</c> and an empty one say nothing, and still count, so that a number in a problem is the line's place
/// in what was pasted.
/// </para>
/// <para>
/// <b>Reading never stops at a problem.</b> Every one is reported at once, and a line that is wrong in one
/// way is still read for the rest: a game whose note is too long keeps its id, so the caller can also find
/// that IGDB has no such game. The words' limits are <see cref="CustomListPolicy"/>'s, asked and never
/// restated. Whether an id is a game is the caller's question; nothing here touches the network or the
/// database.
/// </para>
/// </remarks>
public sealed partial class CuratedListBlock
{
    private const string NameKey = "name";
    private const string DescriptionKey = "description";
    private const string RankedKey = "ranked";

    private CuratedListBlock(
        string? name,
        string? description,
        bool isRanked,
        IReadOnlyList<CuratedListGame> games,
        IReadOnlyList<CuratedListProblem> problems)
    {
        Name = name;
        Description = description;
        IsRanked = isRanked;
        Games = games;
        Problems = problems;
    }

    /// <summary>As it was written; the policy's to normalise. Null when the block has none.</summary>
    public string? Name { get; }

    public string? Description { get; }

    public bool IsRanked { get; }

    /// <summary>Every game with an id that can be read, in the lines' order, each id once.</summary>
    public IReadOnlyList<CuratedListGame> Games { get; }

    /// <summary>Everything wrong with the block, or nothing for one that can be made into a list.</summary>
    public IReadOnlyList<CuratedListProblem> Problems { get; }

    public static CuratedListBlock Parse(string text)
    {
        var problems = new List<CuratedListProblem>();
        var head = new Dictionary<string, (int Line, string Value)>(StringComparer.Ordinal);
        var games = new List<CuratedListGame>();
        var lineOf = new Dictionary<int, int>();
        var gameLines = 0;

        // The line breaks a text box counts by, and no others, so that a number here is the number there.
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var number = index + 1;
            var line = lines[index].Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            if (HeadLine().Match(line) is { Success: true } said)
            {
                var key = said.Groups["key"].Value.ToLowerInvariant();
                if (gameLines > 0) problems.Add(new(number, $"“{key}:” belongs above the games."));

                if (head.TryGetValue(key, out var first))
                    problems.Add(new(number, $"“{key}:” is already on line {first.Line}."));
                else
                    head[key] = (number, said.Groups["value"].Value.Trim());
                continue;
            }

            if (GameLine().Match(line) is not { Success: true } game)
            {
                problems.Add(new(number, "This is not a line of the head or a game. A game is its IGDB id, then “ | ” and a note if it has one."));
                continue;
            }

            gameLines++;
            var note = game.Groups["note"].Success ? game.Groups["note"].Value.Trim() : null;
            if (CustomListPolicy.NoteProblem(note) is { } noteProblem) problems.Add(new(number, noteProblem));

            // Too many digits for an id is refused here, since it is one IGDB cannot be asked about.
            if (!int.TryParse(game.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < 1)
                problems.Add(new(number, $"{game.Groups["id"].Value} is not an IGDB id."));
            else if (!lineOf.TryAdd(id, number))
                problems.Add(new(number, $"The game {id} is already on line {lineOf[id]}."));
            else
            {
                games.Add(new(number, id, note));

                // Said once, at the first game too many, rather than on every line after it.
                if (games.Count == CustomListPolicy.MaxGames + 1)
                    problems.Add(new(number, $"A list can hold at most {CustomListPolicy.MaxGames} games, and this is one more."));
            }
        }

        if (!head.TryGetValue(NameKey, out var name))
            problems.Add(new(null, "The block has no “name:” line."));
        else if (CustomListPolicy.NameProblem(name.Value) is { } nameProblem)
            problems.Add(new(name.Line, nameProblem));

        if (head.TryGetValue(DescriptionKey, out var description)
            && CustomListPolicy.DescriptionProblem(description.Value) is { } descriptionProblem)
        {
            problems.Add(new(description.Line, descriptionProblem));
        }

        var isRanked = false;
        if (!head.TryGetValue(RankedKey, out var ranked))
            problems.Add(new(null, "The block has no “ranked:” line. It says yes or no."));
        else if (string.Equals(ranked.Value, "yes", StringComparison.OrdinalIgnoreCase))
            isRanked = true;
        else if (!string.Equals(ranked.Value, "no", StringComparison.OrdinalIgnoreCase))
            problems.Add(new(ranked.Line, "“ranked:” says yes or no."));

        if (gameLines == 0) problems.Add(new(null, "The block has no games."));

        return new(name.Value, description.Value, isRanked, games, problems);
    }

    [GeneratedRegex(@"^(?<key>name|description|ranked)\s*:(?<value>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadLine();

    /// <remarks>ASCII digits only: <c>\d</c> also takes every other script's, which no id is written in.</remarks>
    [GeneratedRegex(@"^(?<id>[0-9]+)\s*(?:\|(?<note>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex GameLine();
}
