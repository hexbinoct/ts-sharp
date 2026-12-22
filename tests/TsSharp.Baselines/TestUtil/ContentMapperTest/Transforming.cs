// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/transforming.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.SpanMapping;

namespace TsSharp.TestUtil.ContentMapperTest;

public static partial class ContentMapperTestUtil
{
    internal const string preamble = "const __VERSION = \"1.0.0\";\n";

    public static readonly string[] DeclaredOptions = ["target", "jsx"];

    internal const string diagnosticSource = "box";
    internal const int unclosedInterpolationCode = 1000;
}

/// <summary>Go: <c>contentmappertest.Handler</c> — implements the transforming content mapper protocol.</summary>
internal sealed class TransformingHandler : noNotifications, projectLifecycleHandler
{
    private readonly Lock mu = new();
    private Dictionary<string, OrderedMap<string, JsonValue>> compilerOptions;

    public Exception OpenProject(OpenProjectParams p)
    {
        OrderedMap<string, JsonValue> options = null;
        try
        {
            var dec = JsonUtil.NewDecoder(p.CompilerOptions ?? "");
            var map = new OrderedMap<string, JsonValue>();
            if (JsonUtil.ReadObject(dec, "collections.OrderedMap", name => map.Set(name, JsonValue.Read(dec))))
            {
                options = map;
            }
        }
        catch (JsonError e)
        {
            return e;
        }
        lock (mu)
        {
            compilerOptions ??= new Dictionary<string, OrderedMap<string, JsonValue>>(StringComparer.Ordinal);
            compilerOptions[p.ProjectHandle ?? ""] = options;
        }
        return null;
    }

    public void CloseProject(CloseProjectParams p)
    {
        lock (mu)
        {
            compilerOptions?.Remove(p.ProjectHandle ?? "");
        }
    }

    public override (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case ContentMapperUtil.MethodInitialize:
                return (ContentMapperTestUtil.initializeResult(ContentMapperTestUtil.diagnosticSource), null);
            case ContentMapperUtil.MethodTransform:
            {
                var (p, err) = ContentMapperTestUtil.Decode<TransformParams>(@params);
                if (err != null)
                {
                    return (null, err);
                }
                OrderedMap<string, JsonValue> options = null;
                lock (mu)
                {
                    compilerOptions?.TryGetValue(p.ProjectHandle ?? "", out options);
                }
                if (options == null)
                {
                    return (null, GoErrors.New("contentmappertest: project " + Semver.SemverUtil.GoQuote(p.ProjectHandle ?? "") + " is not open"));
                }
                string content = p.Content ?? "";
                var (text, mappings, diagnostics, diagnosticDirectives, transformErr) = ContentMapperTestUtil.transform(content, options);
                if (transformErr != null)
                {
                    return (null, transformErr);
                }
                return (new TransformResult
                {
                    Text = text,
                    Extension = ContentMapperTestUtil.mappedExtension(content),
                    Mappings = mappings,
                    DiagnosticDirectives = diagnosticDirectives,
                    Diagnostics = diagnostics,
                }, null);
            }
            default:
                return (null, ContentMapperTestUtil.unexpectedMethod(method));
        }
    }
}

public static partial class ContentMapperTestUtil
{
    internal static string mappedExtension(string content)
    {
        const string prefix = "// @box-extension:";
        int newline = content.IndexOf('\n');
        if (newline >= 0)
        {
            string firstLine = content[..newline];
            if (firstLine.StartsWith(prefix, StringComparison.Ordinal))
            {
                return firstLine[prefix.Length..].Trim();
            }
        }
        return ".ts";
    }

