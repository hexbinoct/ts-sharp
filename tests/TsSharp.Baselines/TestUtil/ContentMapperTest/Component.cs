// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/component.go, duplicate.go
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

internal sealed class componentHandler : noNotifications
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
                var (text, mappings, transformErr) = transformComponent(p.Content ?? "");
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

internal sealed class duplicateHandler : noNotifications
{
    private static Segment seg(int virtualStart, int length, Feature features) => new()
    {
        VirtualStart = virtualStart,
        VirtualEnd = virtualStart + length,
        OriginalStart = 0,
        OriginalEnd = length,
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
                int n = content.Length;
                if (fileName.Contains("hover-fallback", StringComparison.Ordinal))
                {
                    string @virtual = "// " + content + "\nconst " + content + " = 1;\n";
                    int first = "// ".Length;
                    int second = first + n + "\nconst ".Length;
                    return (new TransformResult
                    {
                        Text = @virtual,
                        Extension = ".ts",
                        Mappings = SpanMapUtil.New([seg(first, n, Feature.Hover), seg(second, n, Feature.Hover)]).Tuples(),
                    }, null);
                }
                if (fileName.Contains("hover-concat", StringComparison.Ordinal))
                {
                    string @virtual = "namespace A { export const " + content + " = 1; }\nnamespace B { export const " + content + " = \"text\"; }\n";
                    int first = @virtual.IndexOf(content, StringComparison.Ordinal);
                    int second = @virtual.LastIndexOf(content, StringComparison.Ordinal);
                    return (new TransformResult
                    {
                        Text = @virtual,
                        Extension = ".ts",
                        Mappings = SpanMapUtil.New([seg(first, n, Feature.Hover), seg(second, n, Feature.Hover)]).Tuples(),
                    }, null);
                }
                if (fileName.Contains("signature-fallback", StringComparison.Ordinal))
                {
                    string @virtual = "// " + content + "\nfunction use(value: number): void {}\n" + content + ";\n";
                    int first = "// ".Length;
                    int second = @virtual.LastIndexOf(content, StringComparison.Ordinal);
                    return (new TransformResult
                    {
                        Text = @virtual,
                        Extension = ".ts",
                        Mappings = SpanMapUtil.New([seg(first, n, Feature.SignatureHelp), seg(second, n, Feature.SignatureHelp)]).Tuples(),
                    }, null);
                }
                if (fileName.Contains("rename-conflict", StringComparison.Ordinal))
                {
                    string @virtual = "export const " + content + " = 1;\nconst object = { " + content + " };\n" + content + ";\n";
                    int first = @virtual.IndexOf(content, StringComparison.Ordinal);
                    int second = @virtual.IndexOf(content, first + n, StringComparison.Ordinal);
                    int third = @virtual.IndexOf(content, second + n, StringComparison.Ordinal);
                    return (new TransformResult
                    {
                        Text = @virtual,
                        Extension = ".ts",
                        Mappings = SpanMapUtil.New([seg(first, n, Feature.Rename), seg(second, n, Feature.Rename), seg(third, n, Feature.Rename)]).Tuples(),
                    }, null);
                }
                string text = "export const " + content + " = 1;\n" + content + ";\n";
                int firstUse = "export const ".Length;
                int secondUse = firstUse + n + " = 1;\n".Length;
                bool disabled = fileName.Contains("disabled", StringComparison.Ordinal);
                Feature semanticFeatures = Feature.Hover | Feature.Definition | Feature.References | Feature.Rename;
                Feature navigationFeatures = Feature.Definition | Feature.References | Feature.Rename;
                if (disabled)
                {
                    semanticFeatures = Feature.None;
                    navigationFeatures = Feature.None;
                }
                return (new TransformResult
                {
                    Text = text,
                    Extension = ".ts",
                    Mappings = SpanMapUtil.New([seg(firstUse, n, semanticFeatures), seg(secondUse, n, navigationFeatures)]).Tuples(),
                }, null);
            }
            default:
                return (null, unexpectedMethod(method));
        }
    }
}

