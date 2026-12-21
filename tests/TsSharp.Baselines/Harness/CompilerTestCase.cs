// Ported (text-level parts) from TypeScript v7.1.2: tsc/internal/testrunner/compiler_runner.go,
//   tsc/internal/testrunner/test_case_parser.go (makeUnitsFromTest), harnessutil.go (EnumerateFiles, GetConfigNameFromFileName)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using TsSharp.Baselines.Infrastructure;

namespace TsSharp.Baselines.Harness;

/// <summary>How a configured test ended before any baseline was produced.</summary>
public enum ConfigStatus
{
    /// <summary>Baselines are produced.</summary>
    Ok,
    /// <summary>t.Skip (unsupported options): no baselines.</summary>
    Skip,
    /// <summary>t.Fatal (invalid options, unsupported module/outFile, harness panic): no baselines.</summary>
    Fatal,
}

/// <summary>One test file of the compiler or conformance suite.</summary>
public sealed class CompilerTestCase
{
    public required string Suite { get; init; }
    /// <summary>Absolute path with forward slashes.</summary>
    public required string FilePath { get; init; }
    /// <summary>Path relative to the suite directory (conformance has subdirectories; baselines are flat).</summary>
    public required string RelativePath { get; init; }
    public required string BaseName { get; init; }
    /// <summary>Header used in .js/.types/.symbols baselines: the path relative to tsc/testdata ("tests/cases/...").</summary>
    public required string Header { get; init; }
    public required string Content { get; init; }
    public required bool IsSkippedTest { get; init; }

    /// <summary>Set when computing configurations failed for the whole test.</summary>
    public string? CaseError { get; init; }
    public required List<ConfiguredTest> Configurations { get; init; }
}

/// <summary>One configuration of a test (compiler_runner.go: compilerTest, up to compilation).</summary>
public sealed class ConfiguredTest
{
    public required CompilerTestCase Case { get; init; }
    public required NamedTestConfiguration? Configuration { get; init; }
    /// <summary>File name with the configuration description, e.g. "foo(target=es2015).ts"; baseline names derive from it.</summary>
    public required string ConfiguredName { get; init; }
    public ConfigStatus Status { get; set; }
    public string? StatusReason { get; set; }

    public List<TestUnit> Units { get; set; } = [];
    public TestUnit? TsConfigUnit { get; set; }
    public Dictionary<string, string> Symlinks { get; set; } = [];
    public string CurrentDirectory { get; set; } = CompilerTestLoader.SrcFolder;
    /// <summary>Rooted unit names passed to the compiler ("toBeCompiled") and the other files on the VFS.</summary>
    public List<string> ToBeCompiled { get; } = [];
    public List<string> OtherFiles { get; } = [];
    public bool HasNonDtsFiles { get; set; }
    public EffectiveOptions Options { get; } = new();
}

public static partial class CompilerTestLoader
{
    /// <summary>compiler_runner.go: srcFolder.</summary>
    public const string SrcFolder = "/.src";

    /// <summary>compiler_runner.go: skippedTests.</summary>
    public static readonly HashSet<string> SkippedTests = new(StringComparer.Ordinal)
    {
        "APILibCheck.ts", "APISample_Watch.ts", "APISample_WatchWithDefaults.ts", "APISample_WatchWithOwnWatchHost.ts",
        "APISample_compile.ts", "APISample_jsdoc.ts", "APISample_linter.ts", "APISample_parseConfig.ts",
        "APISample_transform.ts", "APISample_watcher.ts",
        "preserveUnusedImports.ts", "noCrashWithVerbatimModuleSyntaxAndImportsNotUsedAsValues.ts",
        "verbatimModuleSyntaxCompat.ts", "verbatimModuleSyntaxCompat2.ts", "verbatimModuleSyntaxCompat3.ts",
        "verbatimModuleSyntaxCompat4.ts", "preserveValueImports.ts", "preserveValueImports_importsNotUsedAsValues.ts",
        "preserveValueImports_errors.ts", "preserveValueImports_mixedImports.ts", "preserveValueImports_module.ts",
        "importsNotUsedAsValues_error.ts", "alwaysStrictNoImplicitUseStrict.ts", "nonPrimitiveIndexingWithForInSupressError.ts",
        "parameterInitializerBeforeDestructuringEmit.ts", "mappedTypeUnionConstraintInferences.ts",
        "lateBoundConstraintTypeChecksCorrectly.ts", "keyofDoesntContainSymbols.ts", "noStrictGenericChecks.ts",
        "noImplicitUseStrict_umd.ts", "noImplicitUseStrict_system.ts", "noImplicitUseStrict_es6.ts",
        "noImplicitUseStrict_commonjs.ts", "noImplicitAnyIndexingSuppressed.ts", "excessPropertyErrorsSuppressed.ts",
        "moduleNoneDynamicImport.ts", "moduleNoneErrors.ts",
        "noErrorUsingImportExportModuleAugmentationInDeclarationFile1.ts",
        "noErrorUsingImportExportModuleAugmentationInDeclarationFile2.ts",
        "noErrorUsingImportExportModuleAugmentationInDeclarationFile3.ts",
        "requireOfJsonFileWithModuleEmitNone.ts", "requireOfJsonFileWithModuleNodeResolutionEmitNone.ts",
    };