    internal static (string text, int[][] mappings, ProtocolDiagnostic[] diagnostics, DiagnosticDirectives directives, Exception err) transform(string content, OrderedMap<string, JsonValue> options)
    {
        var @virtual = new StringBuilder();
        var segments = new List<Segment>();
        List<ProtocolDiagnostic> diagnostics = null;

        @virtual.Append(preamble);

        void writeVerbatim(int from, int to)
        {
            if (to <= from)
            {
                return;
            }
            int virtualStart = @virtual.Length;
            @virtual.Append(content, from, to - from);
            segments.Add(new Segment
            {
                VirtualStart = virtualStart,
                VirtualEnd = @virtual.Length,
                OriginalStart = from,
                OriginalEnd = to,
                Kind = Kind.Verbatim,
                Features = Feature.All,
            });
        }

        void writeAtom(string value, int from, int to)
        {
            int virtualStart = @virtual.Length;
            @virtual.Append(value);
            segments.Add(new Segment
            {
                VirtualStart = virtualStart,
                VirtualEnd = @virtual.Length,
                OriginalStart = from,
                OriginalEnd = to,
                Kind = Kind.Atom,
                Features = Feature.All,
            });
        }

        int pos = 0;
        while (pos < content.Length)
        {
            int rel = content.IndexOf("#{", pos, StringComparison.Ordinal);
            if (rel < 0)
            {
                writeVerbatim(pos, content.Length);
                break;
            }
            int tokenStart = rel;

            int lineEnd = content.IndexOf('\n', tokenStart);
            if (lineEnd < 0)
            {
                lineEnd = content.Length;
            }
            int close = content.IndexOf('}', tokenStart, lineEnd - tokenStart);
            if (close < 0)
            {
                writeVerbatim(pos, tokenStart);
                writeAtom("undefined", tokenStart, lineEnd);
                diagnostics ??= [];
                diagnostics.Add(new ProtocolDiagnostic
                {
                    MessageText = "Unclosed interpolation.",
                    Start = tokenStart,
                    Length = lineEnd - tokenStart,
                    Code = unclosedInterpolationCode,
                });
                pos = lineEnd;
                continue;
            }
            int tokenEnd = close + 1;
            string name = content[(tokenStart + "#{".Length)..(tokenEnd - "}".Length)];

            writeVerbatim(pos, tokenStart);
            writeAtom(renderOption(options, name), tokenStart, tokenEnd);
            pos = tokenEnd;
        }

        SpanMap spanMap = SpanMapUtil.New(segments.ToArray());
        return (@virtual.ToString(), spanMap.Tuples(), diagnostics?.ToArray(), diagnosticDirectives(content, spanMap), null);
    }

