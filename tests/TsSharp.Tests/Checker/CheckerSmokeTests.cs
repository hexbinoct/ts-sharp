// End-to-end smoke test of the checker: parse + bind a few small programs, create a Checker over them, collect the
// diagnostics of every file and the global diagnostics, and print GetTypeAtLocation/TypeToString and
// GetSymbolAtLocation/SymbolToString for every identifier of /main.ts. tests/fixtures/checkersmoke/expected.txt was
// produced by tsgo v7.1.2 running the same harness (a Go test with the same smoke program) over cases.json. The Go
// harness is tests/fixtures/checkersmoke/smoke_scratch_test.go.txt; regenerate with a go overlay (nothing is written into
// the reference checkout): overlay.json = {"Replace":{"<ref>/tsc/internal/checker/smoke_scratch_test.go":"<that file>"}},
// then in <ref>/tsc: SMOKE_CASES=<cases.json> SMOKE_OUT=<expected.txt> go test -overlay overlay.json -run TestSmokeScratch ./internal/checker/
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
using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Checking;

/// <summary>The Go harness's smokeProgram: a checker.Program over in-memory files with "./x" resolving to "/x.ts".</summary>
internal sealed class SmokeProgram : TsSharp.Checking.Program
{
    internal CompilerOptions opts;
    internal List<SourceFile> files = new();
    internal Dictionary<string, SourceFile> byName = new();

    public ParsedCommandLine GetRedirectForResolution(HasFileName file) => null;
    public bool SourceFileMayBeEmitted(SourceFile sourceFile, bool forceDtsEmit) => true;
    public ModuleKind GetEmitSyntaxForUsageLocation(HasFileName sourceFile, Node usageLocation) => ModuleKind.ESNext;
    public RootedDirectoryPath CommonSourceDirectory() => TsPathUtil.RootedDirectoryPathFromNormalized("/");
    public string ContentMapperExtensionForFileName(RootedFilePath fileName) => "";
    public ExtensionRewrite[] ContentMapperExtensionRewrites() => null;
    public ResolvedModule GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier) => null;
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

    public ModuleKind GetEmitModuleFormatOfFile(HasFileName sourceFile) => ModuleKind.ESNext;
    public ModuleKind GetImpliedNodeFormatForEmit(HasFileName sourceFile) => ModuleKind.ESNext;
    public ModuleKind GetDefaultResolutionModeForFile(HasFileName sourceFile) => ModuleKind.ESNext;
    public ModuleKind GetModeForUsageLocation(HasFileName sourceFile, Node location) => ModuleKind.ESNext;

    public ResolvedModule GetResolvedModule(HasFileName currentSourceFile, string moduleReference, ModuleKind mode)
    {
        if (moduleReference.StartsWith("./", StringComparison.Ordinal))
        {
            var name = "/" + moduleReference.Substring(2) + ".ts";
            if (byName.ContainsKey(name))
            {
                return new ResolvedModule { ResolvedFileName = TsPathUtil.RootedFilePathFromNormalized(name), Extension = TsPathUtil.ExtensionTs };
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
}

public class CheckerSmokeTests
{
    private static string FixtureDir()
    {
        for (var dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "checkersmoke");
            if (File.Exists(Path.Combine(candidate, "cases.json")))
            {
                return candidate;
            }
        }
        return null;
    }

    private static void writeDiag(StringBuilder b, string indent, string kind, Diagnostic d)
    {
        var file = d.File() != null ? d.File().FileName().AsString() : "-";
        b.Append(indent).Append(kind).Append(' ').Append(file).Append(' ').Append(d.Pos()).Append(' ').Append(d.Len())
            .Append(" TS").Append(d.Code()).Append(' ').Append(d.MessageText()).Append(' ').Append(d.MessageKey())
            .Append(" [").Append(string.Join("|", d.MessageArgs() ?? [])).Append("]\n");
        foreach (var c in d.MessageChain() ?? [])
        {
            writeDiag(b, indent + "  ", "chain", c);
        }
        foreach (var r in d.RelatedInformation() ?? [])
        {
            writeDiag(b, indent + "  ", "related", r);
        }
    }

    internal static string RunCase(string name, Dictionary<string, string> files)
    {
        var b = new StringBuilder();
        b.Append("=== ").Append(name).Append('\n');
        var names = new List<string>();
        foreach (var n in files.Keys)
        {
            if (n != "/lib.d.ts" && n != "/main.ts")
            {
                names.Add(n);
            }
        }
        names.Sort(string.CompareOrdinal);
        names.Insert(0, "/lib.d.ts");
        names.Add("/main.ts");
        var p = new SmokeProgram { opts = new CompilerOptions { Strict = Tristate.TSTrue } };
        foreach (var n in names)
        {
            var fileName = TsPathUtil.RootedFilePathFromNormalized(n);
            var f = ParserUtil.ParseSourceFile(new SourceFileParseOptions
            {
                FileName = fileName,
                PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseSensitive, (RootedPath)fileName),
            }, files[n], CoreUtil.GetScriptKindFromFileName(fileName));
            p.files.Add(f);
            p.byName[n] = f;
        }
        var (ch, _) = CheckerUtil.NewChecker(p, null);
        foreach (var f in p.files)
        {
            foreach (var d in ch.GetDiagnostics(CancellationToken.None, f) ?? [])
            {
                writeDiag(b, "", "diag", d);
            }
        }
        foreach (var d in ch.GetGlobalDiagnostics() ?? [])
        {
            writeDiag(b, "", "global", d);
        }
        var main = p.byName["/main.ts"];
        Visitor visit = null;
        visit = n =>
        {
            if (AstUtil.IsIdentifier(n))
            {
                var typ = ch.GetTypeAtLocation(n);
                var ts = typ != null ? ch.TypeToString(typ) : "<nil>";
                var sym = ch.GetSymbolAtLocation(n);
                var ss = sym != null ? ch.SymbolToString(sym) : "<nil>";
                b.Append("type ").Append(n.End()).Append(' ').Append(n.Text()).Append(": ").Append(ts).Append(" | ").Append(ss).Append('\n');
            }
            n.ForEachChild(visit);
            return false;
        };
        main.AsNode().ForEachChild(visit);
        return b.ToString();
    }

    private static List<(string name, Dictionary<string, string> files)> LoadCases(string dir)
    {
        var result = new List<(string, Dictionary<string, string>)>();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "cases.json")));
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var files = new Dictionary<string, string>();
            foreach (var f in c.GetProperty("files").EnumerateObject())
            {
                files[f.Name] = f.Value.GetString();
            }
            result.Add((c.GetProperty("name").GetString(), files));
        }
        return result;
    }

    private static Dictionary<string, string> LoadExpected(string dir)
    {
        var result = new Dictionary<string, string>();
        var text = File.ReadAllText(Path.Combine(dir, "expected.txt")).Replace("\r\n", "\n");
        var parts = text.Split("=== ");
        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                continue;
            }
            var name = part.Substring(0, part.IndexOf('\n'));
            result[name] = "=== " + part;
        }
        return result;
    }

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        var dir = FixtureDir();
        if (dir != null)
        {
            foreach (var (name, _) in LoadCases(dir))
            {
                data.Add(name);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void MatchesTsgo(string name)
    {
        var dir = FixtureDir();
        var (_, files) = LoadCases(dir).Find(c => c.name == name);
        var expected = LoadExpected(dir)[name];
        var actual = RunCase(name, files);
        Assert.Equal(expected, actual);
    }
}
