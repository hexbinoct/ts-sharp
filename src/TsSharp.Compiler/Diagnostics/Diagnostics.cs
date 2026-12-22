// Ported from TypeScript v7.1.2: tsc/internal/diagnostics/diagnostics.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Namespace: Go package `diagnostics` maps to TsSharp.DiagnosticMessages (NOT TsSharp.Diagnostics): a namespace that
// shares its last segment with the class `Diagnostics` would capture the unqualified name `Diagnostics` inside every
// TsSharp.* namespace. With this name, `Diagnostics.X_0_expected` reads exactly like Go's `diagnostics.X_0_expected`.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using TsSharp.Localization;
using TsSharp.XTextLanguage;

namespace TsSharp.DiagnosticMessages;

// Go: `type Category int32` with iota constants CategoryWarning..CategoryMessage.
public enum Category
{
    Warning = 0,
    Error = 1,
    Suggestion = 2,
    Message = 3,
}

public static class CategoryExtensions
{
    extension(Category category)
    {
        // Go: func (category Category) Name() string
        public string Name() => category switch
        {
            Category.Warning => "warning",
            Category.Error => "error",
            Category.Suggestion => "suggestion",
            Category.Message => "message",
            _ => throw new InvalidOperationException("Unhandled diagnostic category"),
        };

        // Ported from TypeScript v7.1.2: tsc/internal/diagnostics/stringer_generated.go
        // Go: func (i Category) String() string — the stringer output, e.g. "CategoryError", "Category(7)".
        // Named String() (not ToString) because an extension cannot override Enum.ToString().
        public string String() => category switch
        {
            Category.Warning => "CategoryWarning",
            Category.Error => "CategoryError",
            Category.Suggestion => "CategorySuggestion",
            Category.Message => "CategoryMessage",
            _ => "Category(" + ((int)category).ToString(CultureInfo.InvariantCulture) + ")",
        };
    }
}

// Go: `type Key string` → plain `string` in C#.

public sealed class Message
{
    private readonly int _code;
    private readonly Category _category;
    private readonly string _key;
    private readonly string _text;
    private readonly bool _reportsUnnecessary;
    private readonly bool _elidedInCompatibilityPyramid;
    private readonly bool _reportsDeprecated;

    // Go builds Messages with struct literals (fields are unexported); only the generated table and
    // NewAdHocMessage create them, so the constructor is internal.
    internal Message(int code, Category category, string key, string text,
        bool reportsUnnecessary = false, bool elidedInCompatibilityPyramid = false, bool reportsDeprecated = false)
    {
        _code = code;
        _category = category;
        _key = key;
        _text = text;
        _reportsUnnecessary = reportsUnnecessary;
        _elidedInCompatibilityPyramid = elidedInCompatibilityPyramid;
        _reportsDeprecated = reportsDeprecated;
    }

    public int Code() => _code;
    public Category Category() => _category;
    public string Key() => _key;
    public bool ReportsUnnecessary() => _reportsUnnecessary;
    public bool ElidedInCompatibilityPyramid() => _elidedInCompatibilityPyramid;
    public bool ReportsDeprecated() => _reportsDeprecated;

    // Go: String() — "For debugging only." Returns the (English) message text.
    public override string ToString() => _text;

    internal string Text => _text;

    public string Localize(Locale locale, params ReadOnlySpan<object?> args) =>
        DiagnosticsUtil.Localize(locale, this, "", DiagnosticsUtil.StringifyArgs(args));
}

public static partial class DiagnosticsUtil
{
    // Most diagnostics carry a message pointer, so only build the lookup when a key is used.
    // Go: var messagesByKey = sync.OnceValue(...) — the nested class's type initializer gives the same
    // lazy, thread-safe, run-once semantics.
    private static class MessagesByKey
    {
        internal static readonly Dictionary<string, Message> Value = Build();

        private static Dictionary<string, Message> Build()
        {
            Message[] all = Diagnostics.CreateAllMessages();
            var messages = new Dictionary<string, Message>(all.Length, StringComparer.Ordinal);
            foreach (Message message in all)
            {
                messages[message.Key()] = message;
            }
            return messages;
        }
    }

    internal static Message? KeyToMessage(string key) =>
        MessagesByKey.Value.TryGetValue(key, out Message? message) ? message : null;