    internal static DiagnosticDirectives diagnosticDirectives(string content, SpanMap mappings)
    {
        static DiagnosticDirectives wrap(MappedDiagnosticDirective[] directives, params UnusedExpectDirectiveDiagnostic[] unused) =>
            new() { UnusedExpectDirectiveDiagnostics = unused.Length == 0 ? null : unused, Directives = directives };

        const string invalidPrefix = "// @box-invalid-directive:";
        if (content.StartsWith(invalidPrefix, StringComparison.Ordinal))
        {
            int newline = content.IndexOf('\n');
            string firstLine = newline < 0 ? content : content[..newline];
            switch (firstLine[invalidPrefix.Length..].Trim())
            {
                case "invalid-range":
                    return wrap([new MappedDiagnosticDirective { VirtualStart = -1, Policy = DiagnosticDirectivePolicy.Ignore }]);
                case "original-range-out-of-bounds":
                    return wrap([new MappedDiagnosticDirective { OriginalStart = content.Length + 1, Policy = DiagnosticDirectivePolicy.Ignore }]);
                case "virtual-range-out-of-bounds":
                    return wrap([new MappedDiagnosticDirective { VirtualStart = 1 << 20, VirtualEnd = 1 << 20, Policy = DiagnosticDirectivePolicy.Ignore }]);
                case "invalid-policy":
                    return wrap([new MappedDiagnosticDirective { Policy = (DiagnosticDirectivePolicy)2 }]);
                case "ignore-with-unused-diagnostic":
                    return wrap([new MappedDiagnosticDirective { Policy = DiagnosticDirectivePolicy.Ignore }], new UnusedExpectDirectiveDiagnostic());
                case "expect-without-unused-diagnostic":
                    return wrap([new MappedDiagnosticDirective { Policy = DiagnosticDirectivePolicy.Expect }]);
                case "invalid-unused-diagnostic-index":
                    return wrap([new MappedDiagnosticDirective { Policy = DiagnosticDirectivePolicy.Expect, UnusedExpectDirectiveIndex = 1 }], new UnusedExpectDirectiveDiagnostic());
                case "overlap":
                    return wrap(
                    [
                        new MappedDiagnosticDirective { VirtualEnd = 2, Policy = DiagnosticDirectivePolicy.Ignore },
                        new MappedDiagnosticDirective { VirtualStart = 1, VirtualEnd = 3, Policy = DiagnosticDirectivePolicy.Ignore },
                    ]);
            }
        }
        const string ignorePrefix = "// @box-ignore";
        const string expectPrefix = "// @box-expect-error";
        var result = new List<MappedDiagnosticDirective>();
        var unusedDiagnostics = new List<UnusedExpectDirectiveDiagnostic>();
        for (int lineStart = 0; lineStart < content.Length;)
        {
            int lineEnd = content.IndexOf('\n', lineStart);
            if (lineEnd < 0)
            {
                lineEnd = content.Length;
            }
            string line = content[lineStart..lineEnd];
            string trimmed = line.Trim();
            DiagnosticDirectivePolicy policy = default;
            bool hasPolicy = false;
            int unusedDiagnosticIndex = -1;
            if (trimmed == ignorePrefix)
            {
                policy = DiagnosticDirectivePolicy.Ignore;
                hasPolicy = true;
            }
            else if (trimmed.StartsWith(expectPrefix + ":", StringComparison.Ordinal))
            {
                policy = DiagnosticDirectivePolicy.Expect;
                hasPolicy = true;
                unusedDiagnosticIndex = unusedDiagnostics.Count;
                unusedDiagnostics.Add(new UnusedExpectDirectiveDiagnostic
                {
                    Code = 2578,
                    MessageText = trimmed[(expectPrefix.Length + 1)..].Trim(),
                });
            }
            if (hasPolicy && lineEnd < content.Length)
            {
                int affectedStart = lineEnd + 1;
                int affectedLength = content.IndexOf('\n', affectedStart);
                affectedLength = affectedLength < 0 ? content.Length - affectedStart : affectedLength - affectedStart;
                MappedSpan[] virtualSpans = mappings.OriginalToVirtualSpans(CoreUtil.NewTextRange(affectedStart, affectedStart + affectedLength), Feature.All);
                if (virtualSpans is { Length: 1 })
                {
                    var directive = new MappedDiagnosticDirective
                    {
                        OriginalStart = lineStart,
                        OriginalLength = lineEnd - lineStart,
                        VirtualStart = virtualSpans[0].Span.Pos,
                        VirtualEnd = virtualSpans[0].Span.End,
                        Policy = policy,
                    };
                    if (unusedDiagnosticIndex >= 0)
                    {
                        directive.UnusedExpectDirectiveIndex = unusedDiagnosticIndex;
                    }
                    result.Add(directive);
                }
            }
            if (lineEnd == content.Length)
            {
                break;
            }
            lineStart = lineEnd + 1;
        }
        if (unusedDiagnostics.Count == 1)
        {
            for (int i = 0; i < result.Count; i++)
            {
                MappedDiagnosticDirective directive = result[i];
                directive.UnusedExpectDirectiveIndex = null;
                result[i] = directive;
            }
        }
        if (result.Count == 0 && unusedDiagnostics.Count == 0)
        {
            return null;
        }
        return wrap(result.Count == 0 ? null : result.ToArray(), unusedDiagnostics.ToArray());
    }

    internal static string renderOption(OrderedMap<string, JsonValue> options, string name)
    {
        if (options != null)
        {
            var (value, ok) = options.Get(name);
            if (ok && value.Len() > 0)
            {
                return value.Text;
            }
        }
        return "undefined";
    }
}
