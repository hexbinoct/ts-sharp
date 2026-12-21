// Go-exact declaration (.d.ts) emit tests with the real checker on both sides. Each case of
// tests/fixtures/dtsoracle/cases.json (written by cases.py) is a small program; tests/fixtures/dtsoracle/expected.txt
// was produced by tsgo v7.1.2 running the same harness (zz_dtsoracle_test.go.txt, via run.sh: a `go test -overlay`,
// nothing written into the reference checkout). For every case: parse and bind every file, create one Checker, print
// every file's checker diagnostics and the global diagnostics ("check"), then emit every non-declaration file as the
// emitter does for emitDeclarationOnly (fresh EmitContext, the checker's EmitResolver, the declaration transformer,
// the emitter's declaration PrinterOptions with LF newlines) and print the .d.ts text and the declaration
// diagnostics ("decl"). DtsProgram mirrors the harness's dtsProgram, including its module resolution.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.Parsing;
using TsSharp.Printing;
using TsSharp.Symlinks;
using TsSharp.Transformers.Declarations;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Transformers;

/// <summary>The Go harness's dtsProgram: a checker.Program and declarations.DeclarationEmitHost over in-memory files.</summary>
internal sealed class DtsProgram : TsSharp.Checking.Program, DeclarationEmitHost
{
    internal CompilerOptions opts;
    internal List<SourceFile> files = new();
    internal Dictionary<string, SourceFile> byName = new();

