// C#-only differential test: compares the port with outputs recorded from the Go diagnosticwriter package (v7.1.2).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.DiagnosticWriter;
using TsSharp.Localization;
using TsSharp.TsPath;
using Xunit;
using AstDiagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Tests.DiagnosticWriter;

/// <summary>
/// Replays <c>Oracle/diagnosticwriter-oracle.json.gz</c>: cases from <c>Oracle/gen_cases.py</c> run through the real
/// Go package by <c>Oracle/main.go.txt</c> (see <c>Oracle/regenerate.py</c>). Positions in the cases are UTF-16
/// offsets (the Go side converts them to byte offsets), so every output must match byte for byte. A null expected
/// output means Go panicked; the port must throw.
/// </summary>
public class DiagnosticWriterOracleTests
{
    private const string Time = "12:34:56 PM";

    private static string OracleFile([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "Oracle", "diagnosticwriter-oracle.json.gz");

    private static readonly Lazy<JsonDocument> Data = new(() =>
    {
        string file = OracleFile();
        using FileStream stream = File.OpenRead(file);
        using GZipStream gzip = new(stream, CompressionMode.Decompress);
        return JsonDocument.Parse(gzip);
    });

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (JsonElement c in Data.Value.RootElement.GetProperty("cases").EnumerateArray())
        {
            data.Add(c.GetProperty("name").GetString()!);
        }
        return data;
    }