    public static string Localize(Locale locale, Message? message, string key, params ReadOnlySpan<string> args)
    {
        message ??= KeyToMessage(key);
        if (message is null)
        {
            throw new InvalidOperationException("Unknown diagnostic message: " + key);
        }

        string text = message.Text;
        IReadOnlyDictionary<string, string>? localizedMessages = GetLocalizedMessages(locale);
        if (localizedMessages is not null && localizedMessages.TryGetValue(message.Key(), out string? localized))
        {
            text = localized;
        }

        return Format(text, args);
    }

    // Go: var localizedMessagesCache sync.Map // map[language.Tag]map[Key]string
    private static readonly ConcurrentDictionary<Locale, Dictionary<string, string>?> LocalizedMessagesCache = new();

    // Go: func getLocalizedMessages(loc language.Tag) map[Key]string — the translation table the matcher picks for
    // loc (loc_generated.go), or null for English, und and locales without a match of at least Low confidence.
    internal static IReadOnlyDictionary<string, string>? GetLocalizedMessages(Locale loc)
    {
        if (loc == Locale.Default)
        {
            return null;
        }

        // Check cache first
        if (LocalizedMessagesCache.TryGetValue(loc, out Dictionary<string, string>? cached))
        {
            return cached;
        }

        Dictionary<string, string>? messages = null;

        (int index, Confidence confidence) = LocaleTagMatcher.Match(loc.Tag);
        Lazy<Dictionary<string, string>>?[] localeFuncs = LocaleFuncs;
        if (confidence >= Confidence.Low && index >= 0 && index < localeFuncs.Length)
        {
            Lazy<Dictionary<string, string>>? fn = localeFuncs[index];
            if (fn is not null)
            {
                messages = fn.Value;
            }
        }

        // Go: localizedMessagesCache.Store(loc, messages) — a plain store; concurrent callers compute the same value.
        LocalizedMessagesCache[loc] = messages;
        return messages;
    }

    // Go: var placeholderRegexp = regexp.MustCompile(`{(\d+)}`) + ReplaceAllStringFunc.
    // Implemented without Regex: leftmost, non-overlapping matches of '{' ASCII-digit+ '}' scanned left to right.
    // For any '{' the only candidate match is the maximal digit run followed by '}' (a shorter digit run
    // is followed by a digit, not '}'), so this scan finds exactly the regexp's matches.
    public static string Format(string text, ReadOnlySpan<string> args)
    {
        if (args.Length == 0)
        {
            return text;
        }

        // Replace invalid UTF-8 with Unicode replacement character.
        // Go: args = core.SameMap(args, func(arg) { return strings.ToValidUTF8(arg, "\uFFFD") }).
        // UTF16: our strings are UTF-16, and the only ill-formed content they can carry is unpaired
        // surrogates (Go's equivalent is invalid UTF-8 bytes, e.g. a lone surrogate WTF-8-encoded by the
        // scanner). strings.ToValidUTF8 replaces each *run* of invalid bytes with one U+FFFD, so each run of
        // consecutive unpaired surrogates is replaced by one U+FFFD here.
        // DIVERGENCE: a high+low surrogate pair is a valid code point in UTF-16 and is kept, even if Go would
        // have seen it as two separately encoded (invalid) surrogates.
        string[]? sanitized = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string valid = ToValidUtf16(arg);
            if (!ReferenceEquals(valid, arg))
            {
                sanitized ??= args.ToArray();
                sanitized[i] = valid;
            }
        }
        if (sanitized is not null)
        {
            args = sanitized;
        }

        int brace = text.IndexOf('{');
        if (brace < 0)
        {
            return text;
        }

        StringBuilder? sb = null;
        int copied = 0;
        int pos = brace;
        while (pos < text.Length)
        {
            if (text[pos] != '{')
            {
                int next = text.IndexOf('{', pos);
                if (next < 0) break;
                pos = next;
            }
            int digitsStart = pos + 1;
            int j = digitsStart;
            while (j < text.Length && text[j] >= '0' && text[j] <= '9') j++;
            if (j == digitsStart || j >= text.Length || text[j] != '}')
            {
                pos++;
                continue;
            }

            // Go: strconv.ParseInt(match[1:len(match)-1], 10, 0); err != nil (overflow) or index >= len(args) → panic.
            // Accumulating while value < args.Length both rules out overflow and detects the out-of-range case.
            long index = 0;
            for (int k = digitsStart; k < j; k++)
            {
                index = index * 10 + (text[k] - '0');
                if (index >= args.Length)
                {
                    // The value only grows with more digits, so stopping early is equivalent.
                    throw new InvalidOperationException("Invalid formatting placeholder");
                }
            }

            sb ??= new StringBuilder(text.Length + 16);
            sb.Append(text, copied, pos - copied);
            sb.Append(args[(int)index]);
            pos = j + 1;
            copied = pos;
        }

