using System.IO;
using FastEdit.Core.FileAnalysis;

namespace FastEdit.Tests;

public class BinaryDetectorTests
{
    private readonly BinaryDetector _detector = new();

    [Fact]
    public async Task IsBinaryFileAsync_Returns_False_For_Text_File()
    {
        var path = CreateTempFile("Hello, this is a plain text file.\nLine 2\nLine 3");
        try
        {
            Assert.False(await _detector.IsBinaryFileAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task IsBinaryFileAsync_Returns_True_For_Binary_File()
    {
        var bytes = new byte[256];
        for (int i = 0; i < 256; i++) bytes[i] = (byte)i;
        var path = CreateTempBinaryFile(bytes);
        try
        {
            Assert.True(await _detector.IsBinaryFileAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task IsBinaryFileAsync_Returns_True_For_Null_Bytes()
    {
        var bytes = new byte[] { 0x48, 0x65, 0x6C, 0x00, 0x6C, 0x6F }; // "Hel\0lo"
        var path = CreateTempBinaryFile(bytes);
        try
        {
            Assert.True(await _detector.IsBinaryFileAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task AnalyzeFileAsync_Returns_Analysis_Result()
    {
        var path = CreateTempFile("Simple text content");
        try
        {
            var result = await _detector.AnalyzeFileAsync(path);

            Assert.False(result.IsBinary);
            Assert.NotNull(result.DetectedEncoding);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task AnalyzeFileAsync_Detects_UTF8()
    {
        var path = CreateTempFile("Hello World — UTF-8 text with special chars: é à ü");
        try
        {
            var result = await _detector.AnalyzeFileAsync(path);

            Assert.False(result.IsBinary);
            Assert.Contains("UTF", result.DetectedEncoding ?? "", StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task IsBinaryFileAsync_Handles_Empty_File()
    {
        var path = CreateTempFile("");
        try
        {
            // Empty file should not be binary
            Assert.False(await _detector.IsBinaryFileAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task IsBinaryFileAsync_Handles_Small_Text_File()
    {
        var path = CreateTempFile("Hi");
        try
        {
            Assert.False(await _detector.IsBinaryFileAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task AnalyzeFileAsync_Binary_File_Has_No_Text_Encoding()
    {
        var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var path = CreateTempBinaryFile(bytes);
        try
        {
            var result = await _detector.AnalyzeFileAsync(path);
            Assert.True(result.IsBinary);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task AnalyzeFileAsync_UnreadableFile_LogsWarningAndReturnsConservativeBinaryResult()
    {
        using var trace = new TraceCapture();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.missing");

        var result = await _detector.AnalyzeFileAsync(path);
        System.Diagnostics.Trace.Flush();

        Assert.True(result.IsBinary);
        Assert.Equal(0.5, result.Confidence);
        Assert.Contains("Failed to analyze file", trace.Messages);
        Assert.Contains(path, trace.Messages);
    }

    [Fact]
    public async Task AnalyzeFileAsync_DetectsUtf32LeBomBeforeUtf16Le()
    {
        var bytes = new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x41, 0x00, 0x00, 0x00 };
        var path = CreateTempBinaryFile(bytes);
        try
        {
            var result = await _detector.AnalyzeFileAsync(path);

            Assert.False(result.IsBinary);
            Assert.Equal("UTF-32 LE", result.DetectedEncoding);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task AnalyzeFileAsync_PlainTextStartingWithBMOrMZ_IsNotBinary()
    {
        var bmPath = CreateTempFile("BM25 ranking algorithm notes\nLine 2");
        var mzPath = CreateTempFile("MZ header discussion in plain markdown text\n");
        try
        {
            Assert.False(await _detector.IsBinaryFileAsync(bmPath));
            Assert.False(await _detector.IsBinaryFileAsync(mzPath));
        }
        finally
        {
            File.Delete(bmPath);
            File.Delete(mzPath);
        }
    }

    [Fact]
    public async Task AnalyzeFileAsync_OpenFileWithSharedWriter_StillDetectsText()
    {
        var path = CreateTempFile("Active log entry line 1\r\n");
        try
        {
            using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            var result = await _detector.AnalyzeFileAsync(path);

            Assert.False(result.IsBinary);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task AnalyzeFileAsync_Utf8SequenceCrossingSampleBoundary_RemainsUtf8()
    {
        var content = new string('a', 8191) + "é trailing text";
        var path = CreateTempBinaryFile(System.Text.Encoding.UTF8.GetBytes(content));
        try
        {
            var result = await _detector.AnalyzeFileAsync(path);

            Assert.False(result.IsBinary);
            Assert.Equal("UTF-8", result.DetectedEncoding);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task AnalyzeFileAsync_InvalidUtf8Text_DoesNotReportAscii()
    {
        var path = CreateTempBinaryFile([0x48, 0xE9, 0x6C, 0x6C, 0x6F]); // Windows-1252 "Héllo"
        try
        {
            var result = await _detector.AnalyzeFileAsync(path);

            Assert.False(result.IsBinary);
            Assert.Equal("Windows-1252", result.DetectedEncoding);
        }
        finally { File.Delete(path); }
    }

    private static string CreateTempFile(string content)
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, content);
        return path;
    }

    private static string CreateTempBinaryFile(byte[] content)
    {
        var path = Path.GetTempFileName();
        File.WriteAllBytes(path, content);
        return path;
    }
}
