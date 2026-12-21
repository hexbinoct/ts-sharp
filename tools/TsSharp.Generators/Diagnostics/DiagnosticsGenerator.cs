// Ported from TypeScript v7.1.2: tsc/internal/diagnostics/generate.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TsSharp.Generators;

/// <summary>
/// Generates <c>src/TsSharp.Compiler/Diagnostics/Generated/Diagnostics.Generated.cs</c> from
/// <c>tsc/internal/diagnostics/diagnosticMessages.json</c>, reproducing exactly how generate.go derives
/// identifiers, keys, flags and order, and then checks the result against the checked-in
/// <c>diagnostics_generated.go</c> (when present).
/// </summary>
/// <remarks>
/// Localized tables (generateLocalizations / generateLocalizationSource / readLocaleNames) are not generated
/// yet: only English is supported, which is also the runtime fallback for an unmatched locale.
/// port: diagnostics/generate.go:generateLocalizations, generateLocalizationSource, readLocaleNames, readLocalizedMessages
/// </remarks>
internal static class DiagnosticsGenerator
{
    internal const string RelativeOutputPath = "src/TsSharp.Compiler/Diagnostics/Generated/Diagnostics.Generated.cs";

    internal sealed class DiagnosticMessage
    {
        public required string Category { get; init; }
        public required int Code { get; init; }
        public bool ReportsUnnecessary { get; init; }
        public bool ReportsDeprecated { get; init; }
        // spelling error here is [sic] in Strada ("elidedInCompatabilityPyramid" in the JSON).
        public bool ElidedInCompatibilityPyramid { get; init; }
        public required string Key { get; init; } // the JSON property name = message text
    }

    internal readonly record struct GeneratedMessage(
        string VarName, int Code, string Category, string Key, string Text,
        bool ReportsUnnecessary, bool ElidedInCompatibilityPyramid, bool ReportsDeprecated);