    private static JsonElement FindCase(string name)
    {
        foreach (JsonElement c in Data.Value.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (c.GetProperty("name").GetString() == name)
            {
                return c;
            }
        }
        throw new InvalidOperationException("no case " + name);
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void TestMatchesGoOracle(string name)
    {
        JsonElement c = FindCase(name);
        Dictionary<string, Func<string>> actual = RunCase(c);
        List<string> failures = [];
        int count = 0;
        foreach (JsonProperty expected in c.GetProperty("expected").EnumerateObject())
        {
            count++;
            if (!actual.TryGetValue(expected.Name, out Func<string>? run))
            {
                failures.Add(expected.Name + ": op not produced by the port");
                continue;
            }
            string? got;
            string? error = null;
            try
            {
                got = run();
            }
            catch (Exception e)
            {
                got = null;
                error = e.GetType().Name + ": " + e.Message;
            }
            string? want = expected.Value.ValueKind == JsonValueKind.Null ? null : expected.Value.GetString();
            if (want != got)
            {
                failures.Add(expected.Name + ":\n  want " + Show(want) + "\n  got  " + (error ?? Show(got)));
            }
        }
        Assert.Equal(count, actual.Count);
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    private static string Show(string? s) => s == null ? "<panic>" : JsonSerializer.Serialize(s);

    private static Dictionary<string, Func<string>> RunCase(JsonElement c)
    {
        var factory = new NodeFactory();
        List<SourceFile> files = [];
        foreach (JsonElement f in c.GetProperty("files").EnumerateArray())
        {
            var parseOptions = new SourceFileParseOptions { FileName = TsPathUtil.RootedFilePathFromAbsolute(f.GetProperty("name").GetString()!) };
            SourceFile file = factory.NewSourceFile(parseOptions, f.GetProperty("text").GetString()!, null!, null!).AsSourceFile();
            string contentMapper = f.TryGetProperty("contentMapper", out JsonElement cm) ? cm.GetString()! : "";
            bool hasCanonical = f.TryGetProperty("canonical", out JsonElement canonical);
            if (contentMapper != "" || hasCanonical)
            {
                var info = new ContentMapperSourceFileInfo { ContentMapper = contentMapper, OriginalText = "" };
                if (f.TryGetProperty("originalText", out JsonElement originalText))
                {
                    info.OriginalText = originalText.GetString()!;
                }
                if (hasCanonical)
                {
                    info.CanonicalSourceFile = files[canonical.GetInt32()];
                }
                file.SetContentMapperInfo(info);
            }
            files.Add(file);
        }
        List<AstDiagnostic> astDiags = [];
        foreach (JsonElement d in c.GetProperty("diags").EnumerateArray())
        {
            astDiags.Add(Build(d, files));
        }
        IDiagnostic[] diags = DiagnosticWriterUtil.FromASTDiagnostics(astDiags.ToArray());
        JsonElement o = c.GetProperty("opts");
        var opts = new FormattingOptions
        {
            Locale = Locale.Default,
            CaseSensitivity = o.GetProperty("caseSensitive").GetBoolean() ? CaseSensitivity.CaseSensitive : CaseSensitivity.CaseInsensitive,
            CurrentDirectory = TsPathUtil.RootedDirectoryPathFromAbsolute(o.GetProperty("cwd").GetString()!),
            NewLine = o.GetProperty("newLine").GetString()!,
        };

        var ops = new Dictionary<string, Func<string>>
        {
            ["pretty"] = () => Capture(w => DiagnosticWriterUtil.FormatDiagnosticsWithColorAndContext(w, diags, opts)),
            ["format"] = () => Capture(w => DiagnosticWriterUtil.WriteFormatDiagnostics(w, diags, opts)),
            ["summary"] = () => Capture(w => DiagnosticWriterUtil.WriteErrorSummaryText(w, diags, opts)),
        };
        for (int i = 0; i < diags.Length; i++)
        {
            IDiagnostic d = diags[i];
            string s = i.ToString(CultureInfo.InvariantCulture);
            ops["pretty/" + s] = () => Capture(w => DiagnosticWriterUtil.FormatDiagnosticWithColorAndContext(w, d, opts));
            ops["flatten/" + s] = () => DiagnosticWriterUtil.FlattenDiagnosticMessage(d, opts.NewLine, opts.Locale);
            ops["status/" + s] = () => Capture(w => DiagnosticWriterUtil.FormatDiagnosticsStatusAndTime(w, Time, d, opts));
            ops["statusColor/" + s] = () => Capture(w => DiagnosticWriterUtil.FormatDiagnosticsStatusWithColorAndTime(w, Time, d, opts));
            ops["range/" + s] = () =>
            {
                FileLike? file = d.File();
                string fileName = file == null ? "" : file.FileName().AsString();
                return string.Create(CultureInfo.InvariantCulture, $"{d.Pos()},{d.End()},{d.Len()},{fileName}");
            };
            if (d.File() != null)
            {
                ops["location/" + s] = () => Capture(w => DiagnosticWriterUtil.WriteLocation(w, d.File()!, d.Pos(), null, RecordingWriter));
                ops["locationOpts/" + s] = () => Capture(w => DiagnosticWriterUtil.WriteLocation(w, d.File()!, d.Pos(), opts, RecordingWriter));
            }
        }
        return ops;
    }

    private static AstDiagnostic Build(JsonElement d, List<SourceFile> files)
    {
        int fileIndex = d.GetProperty("file").GetInt32();
        SourceFile? file = fileIndex >= 0 ? files[fileIndex] : null;
        var loc = new TextRange(d.GetProperty("pos").GetInt32(), d.GetProperty("end").GetInt32());
        List<AstDiagnostic>? chain = null;
        if (d.TryGetProperty("chain", out JsonElement chainJson))
        {
            chain = [];
            foreach (JsonElement x in chainJson.EnumerateArray())
            {
                chain.Add(Build(x, files));
            }
        }
        List<AstDiagnostic>? related = null;
        if (d.TryGetProperty("related", out JsonElement relatedJson))
        {
            related = [];
            foreach (JsonElement x in relatedJson.EnumerateArray())
            {
                related.Add(Build(x, files));
            }
        }
        Category category = d.GetProperty("category").GetString() switch
        {
            "error" => Category.Error,
            "warning" => Category.Warning,
            "suggestion" => Category.Suggestion,
            "message" => Category.Message,
            var other => throw new InvalidOperationException("bad category " + other),
        };
        int code = d.GetProperty("code").GetInt32();
        if (d.TryGetProperty("source", out JsonElement source))
        {
            return AstUtil.NewExternalDiagnostic(file!, loc, source.GetString()!, category, code, d.GetProperty("text").GetString()!)
                .SetMessageChain(chain!).SetRelatedInfo(related!);
        }
        if (d.TryGetProperty("text", out JsonElement text))
        {
            return AstUtil.NewDiagnosticFromText(file!, loc, code, category, text.GetString()!, chain!, related!, false, false);
        }
        List<string> args = [];
        foreach (JsonElement a in d.GetProperty("args").EnumerateArray())
        {
            args.Add(a.GetString()!);
        }
        return AstUtil.NewDiagnosticFromSerialized(file!, loc, code, category, d.GetProperty("key").GetString()!, args.ToArray(), chain!, related!, false, false, false);
    }

    private static string Capture(Action<TextWriter> write)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        write(writer);
        return writer.ToString();
    }

    /// <summary>Same as the Go oracle's recordingWriter: fmt.Fprint(output, "[", strconv.Quote(formatStyle), "|", text, "]").</summary>
    private static void RecordingWriter(TextWriter output, string text, string formatStyle)
    {
        output.Write('[');
        output.Write(GoQuote(formatStyle));
        output.Write('|');
        output.Write(text);
        output.Write(']');
    }

    /// <summary>strconv.Quote for the ASCII escape sequences used as styles.</summary>
    private static string GoQuote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char ch in s)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                sb.Append("\\x").Append(((int)ch).ToString("x2", CultureInfo.InvariantCulture));
            }
            else if (ch is '"' or '\\')
            {
                sb.Append('\\').Append(ch);
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.Append('"').ToString();
    }

    [Fact]
    public void TestTryClearScreenMatchesGoOracle()
    {
        int count = 0;
        foreach (JsonElement c in Data.Value.RootElement.GetProperty("clearScreen").EnumerateArray())
        {
            count++;
            var options = new CompilerOptions
            {
                PreserveWatchOutput = ToTristate(c.GetProperty("preserveWatchOutput")),
                Diagnostics = ToTristate(c.GetProperty("diagnostics")),
                ExtendedDiagnostics = ToTristate(c.GetProperty("extendedDiagnostics")),
            };
            int code = c.GetProperty("code").GetInt32();
            ASTDiagnostic diag = DiagnosticWriterUtil.WrapASTDiagnostic(
                AstUtil.NewDiagnosticFromText(null!, CoreUtil.UndefinedTextRange(), code, Category.Message, "status", null!, null!, false, false));
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            bool r = DiagnosticWriterUtil.TryClearScreen(writer, diag, options);
            JsonElement expected = c.GetProperty("expected");
            Assert.Equal(expected.GetProperty("r").GetBoolean(), r);
            Assert.Equal(expected.GetProperty("out").GetString(), writer.ToString());
        }
        Assert.Equal(48, count);
    }

    private static TsSharp.Core.Tristate ToTristate(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => TsSharp.Core.Tristate.TSUnknown,
        JsonValueKind.True => TsSharp.Core.Tristate.TSTrue,
        _ => TsSharp.Core.Tristate.TSFalse,
    };

    [Fact]
    public void TestIsGoSpaceMatchesGoUnicodeIsSpace()
    {
        var spaces = new HashSet<int>();
        foreach (JsonElement s in Data.Value.RootElement.GetProperty("spaces").EnumerateArray())
        {
            spaces.Add(s.GetInt32());
        }
        Assert.Equal(25, spaces.Count);
        for (int c = 0; c <= 0xFFFF; c++)
        {
            Assert.True(spaces.Contains(c) == DiagnosticWriterUtil.IsGoSpace((char)c), "U+" + c.ToString("X4", CultureInfo.InvariantCulture));
            // Documented equivalence (for the record): .NET's char.IsWhiteSpace is the same set today.
            Assert.True(spaces.Contains(c) == char.IsWhiteSpace((char)c), "char.IsWhiteSpace U+" + c.ToString("X4", CultureInfo.InvariantCulture));
        }
    }
}
