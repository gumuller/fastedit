using System.Buffers.Binary;
using System.Text;

namespace FastEdit.Helpers;

public static class HexDataInspector
{
    public static string Format(long offset, ReadOnlySpan<byte> bytes, int selectionLength = 1)
    {
        if (bytes.IsEmpty || offset < 0)
            return "Select a byte to inspect values";

        var parts = new List<string>(8)
        {
            selectionLength > 1
                ? $"Offset: 0x{offset:X8} ({offset:N0}) [{selectionLength:N0} bytes]"
                : $"Offset: 0x{offset:X8} ({offset:N0})",
            $"UInt8: {bytes[0]}",
            $"Int8: {(sbyte)bytes[0]}"
        };

        if (bytes.Length >= 2)
        {
            var i16 = BinaryPrimitives.ReadInt16LittleEndian(bytes);
            var u16 = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
            parts.Add($"Int16: {i16} (U:{u16})");
        }

        if (bytes.Length >= 4)
        {
            var i32 = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            var f32 = BinaryPrimitives.ReadSingleLittleEndian(bytes);
            parts.Add($"Int32: {i32}");
            if (float.IsFinite(f32))
                parts.Add($"Float: {f32:G6}");
        }

        if (bytes.Length >= 8)
        {
            var i64 = BinaryPrimitives.ReadInt64LittleEndian(bytes);
            parts.Add($"Int64: {i64}");
        }

        var charPreview = FormatCharPreview(bytes);
        if (!string.IsNullOrEmpty(charPreview))
            parts.Add($"Text: {charPreview}");

        return string.Join("  |  ", parts);
    }

    private static string FormatCharPreview(ReadOnlySpan<byte> bytes)
    {
        var take = Math.Min(bytes.Length, 4);
        if (bytes[0] >= 0x20 && bytes[0] < 0x7F)
            return $"'{(char)bytes[0]}'";

        try
        {
            var decoded = Encoding.UTF8.GetString(bytes.Slice(0, take));
            if (decoded.Length > 0 && !char.IsControl(decoded[0]) && decoded[0] != '\uFFFD')
                return $"'{decoded[0]}'";
        }
        catch
        {
            // Not valid UTF-8
        }

        return $"0x{bytes[0]:X2}";
    }
}