    public static void Generate(string referenceRoot, string outRoot)
    {
        string diagnosticsDir = Path.Combine(referenceRoot, "tsc", "internal", "diagnostics");
        string jsonPath = Path.Combine(diagnosticsDir, "diagnosticMessages.json");

        List<GeneratedMessage> messages = BuildMessages(ReadRawMessages(jsonPath));
        string source = Emit(messages);

        string outputPath = Path.Combine(outRoot, RelativeOutputPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllBytes(outputPath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(source));
        Console.WriteLine($"diagnostics: wrote {messages.Count} messages to {outputPath} ({new FileInfo(outputPath).Length} bytes)");

        string goGenerated = Path.Combine(diagnosticsDir, "diagnostics_generated.go");
        if (File.Exists(goGenerated))
        {
            CheckAgainstGo(messages, File.ReadAllText(goGenerated));
            Console.WriteLine("diagnostics: output matches diagnostics_generated.go (identifiers, order, codes, categories, keys, texts, flags)");
        }
        else
        {
            Console.WriteLine("diagnostics: diagnostics_generated.go not found; skipped the Go comparison");
        }
    }

    // generate.go: main() — collect map values, sort by code.
    internal static List<GeneratedMessage> BuildMessages(List<DiagnosticMessage> raw)
    {
        // slices.SortFunc by cmp.Compare(a.Code, b.Code); codes are unique (readRawMessages enforces it), so
        // the (unstable) sort order is fully determined.
        raw.Sort(static (a, b) => a.Code.CompareTo(b.Code));
        var result = new List<GeneratedMessage>(raw.Count);
        foreach (DiagnosticMessage m in raw)
        {
            (string varName, string key) = ConvertPropertyName(m.Key, m.Code);
            result.Add(new GeneratedMessage(varName, m.Code, m.Category, key, m.Key,
                m.ReportsUnnecessary, m.ElidedInCompatibilityPyramid, m.ReportsDeprecated));
        }
        return result;
    }

    // generate.go: readRawMessages
    internal static List<DiagnosticMessage> ReadRawMessages(string path)
    {
        using FileStream stream = File.OpenRead(path);
        using JsonDocument doc = JsonDocument.Parse(stream);
        var codeToMessage = new Dictionary<int, DiagnosticMessage>();
        var result = new List<DiagnosticMessage>();
        foreach (JsonProperty property in doc.RootElement.EnumerateObject())
        {
            JsonElement v = property.Value;
            var m = new DiagnosticMessage
            {
                Key = property.Name,
                Category = v.TryGetProperty("category", out JsonElement c) ? c.GetString() ?? "" : "",
                Code = v.TryGetProperty("code", out JsonElement code) ? code.GetInt32() : 0,
                ReportsUnnecessary = GetBool(v, "reportsUnnecessary"),
                ReportsDeprecated = GetBool(v, "reportsDeprecated"),
                ElidedInCompatibilityPyramid = GetBool(v, "elidedInCompatabilityPyramid"),
            };
            if (codeToMessage.TryGetValue(m.Code, out DiagnosticMessage? existing))
            {
                throw new InvalidOperationException($"diagnostics \"{existing.Key}\" and \"{m.Key}\" both use code {m.Code}");
            }
            codeToMessage[m.Code] = m;
            result.Add(m);
        }
        return result;

        static bool GetBool(JsonElement e, string name) =>
            e.TryGetProperty(name, out JsonElement b) && b.ValueKind == JsonValueKind.True;
    }

    // generate.go: convertPropertyName
    internal static (string VarName, string Key) ConvertPropertyName(string origName, int code)
    {
        var b = new StringBuilder(origName.Length);
        // Go ranges over runes; invalid UTF-8 decodes as U+FFFD, which is not a letter/digit → '_'.
        // EnumerateRunes maps lone surrogates to U+FFFD likewise.
        foreach (Rune r in origName.EnumerateRunes())
        {
            switch (r.Value)
            {
                case '*': b.Append("_Asterisk"); break;
                case '/': b.Append("_Slash"); break;
                case ':': b.Append("_Colon"); break;
                default:
                    // unicode.IsLetter = categories L*; unicode.IsDigit = Nd. Rune.IsLetter/IsDigit are the
                    // same categories (the Unicode versions may differ, irrelevant: the JSON is ASCII).
                    if (!Rune.IsLetter(r) && !Rune.IsDigit(r)) b.Append('_');
                    else b.Append(r.ToString());
                    break;
            }
        }

        string varName = b.ToString();
        // get rid of all multi-underscores: regexp `_+` → "_"
        varName = CollapseUnderscores(varName);
        // remove any leading underscore, unless it is followed by a number: regexp `^_+(\D)` → "$1"
        // (RE2 \D = anything but ASCII [0-9]).
        {
            int n = 0;
            while (n < varName.Length && varName[n] == '_') n++;
            if (n > 0 && n < varName.Length && !(varName[n] >= '0' && varName[n] <= '9'))
            {
                varName = varName[n..];
            }
        }
        // get rid of all trailing underscores: regexp `_$` → "" (one underscore; runs were already collapsed).
        if (varName.EndsWith('_')) varName = varName[..^1];

        // key[:100] slices UTF-8 bytes in Go.
        string key = TruncateUtf8(varName, 100) + "_" + code.ToString(CultureInfo.InvariantCulture);

        if (!IsExported(varName))
        {
            if (varName.Length == 0) throw new InvalidOperationException($"failed to convert property name to exported identifier: \"{origName}\"");
            varName = (varName[0] == '_' ? "X" : "X_") + varName;
        }

        if (!IsIdentifier(varName) || !IsExported(varName))
        {
            throw new InvalidOperationException($"failed to convert property name to exported identifier: \"{origName}\"");
        }

        return (varName, key);
    }

    private static string CollapseUnderscores(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '_' && i > 0 && s[i - 1] == '_') continue;
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    private static string TruncateUtf8(string s, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
        byte[] bytes = Encoding.UTF8.GetBytes(s);
        // A cut inside a multi-byte sequence would produce invalid UTF-8 in Go; we cannot represent that key.
        if (maxBytes < bytes.Length && (bytes[maxBytes] & 0xC0) == 0x80)
        {
            throw new InvalidOperationException($"key truncation splits a UTF-8 sequence: \"{s}\"");
        }
        return Encoding.UTF8.GetString(bytes, 0, maxBytes);
    }

    // go/token.IsExported: first rune is an upper-case letter.
    private static bool IsExported(string name)
    {
        if (name.Length == 0) return false;
        Rune.DecodeFromUtf16(name, out Rune r, out _);
        return Rune.IsUpper(r);
    }

    // go/token.IsIdentifier: non-empty, not a keyword, letters/'_' then letters/digits/'_'.
    private static bool IsIdentifier(string name)
    {
        if (name.Length == 0 || GoKeywords.Contains(name)) return false;
        int i = 0;
        foreach (Rune r in name.EnumerateRunes())
        {
            bool ok = Rune.IsLetter(r) || r.Value == '_' || (i > 0 && Rune.IsDigit(r));
            if (!ok) return false;
            i++;
        }
        return true;
    }

    private static readonly HashSet<string> GoKeywords = new(StringComparer.Ordinal)
    {
        "break", "case", "chan", "const", "continue", "default", "defer", "else", "fallthrough", "for", "func",
        "go", "goto", "if", "import", "interface", "map", "package", "range", "return", "select", "struct",
        "switch", "type", "var",
    };

    // generate.go: generateDiagnostics (C# shape)
    internal static string Emit(List<GeneratedMessage> messages)
    {
        var sb = new StringBuilder(messages.Count * 256);
        sb.Append("// <auto-generated>\n");
        sb.Append("//     Generated by tools/TsSharp.Generators (`diagnostics`) from TypeScript v7.1.2:\n");
        sb.Append("//     tsc/internal/diagnostics/diagnosticMessages.json. Mirrors diagnostics_generated.go. DO NOT EDIT.\n");
        sb.Append("// </auto-generated>\n");
        sb.Append("// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.\n");
        sb.Append('\n');
        sb.Append("namespace TsSharp.DiagnosticMessages;\n");
        sb.Append('\n');
        sb.Append("public static partial class Diagnostics\n");
        sb.Append("{\n");
        foreach (GeneratedMessage m in messages)
        {
            sb.Append("    public static readonly Message ").Append(m.VarName).Append(" = new(")
                .Append(m.Code.ToString(CultureInfo.InvariantCulture)).Append(", Category.").Append(ValidateCategory(m.Category)).Append(", ");
            AppendCSharpString(sb, m.Key);
            sb.Append(", ");
            AppendCSharpString(sb, m.Text);
            if (m.ReportsUnnecessary) sb.Append(", reportsUnnecessary: true");
            if (m.ElidedInCompatibilityPyramid) sb.Append(", elidedInCompatibilityPyramid: true");
            if (m.ReportsDeprecated) sb.Append(", reportsDeprecated: true");
            sb.Append(");\n");
        }
        sb.Append('\n');
        sb.Append("    // Go: `var allMessages = [...]**Message{...}` (same order). A method rather than a static field so the\n");
        sb.Append("    // type initializer only allocates the messages; the array is built once by the lazy key lookup.\n");
        sb.Append("    internal static Message[] CreateAllMessages() =>\n");
        sb.Append("    [\n");
        foreach (GeneratedMessage m in messages)
        {
            sb.Append("        ").Append(m.VarName).Append(",\n");
        }
        sb.Append("    ];\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static string ValidateCategory(string category) => category switch
    {
        "Warning" or "Error" or "Suggestion" or "Message" => category,
        _ => throw new InvalidOperationException("unknown diagnostic category: " + category),
    };

    private static void AppendCSharpString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20 || c > 0x7E) sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    // ---- Check against the checked-in Go output -------------------------------------------------------------

    internal static void CheckAgainstGo(List<GeneratedMessage> messages, string goSource)
    {
        (List<GeneratedMessage> goMessages, List<string> goOrder) = ParseGoGenerated(goSource);
        var errors = new List<string>();
        if (goMessages.Count != messages.Count) errors.Add($"message count: go={goMessages.Count} c#={messages.Count}");
        int n = Math.Min(goMessages.Count, messages.Count);
        for (int i = 0; i < n && errors.Count < 20; i++)
        {
            if (goMessages[i] != messages[i]) errors.Add($"entry {i}: go={goMessages[i]} c#={messages[i]}");
        }
        if (goOrder.Count != messages.Count) errors.Add($"allMessages count: go={goOrder.Count} c#={messages.Count}");
        for (int i = 0; i < Math.Min(goOrder.Count, messages.Count) && errors.Count < 40; i++)
        {
            if (!string.Equals(goOrder[i], messages[i].VarName, StringComparison.Ordinal)) errors.Add($"allMessages[{i}]: go={goOrder[i]} c#={messages[i].VarName}");
        }
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("generated diagnostics differ from diagnostics_generated.go:\n  " + string.Join("\n  ", errors));
        }
    }

    /// <summary>Parses the `var X = &amp;Message{...}` lines and the `allMessages` array of diagnostics_generated.go.</summary>
    internal static (List<GeneratedMessage> Messages, List<string> AllMessagesOrder) ParseGoGenerated(string goSource)
    {
        var messages = new List<GeneratedMessage>();
        var order = new List<string>();
        bool inAll = false;
        foreach (string rawLine in goSource.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (inAll)
            {
                string t = line.Trim();
                if (t == "}") { inAll = false; continue; }
                if (t.StartsWith('&') && t.EndsWith(',')) order.Add(t[1..^1]);
                continue;
            }
            if (line.StartsWith("var allMessages = ", StringComparison.Ordinal)) { inAll = true; continue; }
            if (!line.StartsWith("var ", StringComparison.Ordinal) || !line.Contains(" = &Message{", StringComparison.Ordinal)) continue;

            var p = new GoLineParser(line);
            p.Expect("var ");
            string name = p.ReadUntil(' ');
            p.Expect(" = &Message{code: ");
            int code = int.Parse(p.ReadUntil(','), NumberStyles.Integer, CultureInfo.InvariantCulture);
            p.Expect(", category: Category");
            string category = p.ReadUntil(',');
            p.Expect(", key: ");
            string key = p.ReadGoString();
            p.Expect(", text: ");
            string text = p.ReadGoString();
            bool ru = p.TryExpect(", reportsUnnecessary: true");
            bool el = p.TryExpect(", elidedInCompatibilityPyramid: true");
            bool rd = p.TryExpect(", reportsDeprecated: true");
            p.Expect("}");
            messages.Add(new GeneratedMessage(name, code, category, key, text, ru, el, rd));
        }
        return (messages, order);
    }

    private ref struct GoLineParser(string line)
    {
        private readonly string _line = line;
        private int _pos;

        public void Expect(string s)
        {
            if (!TryExpect(s)) throw new InvalidOperationException($"unexpected Go line (wanted \"{s}\" at {_pos}): {_line}");
        }

        public bool TryExpect(string s)
        {
            if (string.CompareOrdinal(_line, _pos, s, 0, s.Length) != 0) return false;
            _pos += s.Length;
            return true;
        }

        public string ReadUntil(char c)
        {
            int end = _line.IndexOf(c, _pos);
            if (end < 0) throw new InvalidOperationException("unexpected Go line: " + _line);
            string result = _line[_pos..end];
            _pos = end;
            return result;
        }

        /// <summary>Reads and unquotes a Go interpreted string literal (strconv.Unquote semantics).</summary>
        public string ReadGoString()
        {
            Expect("\"");
            var bytes = new List<byte>();
            Span<byte> buf = stackalloc byte[4];
            while (true)
            {
                if (_pos >= _line.Length) throw new InvalidOperationException("unterminated Go string: " + _line);
                char c = _line[_pos++];
                if (c == '"') break;
                if (c != '\\')
                {
                    int cp = c;
                    if (char.IsHighSurrogate(c) && _pos < _line.Length && char.IsLowSurrogate(_line[_pos])) cp = char.ConvertToUtf32(c, _line[_pos++]);
                    AddRune(bytes, cp, buf);
                    continue;
                }
                char e = _line[_pos++];
                switch (e)
                {
                    case 'a': bytes.Add(0x07); break;
                    case 'b': bytes.Add(0x08); break;
                    case 'f': bytes.Add(0x0C); break;
                    case 'n': bytes.Add(0x0A); break;
                    case 'r': bytes.Add(0x0D); break;
                    case 't': bytes.Add(0x09); break;
                    case 'v': bytes.Add(0x0B); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    case '"': bytes.Add((byte)'"'); break;
                    case '\'': bytes.Add((byte)'\''); break;
                    case 'x': bytes.Add(byte.Parse(Take(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); break;
                    case 'u': AddRune(bytes, int.Parse(Take(4), NumberStyles.HexNumber, CultureInfo.InvariantCulture), buf); break;
                    case 'U': AddRune(bytes, int.Parse(Take(8), NumberStyles.HexNumber, CultureInfo.InvariantCulture), buf); break;
                    default:
                        if (e >= '0' && e <= '7')
                        {
                            _pos--;
                            bytes.Add(Convert.ToByte(Take(3), 8));
                            break;
                        }
                        throw new InvalidOperationException($"bad Go escape \\{e}: {_line}");
                }
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        private string Take(int n)
        {
            string s = _line.Substring(_pos, n);
            _pos += n;
            return s;
        }

        private static void AddRune(List<byte> bytes, int cp, Span<byte> buf)
        {
            int len = new Rune(cp).EncodeToUtf8(buf);
            for (int i = 0; i < len; i++) bytes.Add(buf[i]);
        }
    }
}
