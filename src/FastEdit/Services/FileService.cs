using System.IO;
using System.Text;
using FastEdit.Services.Interfaces;

namespace FastEdit.Services;

public class FileService : IFileService
{
    private const int EncodingDetectionSampleSize = 4096;

    public async Task<string> ReadAllTextAsync(string filePath)
    {
        return await File.ReadAllTextAsync(filePath);
    }

    public async Task WriteAllTextAsync(string filePath, string content)
    {
        await File.WriteAllTextAsync(filePath, content);
    }

    public async Task<FileReadResult> ReadFileWithEncodingAsync(string filePath)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 81920,
            useAsync: true);

        var sampleLength = (int)Math.Min(EncodingDetectionSampleSize, stream.Length);
        var sample = new byte[sampleLength];
        var bytesRead = sampleLength == 0
            ? 0
            : await ReadSampleAsync(stream, sample);

        var sampleCoversEntireFile = bytesRead == stream.Length;
        var (encoding, hasBom) = DetectEncoding(sample.AsSpan(0, bytesRead), sampleCoversEntireFile);
        stream.Position = hasBom ? encoding.GetPreamble().Length : 0;

        using var reader = new StreamReader(
            stream,
            encoding,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 81920,
            leaveOpen: false);

        var content = await reader.ReadToEndAsync();
        return new FileReadResult(content, encoding, hasBom);
    }

    private static async Task<int> ReadSampleAsync(Stream stream, byte[] sample)
    {
        var totalRead = 0;
        while (totalRead < sample.Length)
        {
            var read = await stream.ReadAsync(sample.AsMemory(totalRead));
            if (read == 0)
                break;

            totalRead += read;
        }

        return totalRead;
    }

    public async Task WriteFileWithEncodingAsync(string filePath, string content, Encoding encoding, bool writeBom)
    {
        var encodingToUse = writeBom ? encoding : GetEncodingWithoutBom(encoding);
        var fullPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(fullPath);

        // Fall back to direct write if there is no directory or if target is a reparse point (preserve symlink target).
        if (string.IsNullOrEmpty(directory) ||
            (File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0))
        {
            await File.WriteAllTextAsync(fullPath, content, encodingToUse);
            return;
        }

        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            await using (var writer = new StreamWriter(stream, encodingToUse, bufferSize: 81920, leaveOpen: true))
            {
                await writer.WriteAsync(content);
                await writer.FlushAsync();
                stream.Flush(flushToDisk: true);
            }

            await CommitTempFileAsync(tempPath, fullPath);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private static async Task CommitTempFileAsync(string tempPath, string fullPath)
    {
        const int maxAttempts = 8;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(fullPath))
                    File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                else
                    File.Move(tempPath, fullPath, overwrite: true);
                return;
            }
            catch (IOException ex) when (attempt < maxAttempts - 1 && IsRetryableReplaceError(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(15 * (attempt + 1)));
            }
            catch (IOException ex) when (IsRetryableReplaceError(ex) && File.Exists(tempPath))
            {
                // Final fallback to atomic rename overwrite when Defender transiently blocks ReplaceFile's delete step
                File.Move(tempPath, fullPath, overwrite: true);
                return;
            }
        }
    }

    private static bool IsRetryableReplaceError(IOException exception)
    {
        var errorCode = exception.HResult & 0xFFFF;
        return errorCode is 5 or 32 or 33 or 1175;
    }

    private static (Encoding encoding, bool hasBom) DetectEncoding(ReadOnlySpan<byte> bytes, bool sampleCoversEntireFile)
    {
        if (bytes.Length == 0)
            return (new UTF8Encoding(false), false);

        // Check 4-byte BOMs before 2-byte prefixes
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            return (Encoding.UTF32, true);

        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            return (new UTF32Encoding(bigEndian: true, byteOrderMark: true), true);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (new UTF8Encoding(true), true);

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode, true); // UTF-16 LE

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (Encoding.BigEndianUnicode, true); // UTF-16 BE

        // Detect BOM-less UTF-16 LE/BE before UTF-8 (which treats 0x00 as valid ASCII)
        if (TryDetectBomlessUtf16(bytes, out var utf16Encoding))
            return (utf16Encoding, false);

        // Check if valid UTF-8
        if (IsValidUtf8(bytes, sampleCoversEntireFile))
            return (new UTF8Encoding(false), false);

        // Fallback to system default (Windows-1252 on Windows)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return (Encoding.GetEncoding(1252), false);
    }

    private static bool TryDetectBomlessUtf16(ReadOnlySpan<byte> bytes, out Encoding encoding)
    {
        encoding = Encoding.UTF8;
        if (bytes.Length < 4 || (bytes.Length % 2) != 0)
            return false;

        int lePattern = 0;
        int bePattern = 0;
        int nullBytes = 0;
        for (int i = 0; i < bytes.Length - 1; i += 2)
        {
            byte first = bytes[i];
            byte second = bytes[i + 1];
            if (first == 0x00) nullBytes++;
            if (second == 0x00) nullBytes++;

            if ((first is >= 0x20 and < 0x7F or 0x09 or 0x0A or 0x0D) && second == 0x00)
                lePattern++;
            else if (first == 0x00 && (second is >= 0x20 and < 0x7F or 0x09 or 0x0A or 0x0D))
                bePattern++;
        }

        if (nullBytes == 0)
            return false;

        int pairCount = bytes.Length / 2;
        if (lePattern > pairCount * 0.5 && lePattern > bePattern)
        {
            encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: false);
            return true;
        }

        if (bePattern > pairCount * 0.5 && bePattern > lePattern)
        {
            encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: false);
            return true;
        }

        return false;
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> bytes, bool sampleCoversEntireFile)
    {
        int i = 0;
        while (i < bytes.Length)
        {
            byte b = bytes[i];
            int continuationBytes;

            if (b <= 0x7F) { i++; continue; }
            else if (b >= 0xC2 && b <= 0xDF) { continuationBytes = 1; }
            else if (b >= 0xE0 && b <= 0xEF) { continuationBytes = 2; }
            else if (b >= 0xF0 && b <= 0xF4) { continuationBytes = 3; }
            else return false; // Invalid UTF-8 lead byte

            if (i + continuationBytes >= bytes.Length)
                return !sampleCoversEntireFile;

            for (int j = 1; j <= continuationBytes; j++)
            {
                if ((bytes[i + j] & 0xC0) != 0x80) return false;
            }

            i += continuationBytes + 1;
        }

        // Pure ASCII is also valid UTF-8, treat as UTF-8
        return true;
    }

    private static Encoding GetEncodingWithoutBom(Encoding encoding)
    {
        if (encoding is UTF8Encoding)
            return new UTF8Encoding(false);
        if (encoding is UnicodeEncoding)
            return new UnicodeEncoding(bigEndian: encoding.CodePage == 1201, byteOrderMark: false);
        if (encoding is UTF32Encoding)
            return new UTF32Encoding(bigEndian: encoding.CodePage == 12001, byteOrderMark: false);
        return encoding;
    }
}
