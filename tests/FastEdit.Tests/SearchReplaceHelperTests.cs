using FastEdit.Helpers;
using ICSharpCode.AvalonEdit.Document;

namespace FastEdit.Tests;

public class SearchReplaceHelperTests
{
    [Fact]
    public void ReplaceAll_LiteralAndCaseSensitivity_WorksCorrectly()
    {
        var doc = new TextDocument("Alpha alpha ALPHA");

        var count = SearchReplaceHelper.ReplaceAll(
            doc, "alpha", "beta", matchCase: true, wholeWords: false, useRegex: false, out var error);

        Assert.Null(error);
        Assert.Equal(1, count);
        Assert.Equal("Alpha beta ALPHA", doc.Text);
    }

    [Fact]
    public void ReplaceAll_WholeWords_DoesNotReplaceSubstrings()
    {
        var doc = new TextDocument("cat scatter cat_1 cat");

        var count = SearchReplaceHelper.ReplaceAll(
            doc, "cat", "dog", matchCase: false, wholeWords: true, useRegex: false, out var error);

        Assert.Null(error);
        Assert.Equal(2, count);
        Assert.Equal("dog scatter cat_1 dog", doc.Text);
    }

    [Fact]
    public void ReplaceAll_RegexWithCaptureGroups_ExpandsReplacements()
    {
        var doc = new TextDocument("item=12, item=345");

        var count = SearchReplaceHelper.ReplaceAll(
            doc, @"item=(\d+)", "id:$1", matchCase: false, wholeWords: false, useRegex: true, out var error);

        Assert.Null(error);
        Assert.Equal(2, count);
        Assert.Equal("id:12, id:345", doc.Text);
    }

    [Fact]
    public void ReplaceAll_InvalidRegex_ReturnsErrorWithoutModifyingDocument()
    {
        var doc = new TextDocument("hello world");

        var count = SearchReplaceHelper.ReplaceAll(
            doc, "[unclosed", "x", matchCase: false, wholeWords: false, useRegex: true, out var error);

        Assert.Equal(0, count);
        Assert.NotNull(error);
        Assert.Equal("hello world", doc.Text);
    }

    [Fact]
    public void TryReplaceSelection_RegexAndWholeWords_RespectsOptions()
    {
        var doc = new TextDocument("foo123 bar456");

        var replaced = SearchReplaceHelper.TryReplaceSelection(
            doc, 0, 6, @"([a-z]+)(\d+)", "$2-$1", matchCase: true, wholeWords: true, useRegex: true, out var error);

        Assert.Null(error);
        Assert.True(replaced);
        Assert.Equal("123-foo bar456", doc.Text);
    }

    [Fact]
    public void TryReplaceSelection_WholeWordsMismatch_ReturnsFalse()
    {
        var doc = new TextDocument("catalog");

        var replaced = SearchReplaceHelper.TryReplaceSelection(
            doc, 0, 3, "cat", "dog", matchCase: false, wholeWords: true, useRegex: false, out var error);

        Assert.Null(error);
        Assert.False(replaced);
        Assert.Equal("catalog", doc.Text);
    }
}
