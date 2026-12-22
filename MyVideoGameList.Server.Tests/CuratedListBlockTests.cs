using MyVideoGameList.Server.Models;
using MyVideoGameList.Server.Services;

namespace MyVideoGameList.Server.Tests;

/// <summary>What a pasted block says, and everything that can be wrong with one (spec §13.2).</summary>
public class CuratedListBlockTests
{
    private const string Head = "name: Short games\nranked: no\n";

    private static (int?, string)[] ProblemsOf(string text) =>
        CuratedListBlock.Parse(text).Problems.Select(p => (p.Line, p.Message)).ToArray();

    [Fact]
    public void Parse_TheSpecsShape_ReadsTheHeadAndTheGamesInOrderWithTheirLines()
    {
        var block = CuratedListBlock.Parse(
            """
            name: Short games for a long weekend
            description: Ten games you can finish: Friday night to Sunday.
            ranked: yes

            # The first game's title
            1001 | Four hours, and the last one stays with you.
            # The second game's title
            1002
            """);

        Assert.Empty(block.Problems);
        Assert.Equal("Short games for a long weekend", block.Name);
        Assert.Equal("Ten games you can finish: Friday night to Sunday.", block.Description);
        Assert.True(block.IsRanked);
        Assert.Equal([new(6, 1001, "Four hours, and the last one stays with you."), new(8, 1002, null)], block.Games);
    }

    [Fact]
    public void Parse_TheHeadInAnyOrderAndCaseWithoutADescription_IsFine()
    {
        var block = CuratedListBlock.Parse("  Ranked : NO\n\n# a line that says nothing\nNAME:Short games\n7");

        Assert.Empty(block.Problems);
        Assert.Equal(("Short games", null, false), (block.Name, block.Description, block.IsRanked));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Parse_AnyLineEnding_CountsLinesTheSame(string ending)
    {
        var block = CuratedListBlock.Parse(string.Join(ending, "name: A", "", "ranked: no", "what", "7"));

        Assert.Equal(4, Assert.Single(block.Problems).Line);
        Assert.Equal(5, Assert.Single(block.Games).Line);
    }

    [Theory]
    [InlineData("7|close", "close")]
    [InlineData("7   |   apart  ", "apart")]
    [InlineData("7 | one | two", "one | two")]
    [InlineData("7 | # not a comment", "# not a comment")]
    [InlineData("7 |", "")]
    public void Parse_ANote_IsEverythingAfterTheFirstBar(string line, string note)
    {
        var block = CuratedListBlock.Parse(Head + line);

        Assert.Empty(block.Problems);
        Assert.Equal(note, Assert.Single(block.Games).Note);
    }

    [Theory]
    [InlineData("7 A title where the bar should be")]
    [InlineData("-7")]
    [InlineData("٧")] // A digit, in a script no id is written in.
    [InlineData("```")]
    [InlineData("author: somebody")]
    public void Parse_ALineThatIsNeither_IsNamed(string line)
    {
        var problem = Assert.Single(ProblemsOf(Head + "7\n" + line));

        Assert.Equal(4, problem.Item1);
        Assert.Contains("not a line of the head or a game", problem.Item2);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("99999999999")]
    public void Parse_ANumberNoGameCanHave_IsNotAnId(string id) =>
        Assert.Equal([(3, $"{id} is not an IGDB id.")], ProblemsOf(Head + id));

    [Fact]
    public void Parse_AGameTwice_NamesTheLineItIsAlreadyOn()
    {
        var block = CuratedListBlock.Parse(Head + "7\n8\n7 | again");

        Assert.Equal((5, "The game 7 is already on line 3."), ProblemsOf(Head + "7\n8\n7 | again").Single());
        Assert.Equal([7, 8], block.Games.Select(g => g.GameId));
    }

    [Fact]
    public void Parse_AHeadLineTwiceOrBelowTheGames_IsNamed() =>
        Assert.Equal(
            [(3, "“name:” is already on line 1."), (5, "“description:” belongs above the games.")],
            ProblemsOf(Head + "name: Another\n7\ndescription: Late."));

    [Fact]
    public void Parse_NothingAtAll_SaysEverythingThatIsMissing() =>
        Assert.Equal(
            [
                (null, "The block has no “name:” line."),
                (null, "The block has no “ranked:” line. It says yes or no."),
                (null, "The block has no games."),
            ],
            ProblemsOf("\n# only a comment\n"));

    [Fact]
    public void Parse_RankedAsAnythingElse_IsNamed() =>
        Assert.Equal([(2, "“ranked:” says yes or no.")], ProblemsOf("name: A\nranked: true\n7"));

    [Fact]
    public void Parse_WordsPastTheListsOwnLimits_AreRefusedInThePolicysWords_AndTheGameIsStillRead()
    {
        var name = new string('n', CustomListPolicy.NameMaxLength + 1);
        var description = new string('d', CustomListPolicy.DescriptionMaxLength + 1);
        var note = new string('o', CustomListPolicy.NoteMaxLength + 1);
        var block = CuratedListBlock.Parse($"name: {name}\ndescription: {description}\nranked: no\n7 | {note}\n8 | in\u200Bvisible");

        Assert.Equal(
            [
                (1, CustomListPolicy.NameProblem(name)),
                (2, CustomListPolicy.DescriptionProblem(description)),
                (4, CustomListPolicy.NoteProblem(note)),
                (5, CustomListPolicy.NoteProblem("in\u200Bvisible")),
            ],
            block.Problems.OrderBy(p => p.Line).Select(p => (p.Line!.Value, (string?)p.Message)));
        Assert.Equal([7, 8], block.Games.Select(g => g.GameId));
    }

    [Fact]
    public void Parse_AnEmptyName_IsNamedOnItsLine() =>
        Assert.Equal([(1, "A list needs a name.")], ProblemsOf("name:\nranked: no\n7"));

    [Fact]
    public void Parse_MoreGamesThanAListHolds_IsSaidOnceAtTheFirstTooMany()
    {
        var ids = Enumerable.Range(1, CustomListPolicy.MaxGames + 5);

        var problem = Assert.Single(ProblemsOf(Head + string.Join('\n', ids)));

        Assert.Equal(2 + CustomListPolicy.MaxGames + 1, problem.Item1);
        Assert.Contains($"at most {CustomListPolicy.MaxGames} games", problem.Item2);
    }
}
