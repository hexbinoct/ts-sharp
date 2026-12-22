// Helpers for the Go fmt verbs that the execute packages use (%v, %-*s, %*s) and UTF-8 lengths.
#nullable disable
using System;
using System.Globalization;
using System.Text;

namespace TsSharp.Execute;

internal static class GoFmt
{
    /// <summary>Go: <c>len(s)</c> on a string (UTF-8 bytes).</summary>
    internal static int Utf8Len(string s) => Encoding.UTF8.GetByteCount(s);

    /// <summary>Number of runes (code points) in <paramref name="s"/>, which is what fmt widths count.</summary>
    internal static int RuneCount(string s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
            }
            n++;
        }
        return n;
    }

    /// <summary>Go: <c>fmt.Sprintf("%-*s", width, s)</c>.</summary>
    internal static string PadRightRunes(string s, int width)
    {
        int n = RuneCount(s);
        return n >= Math.Abs(width) ? s : s + new string(' ', Math.Abs(width) - n);
    }

    /// <summary>Go: <c>fmt.Sprintf("%*s", width, s)</c> (a negative width left-justifies).</summary>
    internal static string PadLeftRunes(string s, int width)
    {
        if (width < 0)
        {
            return PadRightRunes(s, -width);
        }
        int n = RuneCount(s);
        return n >= width ? s : new string(' ', width - n) + s;
    }

    /// <summary>Go: <c>fmt.Sprint(v)</c> / <c>%v</c> for the scalar values the execute packages format.</summary>
    internal static string FormatV(object value) => value switch
    {
        null => "<nil>",
        string s => s,
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        Enum e => Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
