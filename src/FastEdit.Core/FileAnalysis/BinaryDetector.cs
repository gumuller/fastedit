using System.Diagnostics;

namespace FastEdit.Core.FileAnalysis;

public class BinaryDetector
{
    private const int SampleSize = 8192;
    private const double BinaryThreshold = 0.30;

    private static readonly (byte[] Magic, string MimeType)[] MagicBytes =
    [
        // Images
        (new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "image/png"),
        (new byte[] { 0xFF, 0xD8, 0xFF }, "image/jpeg"),
        (new byte[] { 0x47, 0x49, 0x46, 0x38, 0x37, 0x61 }, "image/gif"),
        (new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, "image/gif"),
        (new byte[] { 0x00, 0x00, 0x01, 0x00 }, "image/x-icon"),

        // Archives
        (new byte[] { 0x50, 0x4B, 0x03, 0x04 }, "application/zip"),
        (new byte[] { 0x50, 0x4B, 0x05, 0x06 }, "application/zip"),
        (new byte[] { 0x1F, 0x8B }, "application/gzip"),
        (new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07 }, "application/x-rar"),
        (new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }, "application/x-7z"),
        (new byte[] { 0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00 }, "application/x-xz"),
        (new byte[] { 0x42, 0x5A, 0x68 }, "application/x-bzip2"),

        // Executables
        (new byte[] { 0x7F, 0x45, 0x4C, 0x46 }, "application/x-elf"),
        (new byte[] { 0xFE, 0xED, 0xFA, 0xCE }, "application/x-mach-binary"),
        (new byte[] { 0xFE, 0xED, 0xFA, 0xCF }, "application/x-mach-binary"),
        (new byte[] { 0xCA, 0xFE, 0xBA, 0xBE }, "application/java-vm"),

        // Documents
        (new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D }, "application/pdf"),
        (new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }, "application/msword"),

        // Media
        (new byte[] { 0xFF, 0xFB }, "audio/mpeg"),

        // Database ("SQLite format 3\0")
        (new byte[] { 0x53, 0x51, 0x4C, 0x69, 0x74, 0x65, 0x20, 0x66, 0x6F, 0x72, 0x6D, 0x61, 0x74, 0x20, 0x33, 0x00 }, "application/x-sqlite3"),

        // Fonts
        (new byte[] { 0x00, 0x01, 0x00, 0x00 }, "font/ttf"),
        (new byte[] { 0x4F, 0x54, 0x54, 0x4F }, "font/otf"),
        (new byte[] { 0x77, 0x4F, 0x46, 0x46 }, "font/woff"),
        (new byte[] { 0x77, 0x4F, 0x46, 0x32 }, "font/woff2"),
    ];

    // Check 4-byte BOMs before 2-byte prefixes so UTF-32 LE (FF FE 00 00) isn't matched as UTF-16 LE (FF FE).
    private static readonly (byte[] Bom, string Encoding)[] TextBOMs =
    [
        (new byte[] { 0xFF, 0xFE, 0x00, 0x00 }, "UTF-32 LE"),
        (new byte[] { 0x00, 0x00, 0xFE, 0xFF }, "UTF-32 BE"),
        (new byte[] { 0xEF, 0xBB, 0xBF }, "UTF-8"),
        (new byte[] { 0xFF, 0xFE }, "UTF-16 LE"),
        (new byte[] { 0xFE, 0xFF }, "UTF-16 BE"),
    ];

    public async Task<bool> IsBinaryFileAsync(string filePath)
    {
        var result = await AnalyzeFileAsync(filePath);
        return result.IsBinary;
    }

    public async Task<BinaryAnalysisResult> AnalyzeFileAsync(string filePath)
    {
        try
        {
            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: SampleSize,
                useAsync: true);

            var streamLength = stream.Length;
            var buffer = new byte[(int)Math.Min(SampleSize, streamLength)];
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(totalRead));
                if (read == 0)
                    break;
                totalRead += read;
            }

            if (totalRead == 0)
            {
                return new BinaryAnalysisResult
                {
                    IsBinary = false,
                    Reason = BinaryDetectionReason.EmptyFile,
                    Confidence = 1.0
                };
            }

            if (totalRead < buffer.Length)
            {
                Array.Resize(ref buffer, totalRead);
            }

            var sampleCoversEntireFile = totalRead >= streamLength;
            return AnalyzeBuffer(buffer, sampleCoversEntireFile);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Failed to analyze file '{0}': {1}", filePath, ex.Message);
            return new BinaryAnalysisResult
            {
                IsBinary = true,
                Confidence = 0.5
            };
        }
    }

    private static BinaryAnalysisResult AnalyzeBuffer(byte[] buffer, bool sampleCoversEntireFile)
    {
        var result = new BinaryAnalysisResult();

        // Check for text BOMs (longest first)
        foreach (var (bom, encoding) in TextBOMs)
        {
            if (StartsWith(buffer, bom))
            {
                result.IsBinary = false;
                result.Reason = BinaryDetectionReason.TextEncodingDetected;
                result.DetectedEncoding = encoding;
                result.Confidence = 0.99;
                return result;
            }
        }

        // Check magic bytes
        if (TryDetectMagicMimeType(buffer, out var mimeType))
        {
            result.IsBinary = true;
            result.Reason = BinaryDetectionReason.MagicBytesMatch;
            result.DetectedMimeType = mimeType;
            result.Confidence = 0.99;
            return result;
        }

        // Statistical analysis
        var stats = AnalyzeByteStatistics(buffer);

        if (stats.NullByteCount > 0)
        {
            if (IsLikelyUtf16(buffer))
            {
                result.IsBinary = false;
                result.Reason = BinaryDetectionReason.TextEncodingDetected;
                result.DetectedEncoding = "UTF-16";
                result.Confidence = 0.85;
                return result;
            }

            result.IsBinary = true;
            result.Reason = BinaryDetectionReason.NullBytesDetected;
            result.Confidence = 0.95;
            return result;
        }

        if (stats.NonPrintableRatio > BinaryThreshold)
        {
            result.IsBinary = true;
            result.Reason = BinaryDetectionReason.HighNonPrintableRatio;
            result.Confidence = 0.80 + (stats.NonPrintableRatio * 0.2);
            return result;
        }

        result.IsBinary = false;
        result.Reason = BinaryDetectionReason.TextEncodingDetected;
        result.DetectedEncoding = DetectTextEncoding(buffer, sampleCoversEntireFile);
        result.Confidence = 1.0 - stats.NonPrintableRatio;
        return result;
    }

    private static bool TryDetectMagicMimeType(byte[] buffer, out string? mimeType)
    {
        foreach (var (magic, detectedMime) in MagicBytes)
        {
            if (StartsWith(buffer, magic))
            {
                mimeType = detectedMime;
                return true;
            }
        }

        // Valid BMP headers start with "BM", are >= 14 bytes, and have 4 zero reserved bytes at offsets 6..9.
        if (buffer.Length >= 14 &&
            buffer[0] == 0x42 && buffer[1] == 0x4D &&
            buffer[6] == 0x00 && buffer[7] == 0x00 && buffer[8] == 0x00 && buffer[9] == 0x00)
        {
            mimeType = "image/bmp";
            return true;
        }

        // DOS/PE executables start with "MZ" and have binary header fields (null bytes or PE signature at e_lfanew).
        if (buffer.Length >= 64 && buffer[0] == 0x4D && buffer[1] == 0x5A)
        {
            var peOffset = BitConverter.ToInt32(buffer, 60);
            var hasPeSignature = peOffset >= 64 &&
                                 peOffset + 4 <= buffer.Length &&
                                 buffer[peOffset] == 0x50 &&
                                 buffer[peOffset + 1] == 0x45 &&
                                 buffer[peOffset + 2] == 0x00 &&
                                 buffer[peOffset + 3] == 0x00;
            if (hasPeSignature || Array.IndexOf(buffer, (byte)0x00, 0, Math.Min(buffer.Length, 64)) >= 0)
            {
                mimeType = "application/x-msdownload";
                return true;
            }
        }

        // ID3v2 header: "ID3" followed by version bytes < 0xFF and synchsafe size bytes < 0x80.
        if (buffer.Length >= 10 &&
            buffer[0] == 0x49 && buffer[1] == 0x44 && buffer[2] == 0x33 &&
            buffer[3] < 0xFF && buffer[4] < 0xFF &&
            (buffer[6] & 0x80) == 0 && (buffer[7] & 0x80) == 0 &&
            (buffer[8] & 0x80) == 0 && (buffer[9] & 0x80) == 0 &&
            buffer[3] <= 4)
        {
            mimeType = "audio/mpeg";
            return true;
        }

        mimeType = null;
        return false;
    }

    private static bool StartsWith(byte[] buffer, byte[] prefix)
    {
        if (buffer.Length < prefix.Length)
            return false;

        for (int i = 0; i < prefix.Length; i++)
        {
            if (buffer[i] != prefix[i])
                return false;
        }
        return true;
    }

    private record ByteStatistics(
        int NullByteCount,
        int ControlCharCount,
        int PrintableCount,
        double NonPrintableRatio);

    private static ByteStatistics AnalyzeByteStatistics(byte[] data)
    {
        int nullCount = 0;
        int controlCount = 0;
        int printableCount = 0;

        foreach (var b in data)
        {
            if (b == 0x00)
                nullCount++;
            else if (b < 0x20 && b != 0x09 && b != 0x0A && b != 0x0D)
                controlCount++;
            else if (b >= 0x20 && b < 0x7F)
                printableCount++;
            else if (b >= 0x80)
                printableCount++;
        }

        var totalNonPrintable = nullCount + controlCount;
        var ratio = data.Length > 0 ? (double)totalNonPrintable / data.Length : 0;

        return new ByteStatistics(nullCount, controlCount, printableCount, ratio);
    }

    private static bool IsLikelyUtf16(byte[] data)
    {
        if (data.Length < 4) return false;

        int lePattern = 0;
        int bePattern = 0;

        for (int i = 0; i < data.Length - 1; i += 2)
        {
            if (data[i] >= 0x20 && data[i] < 0x7F && data[i + 1] == 0x00)
                lePattern++;
            if (data[i] == 0x00 && data[i + 1] >= 0x20 && data[i + 1] < 0x7F)
                bePattern++;
        }

        var pairCount = data.Length / 2;
        return lePattern > pairCount * 0.5 || bePattern > pairCount * 0.5;
    }

    private static string DetectTextEncoding(byte[] data, bool sampleCoversEntireFile)
    {
        if (IsValidUtf8(data, sampleCoversEntireFile))
            return "UTF-8";
        return "Windows-1252";
    }

    private static bool IsValidUtf8(byte[] data, bool sampleCoversEntireFile)
    {
        int i = 0;
        while (i < data.Length)
        {
            byte b = data[i];
            if (b < 0x80)
            {
                i++;
                continue;
            }

            int continuationBytes;
            if (b >= 0xC2 && b <= 0xDF) continuationBytes = 1;
            else if (b >= 0xE0 && b <= 0xEF) continuationBytes = 2;
            else if (b >= 0xF0 && b <= 0xF4) continuationBytes = 3;
            else return false;

            if (i + continuationBytes >= data.Length)
            {
                if (sampleCoversEntireFile)
                    return false;

                for (int j = 1; i + j < data.Length; j++)
                {
                    if ((data[i + j] & 0xC0) != 0x80)
                        return false;
                }
                return true;
            }

            for (int j = 1; j <= continuationBytes; j++)
            {
                if ((data[i + j] & 0xC0) != 0x80)
                    return false;
            }

            i += continuationBytes + 1;
        }
        return true;
    }
}
