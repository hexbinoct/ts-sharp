// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/editing.go, hoisting.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.SpanMapping;
using static TsSharp.TestUtil.ContentMapperTest.ContentMapperTestUtil;

namespace TsSharp.TestUtil.ContentMapperTest;

internal sealed class prefixedSupplementalHandler : noNotifications
{
    private static Segment verbatim(int virtualStart, int virtualEnd, int originalStart, int originalEnd, Feature features) => new()
    {
        VirtualStart = virtualStart,
        VirtualEnd = virtualEnd,
        OriginalStart = originalStart,
        OriginalEnd = originalEnd,
        Kind = Kind.Verbatim,
        Features = features,
    };

    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                string fileName = p.FileName ?? "";
                string content = p.Content ?? "";
                const string prefix = "/* generated */\n";
                Feature features = Feature.All;
                if (fileName.Contains("folding-disabled", StringComparison.Ordinal) || fileName.Contains("codelens-disabled", StringComparison.Ordinal) || fileName.Contains("formatting-disabled", StringComparison.Ordinal))
                {
                    features = Feature.None;
                }
                string supplementalText = prefix + content;
                Segment[] segments = [verbatim(prefix.Length, prefix.Length + content.Length, 0, content.Length, features)];
                if (fileName.Contains("formatting-split", StringComparison.Ordinal))
                {
                    int secondStart = content.IndexOf("function second", StringComparison.Ordinal);
                    if (secondStart < 0)
                    {
                        return (null, GoErrors.New("contentmappertest: formatting-split input is missing function second"));
                    }
                    const string generated = "const generated={x:1};\n";
                    supplementalText = prefix + content[..secondStart] + generated + content[secondStart..];
                    segments =
                    [
                        verbatim(prefix.Length, prefix.Length + secondStart, 0, secondStart, Feature.All),
                        verbatim(prefix.Length + secondStart + generated.Length, supplementalText.Length, secondStart, content.Length, Feature.All),
                    ];
                }
                if (fileName.Contains("formatting-overlap", StringComparison.Ordinal))
                {
                    int secondStart = content.IndexOf("function second", StringComparison.Ordinal);
                    int thirdStart = content.IndexOf("function third", StringComparison.Ordinal);
                    if (secondStart < 0 || thirdStart < 0)
                    {
                        return (null, GoErrors.New("contentmappertest: formatting-overlap input is missing function second or third"));
                    }
                    const string wrapperStart = "if (true) {\n";
                    const string wrapperEnd = "}\n";
                    supplementalText = wrapperStart + content[secondStart..] + wrapperEnd;
                    segments = [verbatim(wrapperStart.Length, wrapperStart.Length + content.Length - secondStart, secondStart, content.Length, Feature.All)];
                    int[][] canonicalOverlapMappings = SpanMapUtil.New([verbatim(0, thirdStart, 0, thirdStart, Feature.All)]).Tuples();
                    return (new TransformResult
                    {
                        Text = content[..thirdStart],
                        Extension = ".ts",
                        Mappings = canonicalOverlapMappings,
                        Supplemental = [new SupplementalOutput { Text = supplementalText, Extension = ".ts", Mappings = SpanMapUtil.New(segments).Tuples() }],
                    }, null);
                }
                int[][] mappings = SpanMapUtil.New(segments).Tuples();
                var canonical = new MappedOutput { Text = "export {};", Extension = ".ts" };
                if (fileName.Contains("folding-duplicate", StringComparison.Ordinal) || fileName.Contains("codelens-disabled", StringComparison.Ordinal) || fileName.Contains("codelens-duplicate", StringComparison.Ordinal))
                {
                    int[][] canonicalMappings = SpanMapUtil.New([verbatim(0, content.Length, 0, content.Length, Feature.All)]).Tuples();
                    canonical = new MappedOutput { Text = content, Extension = ".ts", Mappings = canonicalMappings };
                }
                return (new TransformResult
                {
                    MappedOutput = canonical,
                    Supplemental = [new SupplementalOutput { Text = supplementalText, Extension = ".ts", Mappings = mappings }],
                }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

internal sealed class unmappedFoldingHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
                int[][] mappings = SpanMapUtil.New(null).Tuples();
                return (new TransformResult
                {
                    Text = "import \"a\";\nimport \"b\";\n/*\n * generated\n */\nexport {};",
                    Extension = ".ts",
                    Mappings = mappings,
                }, null);
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

// ---- hoisting.go ---------------------------------------------------------------------------------------------------

internal sealed class hoistingHandler : noNotifications
{
    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (initializeResult("mapper"), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                var (text, mappings, transformErr) = transformHoisting(p.Content ?? "");
                if (transformErr != null)
                {
                    return (null, transformErr);
                }
                return (new TransformResult { Text = text, Extension = ".ts", Mappings = mappings }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

public static partial class ContentMapperTestUtil
{
    /// <summary>
    /// transformHoisting emits the script body inside a render function, but lifts the leading run of import
    /// declarations above it (the layout svelte2tsx produces for a component). Hoisting splits the script into segments
    /// that are contiguous in the original but disjoint in the virtual text, so the original position at a splice point
    /// (importsStart) lies on the boundary of two verbatim segments and projects to two distinct exact virtual positions.
    /// </summary>
    internal static (string text, int[][] mappings, Exception err) transformHoisting(string content)
    {
        var @virtual = new StringBuilder();
        var segments = new List<Segment>();

        void writeMapped(int originalStart, int originalEnd)
        {
            int virtualStart = @virtual.Length;
            @virtual.Append(content, originalStart, originalEnd - originalStart);
            segments.Add(new Segment { VirtualStart = virtualStart, VirtualEnd = @virtual.Length, OriginalStart = originalStart, OriginalEnd = originalEnd, Kind = Kind.Verbatim, Features = Feature.All });
        }

        var (scriptStart, scriptEnd, err) = scriptRange(content);
        if (err != null)
        {
            return (null, null, err);
        }
        var (importsStart, importsEnd) = leadingImportRange(content, scriptStart, scriptEnd);

        @virtual.Append("///<reference types=\"svelte\" />\n;\n");
        writeMapped(importsStart, importsEnd);
        @virtual.Append("\nfunction $$render() {");
        writeMapped(scriptStart, importsStart);
        writeMapped(importsEnd, scriptEnd);
        @virtual.Append("\n;\nreturn { props: {} as Record<string, never> }}\n");

        return (@virtual.ToString(), SpanMapUtil.New(segments.ToArray()).Tuples(), null);
    }

    internal static (int start, int end, Exception err) scriptRange(string content)
    {
        int scriptOpen = content.IndexOf("<script", StringComparison.Ordinal);
        if (scriptOpen < 0)
        {
            return (0, 0, GoErrors.New("contentmappertest: missing <script> tag"));
        }
        int openEnd = content.IndexOf('>', scriptOpen);
        if (openEnd < 0)
        {
            return (0, 0, GoErrors.New("contentmappertest: unclosed <script> tag"));
        }
        int start = openEnd + 1;
        int close = content.IndexOf("</script>", start, StringComparison.Ordinal);
        if (close < 0)
        {
            return (0, 0, GoErrors.New("contentmappertest: missing </script> tag"));
        }
        return (start, close, null);
    }

    /// <summary>
    /// leadingImportRange returns the range covering the run of import declarations at the top of the script body,
    /// skipping the whitespace that precedes them.
    /// </summary>
    internal static (int start, int end) leadingImportRange(string content, int scriptStart, int scriptEnd)
    {
        int start = scriptStart;
        while (start < scriptEnd && isSpaceByte(content[start]))
        {
            start++;
        }
        int end = start;
        while (end < scriptEnd && content.AsSpan(end, scriptEnd - end).StartsWith("import ", StringComparison.Ordinal))
        {
            int lineEnd = content.AsSpan(end, scriptEnd - end).IndexOf('\n');
            if (lineEnd < 0)
            {
                end = scriptEnd;
                break;
            }
            end += lineEnd;
            while (end < scriptEnd && isSpaceByte(content[end]))
            {
                end++;
            }
        }
        while (end > start && isSpaceByte(content[end - 1]))
        {
            end--;
        }
        return (start, end);
    }

    internal static bool isSpaceByte(char ch) => ch == ' ' || ch == '\t' || ch == '\r' || ch == '\n';
}