    public ParsedCommandLine GetRedirectForResolution(HasFileName file) => null;
    public bool SourceFileMayBeEmitted(SourceFile sourceFile, bool forceDtsEmit) => !sourceFile.IsDeclarationFile;
    public ModuleKind GetEmitSyntaxForUsageLocation(HasFileName sourceFile, Node usageLocation) => moduleFormat(sourceFile);
    public RootedDirectoryPath CommonSourceDirectory() => TsPathUtil.RootedDirectoryPathFromNormalized("/");
    public string ContentMapperExtensionForFileName(RootedFilePath fileName) => "";
    public ExtensionRewrite[] ContentMapperExtensionRewrites() => null;
    public ResolvedModule GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier) => GetResolvedModule(file, moduleSpecifier.Text(), moduleFormat(file));
    public bool FileExists(RootedFilePath path) => byName.ContainsKey(path.AsString());
    public RootedDirectoryPath BaseDirectory() => TsPathUtil.RootedDirectoryPathFromNormalized("/");
    public RootedDirectoryPath GetGlobalTypingsCacheLocation() => default;
    public RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname) => default;
    public KnownSymlinks GetSymlinkCache() => null;
    public InfoCacheEntry GetPackageJsonInfo(RootedFilePath pkgJsonPath) => null;
    public RootedFilePath[] GetRedirectTargets(PathKey path) => null;
    public RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file) => default;
    public SourceOutputAndProjectReference GetProjectReferenceFromSource(PathKey path) => null;
    public Dictionary<string, bool> GetPackagesMap() => null;
    public SourceOutputAndProjectReference GetProjectReferenceFromOutputDts(PathKey path) => null;
    public CaseSensitivity CaseSensitivity() => TsSharp.TsPath.CaseSensitivity.CaseSensitive;
    public CompilerOptions Options() => opts;
    public SourceFile[] SourceFiles() => files.ToArray();

    public void BindSourceFiles()
    {
        foreach (var file in files)
        {
            if (!file.IsBound())
            {
                BinderUtil.BindSourceFile(file);
            }
        }
    }

    // The module format of a file: the emit module kind, except that under node16..nodenext a file is CommonJS unless it
    // is .mts/.mjs (there are no package.json files).
    private ModuleKind moduleFormat(HasFileName file)
    {
        var kind = opts.GetEmitModuleKind();
        if (kind >= ModuleKind.Node16 && kind <= ModuleKind.NodeNext)
        {
            var name = file.FileName().AsString();
            if (name.EndsWith(".mts", StringComparison.Ordinal) || name.EndsWith(".mjs", StringComparison.Ordinal))
            {
                return ModuleKind.ESNext;
            }
            return ModuleKind.CommonJS;
        }
        return kind;
    }

    public ModuleKind GetEmitModuleFormatOfFile(HasFileName sourceFile) => moduleFormat(sourceFile);
    public ModuleKind GetImpliedNodeFormatForEmit(HasFileName sourceFile) => moduleFormat(sourceFile);
    public ModuleKind GetDefaultResolutionModeForFile(HasFileName sourceFile) => moduleFormat(sourceFile);
    public ModuleKind GetModeForUsageLocation(HasFileName sourceFile, Node location) => moduleFormat(sourceFile);

    private static string extensionOf(string name)
    {
        foreach (var ext in new[] { TsPathUtil.ExtensionDts, TsPathUtil.ExtensionTs, TsPathUtil.ExtensionTsx, TsPathUtil.ExtensionJs, TsPathUtil.ExtensionJsx })
        {
            if (name.EndsWith(ext, StringComparison.Ordinal))
            {
                return ext;
            }
        }
        return "";
    }

    public ResolvedModule GetResolvedModule(HasFileName currentSourceFile, string moduleReference, ModuleKind mode)
    {
        string[] candidates;
        if (moduleReference.StartsWith("./", StringComparison.Ordinal) || moduleReference.StartsWith("../", StringComparison.Ordinal) || moduleReference.StartsWith('/'))
        {
            var @base = TsPathUtil.NormalizePath(TsPathUtil.CombinePaths(TsPathUtil.GetDirectoryPath(currentSourceFile.FileName().AsString()), moduleReference));
            if (@base.EndsWith(".js", StringComparison.Ordinal))
            {
                var stem = @base.Substring(0, @base.Length - 3);
                candidates = [stem + ".ts", stem + ".tsx", stem + ".d.ts", @base];
            }
            else if (@base.EndsWith(".ts", StringComparison.Ordinal) || @base.EndsWith(".tsx", StringComparison.Ordinal))
            {
                candidates = [@base];
            }
            else
            {
                candidates = [@base + ".ts", @base + ".tsx", @base + ".d.ts", @base + ".js", @base + ".jsx", @base + "/index.ts", @base + "/index.d.ts", @base + "/index.js"];
            }
        }
        else
        {
            candidates = ["/node_modules/" + moduleReference + "/index.d.ts", "/node_modules/" + moduleReference + ".d.ts", "/node_modules/@types/" + moduleReference + "/index.d.ts"];
        }
        foreach (var c in candidates)
        {
            if (byName.ContainsKey(c))
            {
                return new ResolvedModule
                {
                    ResolvedFileName = (RootedFilePath)c,
                    Extension = extensionOf(c),
                    IsExternalLibraryImport = c.Contains("/node_modules/", StringComparison.Ordinal),
                };
            }
        }
        return null;
    }

    public SourceFile GetSourceFile(RootedFilePath fileName) => byName.GetValueOrDefault(fileName.AsString());
    public SourceFile GetSourceFileForResolvedModule(ResolvedModule resolved) => byName.GetValueOrDefault(resolved.ResolvedFileName.AsString());
    public SourceFileMetaData GetSourceFileMetaData(PathKey path) => default;
    public Node GetImportHelpersImportSpecifier(PathKey path) => null;
    public (string moduleReference, Node specifier) GetJSXRuntimeImportSpecifier(PathKey path) => ("", null);
    public Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> GetResolvedModules() => null;
    public bool IsSourceFileDefaultLibrary(PathKey path) => false;

    // declarations.DeclarationEmitHost
    public SourceFile GetSourceFileFromReference(SourceFile origin, FileReference @ref) =>
        byName.GetValueOrDefault(TsPathUtil.NormalizePath(TsPathUtil.CombinePaths(TsPathUtil.GetDirectoryPath(origin.FileName().AsString()), @ref.FileName)));

    private sealed class DtsOutputPaths(RootedFilePath dts, RootedFilePath js) : TsSharp.Transformers.Declarations.OutputPaths
    {
        public RootedFilePath DeclarationFilePath() => dts;
        public RootedFilePath JsFilePath() => js;
    }

    public TsSharp.Transformers.Declarations.OutputPaths GetOutputPathsFor(SourceFile file, bool forceDtsPaths)
    {
        var name = file.FileName().AsString();
        return new DtsOutputPaths((RootedFilePath)DeclarationPath(name), (RootedFilePath)(Stem(name) + ".js"));
    }

    internal static string Stem(string name)
    {
        foreach (var ext in new[] { ".d.ts", ".tsx", ".jsx", ".ts", ".js", ".mts", ".cts", ".mjs", ".cjs" })
        {
            if (name.EndsWith(ext, StringComparison.Ordinal))
            {
                return name.Substring(0, name.Length - ext.Length);
            }
        }
        return name;
    }

    internal static string DeclarationPath(string name)
    {
        if (name.EndsWith(".mts", StringComparison.Ordinal) || name.EndsWith(".mjs", StringComparison.Ordinal))
        {
            return Stem(name) + ".d.mts";
        }
        if (name.EndsWith(".cts", StringComparison.Ordinal) || name.EndsWith(".cjs", StringComparison.Ordinal))
        {
            return Stem(name) + ".d.cts";
        }
        return Stem(name) + ".d.ts";
    }
}

