using System;
using System.IO;
using System.Text;
using System.Text.Unicode;

namespace TsSharp.Baselines.Infrastructure;

/// <summary>
/// Reading text files exactly as tsgo's vfs does (vfs/internal/internal.go: ReadFile/decodeBytes), but producing a
/// UTF-16 string: a UTF-16 BOM (FF FE / FE FF) decodes the rest as UTF-16 (unpaired surrogates become U+FFFD, a
/// trailing odd byte is dropped, like Go's utf16.Decode/binary.Read); a UTF-8 BOM is stripped; everything else is
/// UTF-8. Go keeps invalid UTF-8 bytes in its strings and its decoder reads each such byte as one U+FFFD, so we
/// decode every invalid byte to one U+FFFD (not .NET's "maximal subpart" rule). This keeps UTF-16 positions equal
/// to tsgo's converted positions.
/// </summary>
internal static class GoText
{
    public static string ReadFile(string path) => Decode(File.ReadAllBytes(path));

    public static string Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length == 0) return "";
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return DecodeUtf16(b[2..], littleEndian: true);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return DecodeUtf16(b[2..], littleEndian: false);
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) b = b[3..];
        return DecodeUtf8(b);
    }

    public static string DecodeUtf8(ReadOnlySpan<byte> b)
    {
        if (Utf8.IsValid(b)) return Encoding.UTF8.GetString(b);
        var sb = new StringBuilder(b.Length);
        int i = 0;
        while (i < b.Length)
        {
            int size = DecodeRune(b[i..], out int rune);
            if (rune < 0x10000) sb.Append((char)rune);
            else sb.Append(char.ConvertFromUtf32(rune));
            i += size;
        }
        return sb.ToString();
    }

    /// <summary>Go's utf8.DecodeRune: returns (U+FFFD, 1) for any invalid or truncated sequence.</summary>
    public static int DecodeRune(ReadOnlySpan<byte> p, out int rune)
    {
        const int RuneError = 0xFFFD;
        byte b0 = p[0];
        if (b0 < 0x80) { rune = b0; return 1; }
        int need;
        int min;
        int r;
        if (b0 >= 0xC2 && b0 <= 0xDF) { need = 1; min = 0x80; r = b0 & 0x1F; }
        else if (b0 >= 0xE0 && b0 <= 0xEF) { need = 2; min = 0x800; r = b0 & 0x0F; }
        else if (b0 >= 0xF0 && b0 <= 0xF4) { need = 3; min = 0x10000; r = b0 & 0x07; }
        else { rune = RuneError; return 1; }
        if (p.Length <= need) { rune = RuneError; return 1; }
        for (int k = 1; k <= need; k++)
        {
            byte c = p[k];
            if ((c & 0xC0) != 0x80) { rune = RuneError; return 1; }
            r = (r << 6) | (c & 0x3F);
        }
        if (r < min || r > 0x10FFFF || (r >= 0xD800 && r <= 0xDFFF)) { rune = RuneError; return 1; }
        rune = r;
        return need + 1;
    }

    private static string DecodeUtf16(ReadOnlySpan<byte> b, bool littleEndian)
    {
        int n = b.Length / 2;
        var units = new char[n];
        for (int i = 0; i < n; i++)
        {
            units[i] = littleEndian ? (char)(b[2 * i] | (b[2 * i + 1] << 8)) : (char)((b[2 * i] << 8) | b[2 * i + 1]);
        }
        // utf16.Decode: unpaired surrogates become U+FFFD.
        var sb = new StringBuilder(n);
        for (int i = 0; i < n; i++)
        {
            char c = units[i];
            if (char.IsHighSurrogate(c) && i + 1 < n && char.IsLowSurrogate(units[i + 1]))
            {
                sb.Append(c).Append(units[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(c)) sb.Append('\uFFFD');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Go's strings.TrimSpace (unicode.IsSpace == .NET char.IsWhiteSpace for every BMP code point).</summary>
    public static string TrimSpace(string s) => s.Trim();

    /// <summary>Encodes a string to the UTF-8 bytes Go would hold for it.</summary>
    public static byte[] ToUtf8(string s) => Encoding.UTF8.GetBytes(s);
}