public static partial class ContentMapperTestUtil
{
    internal static (string text, int[][] mappings, Exception err) transformComponent(string content)
    {
        var @virtual = new StringBuilder();
        var segments = new List<Segment>();

        void writeSynthesized(string text) => @virtual.Append(text);

        void writeMapped(string text, int originalStart, int originalEnd, Kind kind)
        {
            int virtualStart = @virtual.Length;
            @virtual.Append(text);
            segments.Add(new Segment { VirtualStart = virtualStart, VirtualEnd = @virtual.Length, OriginalStart = originalStart, OriginalEnd = originalEnd, Kind = kind, Features = Feature.All });
        }

        void writeAnchored(string text, int originalPosition, Feature features)
        {
            int virtualStart = @virtual.Length;
            @virtual.Append(text);
            segments.Add(new Segment { VirtualStart = virtualStart, VirtualEnd = @virtual.Length, OriginalStart = originalPosition, OriginalEnd = originalPosition, Kind = Kind.Atom, Features = features });
        }

        int scriptOpen = content.IndexOf("<script", StringComparison.Ordinal);
        if (scriptOpen >= 0)
        {
            int openEnd = content.IndexOf('>', scriptOpen);
            if (openEnd < 0)
            {
                return (null, null, GoErrors.New("contentmappertest: unclosed <script> tag"));
            }
            int scriptStart = openEnd + 1;
            int close = content.IndexOf("</script>", scriptStart, StringComparison.Ordinal);
            if (close < 0)
            {
                return (null, null, GoErrors.New("contentmappertest: missing </script> tag"));
            }
            int scriptEnd = close;
            writeMapped(content[scriptStart..scriptEnd], scriptStart, scriptEnd, Kind.Verbatim);
        }

        writeSynthesized("\nfunction __render() {\n");
        for (int searchStart = 0; searchStart < content.Length;)
        {
            int open = content.IndexOf("{{", searchStart, StringComparison.Ordinal);
            if (open < 0)
            {
                break;
            }
            int exprStart = open + "{{".Length;
            int closeExpr = content.IndexOf("}}", exprStart, StringComparison.Ordinal);
            if (closeExpr < 0)
            {
                return (null, null, GoErrors.New("contentmappertest: unclosed template expression"));
            }
            int exprEnd = closeExpr;
            writeSynthesized("  void (");
            for (int pos = exprStart; pos < exprEnd;)
            {
                if (!isIdentifierStart(content[pos]))
                {
                    writeSynthesized(content[pos..(pos + 1)]);
                    pos++;
                    continue;
                }
                int end = pos + 1;
                while (end < exprEnd && isIdentifierPart(content[end]))
                {
                    end++;
                }
                writeMapped(content[pos..end], pos, end, Kind.Atom);
                pos = end;
            }
            writeSynthesized(");\n");
            searchStart = exprEnd + "}}".Length;
        }
        writeSynthesized("}\n");
        var (nameStart, nameEnd, ok) = componentNameRange(content);
        if (ok)
        {
            writeSynthesized("export class ");
            writeMapped(content[nameStart..nameEnd], nameStart, nameEnd, Kind.Atom);
            writeSynthesized(" {}\n");
        }
        writeAnchored("export default {};\n", 0, Feature.Definition | Feature.References);

        return (@virtual.ToString(), SpanMapUtil.New(segments.ToArray()).Tuples(), null);
    }

    internal static (int start, int end, bool ok) componentNameRange(string content)
    {
        int componentStart = content.IndexOf("<component", StringComparison.Ordinal);
        if (componentStart < 0)
        {
            return (0, 0, false);
        }
        int tagEnd = content.IndexOf('>', componentStart);
        if (tagEnd < 0)
        {
            return (0, 0, false);
        }
        string tag = content[componentStart..tagEnd];
        int nameRel = tag.IndexOf("name=\"", StringComparison.Ordinal);
        if (nameRel < 0)
        {
            return (0, 0, false);
        }
        int start = componentStart + nameRel + "name=\"".Length;
        int endQuote = content.IndexOf('"', start);
        if (endQuote < 0)
        {
            return (0, 0, false);
        }
        return (start, endQuote, true);
    }

    internal static bool isIdentifierStart(char ch) => ch == '_' || ch == '$' || ch is >= 'A' and <= 'Z' || ch is >= 'a' and <= 'z';

    internal static bool isIdentifierPart(char ch) => isIdentifierStart(ch) || ch is >= '0' and <= '9';
}