        if (sb is null)
        {
            return text;
        }
        sb.Append(text, copied, text.Length - copied);
        return sb.ToString();
    }

    // strings.ToValidUTF8(s, "\uFFFD") for UTF-16 (see Format). Returns `s` itself when already valid.
    // The internal symbol name prefix: Go's stray "\xFE" byte (invalid UTF-8) is U+FFFE in our strings (see
    // AstUtil.InternalSymbolNamePrefix), so it is replaced like an invalid byte. DIVERGENCE: a genuine U+FFFE in an
    // argument is replaced too (Go keeps the valid UTF-8 sequence EF BF BE).
    private static bool isInvalidUnit(char c) => char.IsSurrogate(c) || c == '\uFFFE';

    private static string ToValidUtf16(string s)
    {
        int first = -1;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
                continue;
            }
            if (isInvalidUnit(c))
            {
                first = i;
                break;
            }
        }
        if (first < 0)
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        sb.Append(s, 0, first);
        bool inInvalidRun = false;
        for (int i = first; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb.Append(c).Append(s[i + 1]);
                i++;
                inInvalidRun = false;
            }
            else if (isInvalidUnit(c))
            {
                if (!inInvalidRun)
                {
                    sb.Append('\uFFFD');
                    inInvalidRun = true;
                }
            }
            else
            {
                sb.Append(c);
                inInvalidRun = false;
            }
        }
        return sb.ToString();
    }

    // Go: StringifyArgs(args []any) []string — nil for no arguments; strings as-is; everything else via
    // fmt.Sprintf("%v", arg).
    public static string[]? StringifyArgs(ReadOnlySpan<object?> args)
    {
        if (args.Length == 0)
        {
            return null;
        }

        var result = new string[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            result[i] = args[i] is string s ? s : SprintV(args[i]);
        }
        return result;
    }

    // fmt.Sprintf("%v", arg) for the argument types the compiler passes. Decisions (verified against go1.26.3):
    //  - nil                         → "<nil>"
    //  - bool                        → "true" / "false" (lower case, Go style; C# would give "True")
    //  - signed/unsigned integers    → invariant decimal (%v of an int is %d)
    //  - char / Rune                 → decimal code point: a Go rune is an int32 and %v prints its number
    //                                  (fmt.Sprintf("%v", 'a') == "97"); pass a string to get the character
    //  - double                      → %g with the shortest representation (strconv 'g', -1, 64), see FormatFloat
    //  - float                       → same with bitSize 32 (shortest float32 digits)
    //  - Category                    → its Go stringer name ("CategoryError"), as Go calls String()
    //  - other enums                 → the underlying integer in decimal (a Go named integer type without a
    //                                  String method prints as %d). Enums whose Go type has a stringer must be
    //                                  converted to the stringer text by the caller.
    //  - anything else               → ToString() (Go calls String() on a fmt.Stringer / Error() on an error)
    internal static string SprintV(object? arg)
    {
        switch (arg)
        {
            case null: return "<nil>";
            case string s: return s;
            case bool b: return b ? "true" : "false";
            case int v: return v.ToString(CultureInfo.InvariantCulture);
            case long v: return v.ToString(CultureInfo.InvariantCulture);
            case uint v: return v.ToString(CultureInfo.InvariantCulture);
            case ulong v: return v.ToString(CultureInfo.InvariantCulture);
            case short v: return v.ToString(CultureInfo.InvariantCulture);
            case ushort v: return v.ToString(CultureInfo.InvariantCulture);
            case byte v: return v.ToString(CultureInfo.InvariantCulture);
            case sbyte v: return v.ToString(CultureInfo.InvariantCulture);
            case nint v: return v.ToString(CultureInfo.InvariantCulture);
            case nuint v: return v.ToString(CultureInfo.InvariantCulture);
            case Int128 v: return v.ToString(CultureInfo.InvariantCulture);
            case UInt128 v: return v.ToString(CultureInfo.InvariantCulture);
            case BigInteger v: return v.ToString(CultureInfo.InvariantCulture); // *big.Int %v is decimal
            case char c: return ((int)c).ToString(CultureInfo.InvariantCulture);
            case Rune r: return r.Value.ToString(CultureInfo.InvariantCulture);
            case double d: return FormatFloat(d, 64);
            case float f: return FormatFloat(f, 32);
            case Category c: return c.String();
            case Enum e: return e.ToString("D");
            default: return arg.ToString() ?? "";
        }
    }

    // Go fmt %v for floats = %g with the shortest precision: strconv.FormatFloat(f, 'g', -1, bitSize), then
    // fmt keeps strconv's "+Inf" (fmt only drops the '+' it adds itself for finite numbers).
    // strconv 'g' with shortest digits uses %e when exp < -4 || exp >= eprec, with eprec = 6 when shortest
    // (exp = decimal exponent of the first digit). Examples: 100000 → "100000", 1e6 → "1e+06",
    // 1234567 → "1.234567e+06", 0.0001 → "0.0001", 1e-5 → "1e-05", 1e21 → "1e+21".
    // (The 1e21 threshold belongs to encoding/json and JS Number::toString, not to fmt %v.)
    // The shortest round-trip digits come from .NET's "R" formatting (shortest round-trippable since
    // .NET Core 3.0, same digits as Go's Ryu-style shortest), which we re-layout in Go's %e / %f style.
    internal static string FormatFloat(double value, int bitSize)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "+Inf";
        if (double.IsNegativeInfinity(value)) return "-Inf";

        string r = bitSize == 32
            ? ((float)value).ToString("R", CultureInfo.InvariantCulture)
            : value.ToString("R", CultureInfo.InvariantCulture);

        // Decompose "[-]digits[.digits][E[+-]digits]" into sign, significant digits and decimal point position
        // (value = 0.d1d2d3... × 10^dp), like strconv's decimalSlice.
        bool neg = false;
        int p = 0;
        if (r[p] == '-') { neg = true; p++; }
        Span<char> digits = stackalloc char[32];
        int nd = 0;
        int dp = 0;
        bool seenPoint = false;
        bool leading = true;
        for (; p < r.Length; p++)
        {
            char c = r[p];
            if (c == '.') { seenPoint = true; continue; }
            if (c == 'E' || c == 'e') break;
            if (leading && c == '0')
            {
                if (seenPoint) dp--;
                continue;
            }
            leading = false;
            digits[nd++] = c;
            if (!seenPoint) dp++;
        }
        if (p < r.Length)
        {
            dp += int.Parse(r.AsSpan(p + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }
        while (nd > 0 && digits[nd - 1] == '0') nd--;
        if (nd == 0)
        {
            // Zero: strconv gives nd = 0, dp = 0 → %f with no fraction digits.
            return neg ? "-0" : "0";
        }

        var sb = new StringBuilder(nd + 8);
        if (neg) sb.Append('-');
        int exp = dp - 1;
        const int eprec = 6; // shortest → "use precision 6 for this decision"
        if (exp < -4 || exp >= eprec)
        {
            // %e with prec = nd - 1
            sb.Append(digits[0]);
            if (nd > 1)
            {
                sb.Append('.');
                sb.Append(digits[1..nd]);
            }
            sb.Append('e');
            sb.Append(exp < 0 ? '-' : '+');
            int ae = Math.Abs(exp);
            if (ae < 10) sb.Append('0');
            sb.Append(ae.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            // %f with prec = max(nd - dp, 0)
            if (dp <= 0)
            {
                sb.Append("0.");
                sb.Append('0', -dp);
                sb.Append(digits[..nd]);
            }
            else if (dp >= nd)
            {
                sb.Append(digits[..nd]);
                sb.Append('0', dp - nd);
            }
            else
            {
                sb.Append(digits[..dp]);
                sb.Append('.');
                sb.Append(digits[dp..nd]);
            }
        }
        return sb.ToString();
    }

    public static Message NewAdHocMessage(string message) =>
        new(code: -1, category: Category.Error, key: "-1", text: message);
}
