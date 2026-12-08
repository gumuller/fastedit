using FastEdit.Helpers;

namespace FastEdit.Tests;

public class HexDataInspectorTests
{
    [Fact]
    public void Format_MultiByteBuffer_IncludesNumericAndTextRepresentations()
    {
        byte[] bytes = [0x41, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

        var text = HexDataInspector.Format(0x10, bytes, selectionLength: 4);

        Assert.Contains("0x00000010", text);
        Assert.Contains("[4 bytes]", text);
        Assert.Contains("UInt8: 65", text);
        Assert.Contains("Int16: 65", text);
        Assert.Contains("Int32: 65", text);
        Assert.Contains("Int64: 65", text);
        Assert.Contains("'A'", text);
    }

    [Fact]
    public void Format_EmptyOrNegativeOffset_ReturnsPromptText()
    {
        Assert.Contains("Select a byte", HexDataInspector.Format(-1, Array.Empty<byte>()));
    }
}