public class DeclarationsEmitTests
{
    private static string FixtureDir()
    {
        for (var dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "dtsoracle");
            if (File.Exists(Path.Combine(candidate, "cases.json")))
            {
                return candidate;
            }
        }
        return null;
    }

    // The bundled lib files of the reference checkout (cases with "libs"); DTS_LIBS overrides.
    private static string LibsDir()
    {
        var env = Environment.GetEnvironmentVariable("DTS_LIBS");
        if (!string.IsNullOrEmpty(env))
        {
            return env;
        }
        for (var dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "external", "TypeScript", "tsc", "internal", "bundled", "libs");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    internal sealed class Case
    {
        internal string Name;
        internal Dictionary<string, string> Files;
        internal Dictionary<string, JsonElement> Options;
        internal List<string> Libs;
        internal List<string> Order;
    }

    private static readonly Dictionary<string, ModuleKind> s_modules = new()
    {
        ["none"] = ModuleKind.None, ["commonjs"] = ModuleKind.CommonJS, ["amd"] = ModuleKind.AMD, ["umd"] = ModuleKind.UMD,
        ["system"] = ModuleKind.System, ["es2015"] = ModuleKind.ES2015, ["es6"] = ModuleKind.ES2015, ["es2020"] = ModuleKind.ES2020,
        ["es2022"] = ModuleKind.ES2022, ["esnext"] = ModuleKind.ESNext, ["node16"] = ModuleKind.Node16, ["node18"] = ModuleKind.Node18,
        ["node20"] = ModuleKind.Node20, ["nodenext"] = ModuleKind.NodeNext, ["preserve"] = ModuleKind.Preserve,
    };

    private static readonly Dictionary<string, ScriptTarget> s_targets = new()
    {
        ["es5"] = ScriptTarget.ES5, ["es2015"] = ScriptTarget.ES2015, ["es6"] = ScriptTarget.ES2015, ["es2016"] = ScriptTarget.ES2016,
        ["es2017"] = ScriptTarget.ES2017, ["es2018"] = ScriptTarget.ES2018, ["es2019"] = ScriptTarget.ES2019, ["es2020"] = ScriptTarget.ES2020,
        ["es2021"] = ScriptTarget.ES2021, ["es2022"] = ScriptTarget.ES2022, ["es2023"] = ScriptTarget.ES2023, ["es2024"] = ScriptTarget.ES2024,
        ["es2025"] = ScriptTarget.ES2025, ["esnext"] = ScriptTarget.ESNext,
    };

    private static CompilerOptions options(Case c)
    {
        var opts = new CompilerOptions
        {
            Strict = Tristate.TSTrue,
            Declaration = Tristate.TSTrue,
            EmitDeclarationOnly = Tristate.TSTrue,
            Target = ScriptTarget.ESNext,
            Module = ModuleKind.ESNext,
        };
        var keys = new List<string>(c.Options.Keys);
        keys.Sort(string.CompareOrdinal);
        foreach (var k in keys)
        {
            var v = c.Options[k];
            Tristate tri() => v.GetBoolean() ? Tristate.TSTrue : Tristate.TSFalse;
            switch (k)
            {
                case "strict": opts.Strict = tri(); break;
                case "strictNullChecks": opts.StrictNullChecks = tri(); break;
                case "noImplicitAny": opts.NoImplicitAny = tri(); break;
                case "isolatedDeclarations": opts.IsolatedDeclarations = tri(); break;
                case "stripInternal": opts.StripInternal = tri(); break;
                case "allowJs": opts.AllowJs = tri(); break;
                case "checkJs": opts.CheckJs = tri(); break;
                case "exactOptionalPropertyTypes": opts.ExactOptionalPropertyTypes = tri(); break;
                case "experimentalDecorators": opts.ExperimentalDecorators = tri(); break;
                case "useDefineForClassFields": opts.UseDefineForClassFields = tri(); break;
                case "esModuleInterop": opts.ESModuleInterop = tri(); break;
                case "allowSyntheticDefaultImports": opts.AllowSyntheticDefaultImports = tri(); break;
                case "noImplicitThis": opts.NoImplicitThis = tri(); break;
                case "noImplicitOverride": opts.NoImplicitOverride = tri(); break;
                case "isolatedModules": opts.IsolatedModules = tri(); break;
                case "verbatimModuleSyntax": opts.VerbatimModuleSyntax = tri(); break;
                case "strictPropertyInitialization": opts.StrictPropertyInitialization = tri(); break;
                case "strictBuiltinIteratorReturn": opts.StrictBuiltinIteratorReturn = tri(); break;
                case "removeComments": opts.RemoveComments = tri(); break;
                case "noUnusedLocals": opts.NoUnusedLocals = tri(); break;
                case "noUnusedParameters": opts.NoUnusedParameters = tri(); break;
                case "allowUnreachableCode": opts.AllowUnreachableCode = tri(); break;
                case "rewriteRelativeImportExtensions": opts.RewriteRelativeImportExtensions = tri(); break;
                case "allowImportingTsExtensions": opts.AllowImportingTsExtensions = tri(); break;
                case "module":
                    opts.Module = s_modules.TryGetValue(v.GetString(), out var m) ? m : throw new InvalidOperationException("unknown module " + v.GetString());
                    break;
                case "target":
                    opts.Target = s_targets.TryGetValue(v.GetString(), out var t) ? t : throw new InvalidOperationException("unknown target " + v.GetString());
                    break;
                default:
                    throw new InvalidOperationException("unknown option " + k);
            }
        }
        return opts;
    }

    private static void writeDiag(StringBuilder b, string indent, string kind, Diagnostic d)
    {
        var file = d.File() != null ? d.File().FileName().AsString() : "-";
        b.Append(indent).Append(kind).Append(' ').Append(file).Append(' ').Append(d.Pos()).Append(' ').Append(d.Len())
            .Append(" TS").Append(d.Code()).Append(' ').Append(d.MessageKey())
            .Append(" [").Append(string.Join("|", d.MessageArgs() ?? [])).Append("]\n");
        foreach (var ch in d.MessageChain() ?? [])
        {
            writeDiag(b, indent + "  ", "chain", ch);
        }
        foreach (var r in d.RelatedInformation() ?? [])
        {
            writeDiag(b, indent + "  ", "related", r);
        }
    }

    internal static string RunCase(Case c)
    {
        var b = new StringBuilder();
        try
        {
            b.Append("=== ").Append(c.Name).Append('\n');
            var files = new Dictionary<string, string>();
            var names = new List<string>();
            foreach (var lib in c.Libs ?? [])
            {
                files["/__lib/" + lib] = File.ReadAllText(Path.Combine(LibsDir(), lib));
                names.Add("/__lib/" + lib);
            }
            foreach (var (n, text) in c.Files)
            {
                files[n] = text;
            }
            if (c.Order != null)
            {
                names.AddRange(c.Order);
            }
            else
            {
                var others = new List<string>();
                var mains = new List<string>();
                foreach (var n in c.Files.Keys)
                {
                    if (n == "/lib.d.ts")
                    {
                        continue;
                    }
                    if (n.StartsWith("/main.", StringComparison.Ordinal))
                    {
                        mains.Add(n);
                    }
                    else
                    {
                        others.Add(n);
                    }
                }
                others.Sort(string.CompareOrdinal);
                mains.Sort(string.CompareOrdinal);
                if (c.Files.ContainsKey("/lib.d.ts"))
                {
                    names.Add("/lib.d.ts");
                }
                names.AddRange(others);
                names.AddRange(mains);
            }
            var opts = options(c);
            var p = new DtsProgram { opts = opts };
            foreach (var n in names)
            {
                var fileName = TsPathUtil.RootedFilePathFromNormalized(n);
                var f = ParserUtil.ParseSourceFile(new SourceFileParseOptions
                {
                    FileName = fileName,
                    PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseSensitive, (RootedPath)fileName),
                    ExternalModuleIndicatorOptions = AstUtil.GetExternalModuleIndicatorOptions(fileName, opts, default),
                }, files[n], CoreUtil.GetScriptKindFromFileName(fileName));
                p.files.Add(f);
                p.byName[n] = f;
            }
            var (ch, _) = CheckerUtil.NewChecker(p, null);
            foreach (var f in p.files)
            {
                foreach (var d in ch.GetDiagnostics(CancellationToken.None, f) ?? [])
                {
                    writeDiag(b, "", "check", d);
                }
            }
            foreach (var d in ch.GetGlobalDiagnostics() ?? [])
            {
                writeDiag(b, "", "check", d);
            }
            foreach (var f in p.files)
            {
                if (f.IsDeclarationFile)
                {
                    continue;
                }
                var dtsPath = p.GetOutputPathsFor(f, false).DeclarationFilePath();
                var emitContext = PrinterUtil.NewEmitContext();
                var resolver = ch.NewEmitResolver(emitContext);
                var tx = DeclarationsUtil.NewDeclarationTransformer(p, resolver, opts, dtsPath);
                var output = tx.TransformSourceFile(f);
                b.Append("--- ").Append(dtsPath.AsString()).Append('\n');
                var printer = PrinterUtil.NewPrinter(new PrinterOptions
                {
                    RemoveComments = opts.RemoveComments.IsTrue(),
                    NewLine = NewLineKind.LF,
                    NoEmitHelpers = true,
                    Target = opts.GetEmitScriptTarget(),
                    OnlyPrintJSDocStyle = true,
                    OmitBraceSourceMapPositions = true,
                }, default(PrintHandlers), emitContext);
                b.Append(printer.EmitSourceFile(output));
                foreach (var d in tx.GetDiagnostics() ?? [])
                {
                    writeDiag(b, "", "decl", d);
                }
            }
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            b.Append("EXCEPTION: ").Append(e.GetType().Name).Append(": ").Append(e.Message).Append('\n').Append(e.StackTrace).Append('\n');
        }
        return b.ToString();
    }

    internal static List<Case> LoadCases(string path)
    {
        var result = new List<Case>();
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var files = new Dictionary<string, string>();
            foreach (var f in c.GetProperty("files").EnumerateObject())
            {
                files[f.Name] = f.Value.GetString();
            }
            var opts = new Dictionary<string, JsonElement>();
            foreach (var o in c.GetProperty("options").EnumerateObject())
            {
                opts[o.Name] = o.Value.Clone();
            }
            List<string> strings(string key)
            {
                if (!c.TryGetProperty(key, out var e) || e.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }
                var list = new List<string>();
                foreach (var x in e.EnumerateArray())
                {
                    list.Add(x.GetString());
                }
                return list;
            }
            result.Add(new Case { Name = c.GetProperty("name").GetString(), Files = files, Options = opts, Libs = strings("libs"), Order = strings("order") });
        }
        return result;
    }

    internal static Dictionary<string, string> LoadExpected(string path)
    {
        var result = new Dictionary<string, string>();
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        var start = 0;
        while (start < text.Length)
        {
            var next = text.IndexOf("\n=== ", start, StringComparison.Ordinal);
            var end = next < 0 ? text.Length : next + 1;
            var part = text.Substring(start, end - start);
            var name = part.Substring(4, part.IndexOf('\n') - 4);
            result[name] = part;
            start = end;
        }
        return result;
    }

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        var dir = FixtureDir();
        if (dir != null)
        {
            foreach (var c in LoadCases(Path.Combine(dir, "cases.json")))
            {
                data.Add(c.Name);
            }
        }
        return data;
    }

    private static List<Case> s_cases;
    private static Dictionary<string, string> s_expected;

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void MatchesTsgo(string name)
    {
        var dir = FixtureDir();
        s_cases ??= LoadCases(Path.Combine(dir, "cases.json"));
        s_expected ??= LoadExpected(Path.Combine(dir, "expected.txt"));
        var c = s_cases.Find(x => x.Name == name);
        var expected = s_expected[name];
        var actual = RunCase(c);
        Assert.Equal(expected, actual);
    }
}
