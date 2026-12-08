using FastEdit.Helpers;

namespace FastEdit.Tests;

public class IndentDetectorTests
{
    [Fact]
    public void Detect_EmptyText_DefaultsToFourSpaces()
    {
        var result = IndentDetector.Detect("");

        Assert.False(result.UseTabs);
        Assert.Equal(4, result.IndentSize);
    }

    [Fact]
    public void Detect_TabIndentedText_ReturnsTabs()
    {
        var result = IndentDetector.Detect("root\n\tchild\n\t\tgrandchild");

        Assert.True(result.UseTabs);
        Assert.Equal(4, result.IndentSize);
    }

    [Fact]
    public void Detect_SpaceIndentedText_ReturnsMostCommonIndentSize()
    {
        var result = IndentDetector.Detect("root\n  child\n    grandchild\n  sibling");

        Assert.False(result.UseTabs);
        Assert.Equal(2, result.IndentSize);
    }

    [Fact]
    public void Detect_EmptyOrUnindentedText_UsesConfiguredDefaults()
    {
        var emptyResult = IndentDetector.Detect("", defaultUseTabs: true, defaultIndentSize: 2);
        var flatResult = IndentDetector.Detect("line1\nline2", defaultUseTabs: false, defaultIndentSize: 2);

        Assert.True(emptyResult.UseTabs);
        Assert.Equal(2, emptyResult.IndentSize);
        Assert.False(flatResult.UseTabs);
        Assert.Equal(2, flatResult.IndentSize);
    }
}
