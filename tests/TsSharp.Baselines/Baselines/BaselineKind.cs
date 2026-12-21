// Baseline kinds and file naming, from TypeScript v7.1.2: tsc/internal/testutil/tsbaseline/*.go and
// tsc/internal/testrunner/compiler_runner.go (verify* functions).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using TsSharp.Baselines.Harness;

namespace TsSharp.Baselines.Baselines;

/// <summary>The baseline files the compiler runner produces for one configured test. Order = order of the verify*
/// calls in compiler_runner.go runSingleConfigTest.</summary>
public enum BaselineKind
{
    /// <summary>.errors.txt (DoErrorBaseline)</summary>
    Errors,
    /// <summary>.contentmapper (DoContentMapperBaseline)</summary>
    ContentMapper,
    /// <summary>.js (DoJSEmitBaseline; includes .d.ts output)</summary>
    Js,
    /// <summary>.js.map (DoSourcemapBaseline)</summary>
    JsMap,
    /// <summary>.sourcemap.txt (DoSourcemapRecordBaseline)</summary>
    SourceMapRecord,
    /// <summary>.types (DoTypeAndSymbolBaseline)</summary>
    Types,
    /// <summary>.symbols (DoTypeAndSymbolBaseline)</summary>
    Symbols,
    /// <summary>.trace.json (DoModuleResolutionBaseline)</summary>
    Trace,
}

/// <summary>Whether a kind's baseline function runs for a configuration, and whether it then always writes a file.</summary>
public enum Applicability
{
    /// <summary>The baseline function is not called (or returns before writing): no reference file may exist.</summary>
    NotApplicable,
    /// <summary>The function runs and writes a file only when there is content (e.g. errors only if there are diagnostics).</summary>
    Possible,
    /// <summary>The function runs and practically always has content (types/symbols, trace).</summary>
    Expected,
}

public static partial class BaselineKinds
{
    public static readonly BaselineKind[] All = Enum.GetValues<BaselineKind>();

    /// <summary>Short names used on the command line and in the scoreboard.</summary>
    public static string ShortName(BaselineKind kind) => kind switch
    {
        BaselineKind.Errors => "errors",
        BaselineKind.ContentMapper => "contentmapper",
        BaselineKind.Js => "js",
        BaselineKind.JsMap => "jsmap",
        BaselineKind.SourceMapRecord => "sourcemap",
        BaselineKind.Types => "types",
        BaselineKind.Symbols => "symbols",
        BaselineKind.Trace => "trace",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string Extension(BaselineKind kind) => kind switch
    {
        BaselineKind.Errors => ".errors.txt",
        BaselineKind.ContentMapper => ".contentmapper",
        BaselineKind.Js => ".js",
        BaselineKind.JsMap => ".js.map",
        BaselineKind.SourceMapRecord => ".sourcemap.txt",
        BaselineKind.Types => ".types",
        BaselineKind.Symbols => ".symbols",
        BaselineKind.Trace => ".trace.json",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static bool TryParseShortName(string name, out BaselineKind kind)
    {
        foreach (BaselineKind k in All)
        {
            if (string.Equals(ShortName(k), name, StringComparison.OrdinalIgnoreCase))
            {
                kind = k;
                return true;
            }
        }
        kind = default;
        return false;
    }

    // tsbaseline/util.go: tsExtension = `\.tsx?$`
    [GeneratedRegex(@"\.tsx?$", RegexOptions.CultureInvariant)]
    private static partial Regex TsExtension();

    /// <summary>The baseline file name (relative to the suite folder) for a configured name such as "a(target=es5).ts".
    /// errors/types/symbols/trace/contentmapper use tsExtension.ReplaceAllString; js/jsmap/sourcemap use
    /// tspath.ChangeExtension when the name ends in .ts/.tsx. Test names always end in .ts or .tsx, so both agree.</summary>
    public static string FileName(string configuredName, BaselineKind kind) =>
        TsExtension().Replace(configuredName, Extension(kind));

    /// <summary>When the Go runner calls each baseline function (compiler_runner.go verify* and the guards at the top
    /// of each tsbaseline function).</summary>
    public static Applicability GetApplicability(ConfiguredTest test, BaselineKind kind)
    {
        EffectiveOptions o = test.Options;
        switch (kind)
        {
            case BaselineKind.Errors:
                return Applicability.Possible;
            case BaselineKind.ContentMapper:
                // Only written when the program has content-mapped files (needs a tsconfig with contentMappers).
                return test.TsConfigUnit is not null && test.TsConfigUnit.Content.Contains("contentMappers", StringComparison.Ordinal)
                    ? Applicability.Possible : Applicability.NotApplicable;
            case BaselineKind.Js:
                return test.HasNonDtsFiles && !CompilerTestLoader.SkippedEmitTests.Contains(test.Case.BaseName)
                    ? Applicability.Possible : Applicability.NotApplicable;
            case BaselineKind.JsMap:
                if (o.IsTrue("inlineSourceMap")) return Applicability.NotApplicable;
                return o.IsTrue("sourceMap") || o.GetAreDeclarationMapsEnabled() ? Applicability.Possible : Applicability.NotApplicable;
            case BaselineKind.SourceMapRecord:
                return o.IsTrue("sourceMap") || o.IsTrue("inlineSourceMap") || o.IsTrue("declarationMap")
                    ? Applicability.Possible : Applicability.NotApplicable;
            case BaselineKind.Types:
            case BaselineKind.Symbols:
                return o.NoTypesAndSymbols ? Applicability.NotApplicable : Applicability.Expected;
            case BaselineKind.Trace:
                return o.IsTrue("traceResolution") ? Applicability.Expected : Applicability.NotApplicable;
        }
        throw new ArgumentOutOfRangeException(nameof(kind));
    }

    public static IEnumerable<BaselineKind> ParseList(string list)
    {
        foreach (string part in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryParseShortName(part, out BaselineKind k)) throw new ArgumentException($"unknown baseline kind '{part}' (known: errors, contentmapper, js, jsmap, sourcemap, types, symbols, trace)");
            yield return k;
        }
    }
}