    /// <summary>compiler_runner.go: skippedEmitTests (no .js baseline is produced).</summary>
    public static readonly HashSet<string> SkippedEmitTests = new(StringComparer.Ordinal)
    {
        "filesEmittingIntoSameOutput.ts", "jsFileCompilationWithJsEmitPathSameAsInput.ts", "grammarErrors.ts",
        "jsFileCompilationEmitBlockedCorrectly.ts", "jsDeclarationsReexportAliasesEsModuleInterop.ts",
        "jsFileCompilationWithoutJsExtensions.ts", "typeOnlyMerge2.ts", "typeOnlyMerge3.ts",
    };

    public static readonly string[] Suites = ["compiler", "conformance"];

    // compiler_runner.go: compilerBaselineRegex = `\.tsx?$`, requireStr, referencesRegex
    [GeneratedRegex(@"\.tsx?$", RegexOptions.CultureInvariant)]
    private static partial Regex CompilerBaselineRegex();

    [GeneratedRegex(@"reference[\t\n\f\r ]path", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencesRegex();

    /// <summary>harnessutil.go: EnumerateFiles(tests/cases/&lt;suite&gt;, `\.tsx?$`, recursive). Directory entries are
    /// visited in byte order of their names (os.ReadDir), recursing into directories in place.</summary>
    public static List<string> EnumerateTestFiles(string testDataPath, string suite)
    {
        var result = new List<string>();
        Walk(testDataPath + "/tests/cases/" + suite, result);
        return result;

        static void Walk(string dir, List<string> result)
        {
            var entries = new List<(string Name, bool IsDir)>();
            foreach (string d in Directory.EnumerateDirectories(dir)) entries.Add((Path.GetFileName(d), true));
            foreach (string f in Directory.EnumerateFiles(dir)) entries.Add((Path.GetFileName(f), false));
            entries.Sort(static (a, b) => CompareUtf8(a.Name, b.Name));
            foreach ((string name, bool isDir) in entries)
            {
                string path = dir + "/" + name;
                if (isDir) Walk(path, result);
                else if (CompilerBaselineRegex().IsMatch(path)) result.Add(path);
            }
        }
    }

    /// <summary>Go string comparison: byte-wise UTF-8 = code point order.</summary>
    public static int CompareUtf8(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
        {
            char x = a[i], y = b[i];
            if (x == y) continue;
            // Surrogates (U+D800-DFFF) encode code points above U+FFFF, which sort after U+E000-U+FFFF.
            bool xs = char.IsSurrogate(x), ys = char.IsSurrogate(y);
            if (xs != ys) return xs ? 1 : -1;
            return x < y ? -1 : 1;
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <summary>harnessutil.go: GetConfigNameFromFileName.</summary>
    public static string GetConfigNameFromFileName(string filename)
    {
        string baseLower = HarnessPath.GetBaseFileName(filename).ToLowerInvariant();
        return baseLower is "tsconfig.json" or "jsconfig.json" ? baseLower : "";
    }

    /// <summary>Loads one test file and computes its configurations, as compiler_runner.go does in
    /// getCompilerFileBasedTest + runTest + newCompilerTest (everything before compilation).</summary>
    public static CompilerTestCase Load(string testDataPath, string suite, string filePath)
    {
        string suiteDir = testDataPath + "/tests/cases/" + suite + "/";
        string baseName = HarnessPath.GetBaseFileName(filePath);
        string content = GoText.ReadFile(filePath);
        bool skipped = SkippedTests.Contains(baseName);
        var configs = new List<ConfiguredTest>();
        string? caseError = null;
        var testCase = new CompilerTestCase
        {
            Suite = suite,
            FilePath = filePath,
            RelativePath = filePath.StartsWith(suiteDir, StringComparison.Ordinal) ? filePath[suiteDir.Length..] : baseName,
            BaseName = baseName,
            Header = filePath.StartsWith(testDataPath + "/", StringComparison.Ordinal) ? filePath[(testDataPath.Length + 1)..] : filePath,
            Content = content,
            IsSkippedTest = skipped,
            Configurations = configs,
            CaseError = null,
        };
        if (skipped) return testCase;

        List<NamedTestConfiguration> named;
        try
        {
            Dictionary<string, string> settings = TestCaseParser.ExtractCompilerSettings(content);
            named = TestConfigurations.GetFileBasedTestConfigurations(settings, OptionTables.CompilerTestVaryBy);
        }
        catch (Exception e) when (e is HarnessFatalException or InvalidOperationException)
        {
            caseError = "fatal: " + e.Message;
            return new CompilerTestCase
            {
                Suite = testCase.Suite, FilePath = filePath, RelativePath = testCase.RelativePath, BaseName = baseName,
                Header = testCase.Header, Content = content, IsSkippedTest = false, Configurations = configs, CaseError = caseError,
            };
        }

        if (named.Count == 0)
        {
            configs.Add(CreateConfiguredTest(testCase, null));
        }
        else
        {
            foreach (NamedTestConfiguration config in named) configs.Add(CreateConfiguredTest(testCase, config));
        }
        return testCase;
    }

    /// <summary>compiler_runner.go: newCompilerTest configuredName: "name(config).ext".</summary>
    public static string GetConfiguredName(string basename, NamedTestConfiguration? config)
    {
        if (config is null || config.Name.Length == 0) return basename;
        string ext = HarnessPath.GetAnyExtensionFromPath(basename);
        return basename[..^ext.Length] + "(" + config.Name + ")" + ext;
    }

    private static ConfiguredTest CreateConfiguredTest(CompilerTestCase testCase, NamedTestConfiguration? config)
    {
        var test = new ConfiguredTest
        {
            Case = testCase,
            Configuration = config,
            ConfiguredName = GetConfiguredName(testCase.BaseName, config),
        };
        try
        {
            Prepare(test);
            string? unsupported = test.Options.GetUnsupportedReason();
            if (unsupported is not null)
            {
                test.Status = unsupported.StartsWith("skip", StringComparison.Ordinal) ? ConfigStatus.Skip : ConfigStatus.Fatal;
                test.StatusReason = unsupported;
            }
        }
        catch (HarnessFatalException e)
        {
            test.Status = ConfigStatus.Fatal;
            test.StatusReason = "fatal: " + e.Message;
        }
        catch (TestCaseParseException e)
        {
            test.Status = ConfigStatus.Fatal;
            test.StatusReason = "crash: " + e.Message;
        }
        return test;
    }

    /// <summary>test_case_parser.go makeUnitsFromTest + compiler_runner.go newCompilerTest + harnessutil.CompileFiles
    /// option handling (text level).</summary>
    private static void Prepare(ConfiguredTest test)
    {
        Dictionary<string, string>? harnessConfig = test.Configuration is null ? null : new Dictionary<string, string>(test.Configuration.Config, StringComparer.Ordinal);

        // makeUnitsFromTest
        ParsedTestFiles parsed = TestCaseParser.ParseTestFilesAndSymlinks(test.Case.Content, test.Case.FilePath);
        string unitDirectory = parsed.CurrentDirectory.Length != 0 ? ToRootedDirectoryPath(parsed.CurrentDirectory, SrcFolder) : SrcFolder;
        List<TestUnit> units = parsed.Units;
        TestUnit? tsConfigUnit = null;
        for (int i = 0; i < units.Count; i++)
        {
            if (GetConfigNameFromFileName(units[i].Name).Length != 0)
            {
                tsConfigUnit = units[i];
                units.RemoveAt(i);
                break;
            }
        }
        test.Units = units;
        test.TsConfigUnit = tsConfigUnit;
        test.Symlinks = parsed.Symlinks;

        // newCompilerTest
        string currentDirectory = SrcFolder;
        if (harnessConfig is not null && harnessConfig.TryGetValue("currentdirectory", out string? rawCwd) && rawCwd.Length != 0)
        {
            currentDirectory = ToRootedDirectoryPath(rawCwd, SrcFolder);
        }
        test.CurrentDirectory = currentDirectory;
        test.HasNonDtsFiles = units.Exists(static u => !HarnessPath.FileExtensionIs(u.Name, ".d.ts"));

        if (tsConfigUnit is not null)
        {
            ApplyTsConfig(test, tsConfigUnit, parsed.Units, unitDirectory);
            // TODO(port): toBeCompiled = units whose rooted name is in the tsconfig's file list (needs tsoptions
            // file matching); until then every unit is treated as a root.
            foreach (TestUnit unit in units) test.ToBeCompiled.Add(HarnessPath.GetNormalizedAbsolutePath(unit.Name, currentDirectory));
        }
        else
        {
            if (harnessConfig is not null && harnessConfig.TryGetValue("baseurl", out string? baseUrl) && !HarnessPath.IsRootedDiskPath(baseUrl))
            {
                harnessConfig["baseurl"] = ToRootedDirectoryPath(baseUrl, currentDirectory);
            }
            TestUnit lastUnit = units[^1];
            bool implicitReferences = (harnessConfig is not null && harnessConfig.TryGetValue("noimplicitreferences", out string? nir) && nir.Length != 0)
                || lastUnit.Content.Contains("require(", StringComparison.Ordinal)
                || ReferencesRegex().IsMatch(lastUnit.Content);
            if (implicitReferences)
            {
                test.ToBeCompiled.Add(HarnessPath.GetNormalizedAbsolutePath(lastUnit.Name, currentDirectory));
                for (int i = 0; i < units.Count - 1; i++) test.OtherFiles.Add(HarnessPath.GetNormalizedAbsolutePath(units[i].Name, currentDirectory));
            }
            else
            {
                foreach (TestUnit unit in units) test.ToBeCompiled.Add(HarnessPath.GetNormalizedAbsolutePath(unit.Name, currentDirectory));
            }
        }

        // harnessutil.CompileFiles: SetOptionsFromTestConfig
        if (harnessConfig is not null) test.Options.SetFromTestConfig(harnessConfig, currentDirectory);
    }

    private static string ToRootedDirectoryPath(string directory, string currentDirectory) =>
        HarnessPath.GetNormalizedAbsolutePath(directory, currentDirectory);

    private static readonly JsonDocumentOptions s_jsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 256,
    };

    /// <summary>Best-effort tsconfig.json reading (compilerOptions, following relative "extends" between test files) for
    /// the harness decisions. TODO(port): replace with TsSharp.Options (tsoptions.ParseJsonSourceFileConfigFileContent).</summary>
    private static void ApplyTsConfig(ConfiguredTest test, TestUnit configUnit, List<TestUnit> allUnits, string unitDirectory)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (TestUnit u in allUnits) files[HarnessPath.GetNormalizedAbsolutePath(u.Name, unitDirectory)] = u.Content;
        files[HarnessPath.GetNormalizedAbsolutePath(configUnit.Name, unitDirectory)] = configUnit.Content;
        ApplyConfigFile(test.Options, HarnessPath.GetNormalizedAbsolutePath(configUnit.Name, unitDirectory), files, 0);
    }

    private static void ApplyConfigFile(EffectiveOptions options, string path, Dictionary<string, string> files, int depth)
    {
        if (depth > 8 || !files.TryGetValue(path, out string? text)) return;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text, s_jsonOptions);
        }
        catch (JsonException)
        {
            return;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            if (doc.RootElement.TryGetProperty("extends", out JsonElement ext))
            {
                var bases = new List<string>();
                if (ext.ValueKind == JsonValueKind.String) bases.Add(ext.GetString()!);
                else if (ext.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement e in ext.EnumerateArray())
                    {
                        if (e.ValueKind == JsonValueKind.String) bases.Add(e.GetString()!);
                    }
                }
                foreach (string b in bases)
                {
                    if (!(b.StartsWith("./", StringComparison.Ordinal) || b.StartsWith("../", StringComparison.Ordinal) || HarnessPath.IsRootedDiskPath(b))) continue;
                    string resolved = HarnessPath.GetNormalizedAbsolutePath(b, HarnessPath.GetDirectoryPath(path));
                    if (!files.ContainsKey(resolved) && files.ContainsKey(resolved + ".json")) resolved += ".json";
                    ApplyConfigFile(options, resolved, files, depth + 1);
                }
            }
            if (doc.RootElement.TryGetProperty("compilerOptions", out JsonElement co)) options.SetFromTsConfigCompilerOptions(co);
        }
    }
}
