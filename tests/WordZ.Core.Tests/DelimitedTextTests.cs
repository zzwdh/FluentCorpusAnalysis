using WordZ.Core.IO;

namespace WordZ.Core.Tests;

public sealed class DelimitedTextTests
{
    [Theory]
    [InlineData("\"#hashtag\",2")]
    [InlineData("#hashtag,2")]
    [InlineData("\"# notes.txt\",2")]
    public void HashPrefixedDataRowsArePreserved(string row)
    {
        var parsed = ReferenceFrequencyImporter.Parse("Word,Frequency\n" + row + "\nnormal,3", 100);
        Assert.Equal(2, parsed.Rows.Count);
        Assert.Equal(2, parsed.Rows[0].Frequency);
        Assert.StartsWith("#", parsed.Rows[0].Item);
    }

    [Theory]
    [InlineData(",")]
    [InlineData("\t")]
    public void BlankLinesAndCommentsDoNotChooseTheDelimiter(string separator)
    {
        var parsed = ReferenceFrequencyImporter.Parse("\uFEFF\n  # Comment with, commas\r\n#\nWord" + separator
            + "Frequency\n# Another comment\nhello" + separator + "2", 100);
        Assert.Equal("hello", Assert.Single(parsed.Rows).Item);
    }

    [Fact]
    public void DelimitersAndCommentLikeTextInsideQuotedFieldsRemainData()
    {
        var rows = DelimitedText.Read("\"Word\tlabel\",Frequency\n\"# item, quoted\n# continuation\",2");
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "Word\tlabel", "Frequency" }, rows[0]);
        Assert.Equal(new[] { "# item, quoted\n# continuation", "2" }, rows[1]);
    }

    [Fact]
    public void WhitespaceListsStillAcceptExplicitCommentLines()
    {
        var parsed = ReferenceFrequencyImporter.Parse("# Comment\nfox 2\n# Another\ncat 3", 100);
        Assert.Equal(new[] { "fox", "cat" }, parsed.Rows.Select(row => row.Item));
    }
}
