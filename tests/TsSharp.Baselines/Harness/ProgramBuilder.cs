// Ported from TypeScript v7.1.2: tsc/internal/testrunner/test_case_parser.go (makeUnitsFromTest),
//   tsc/internal/testrunner/compiler_runner.go (newCompilerTest file selection),
//   tsc/internal/testutil/harnessutil/harnessutil.go (CompileFiles/CompileFilesEx up to program creation,
//   SetOptionsFromTestConfig, getOptionValue, parseHarnessOption, cachedCompilerHost, TracerForBaselining,
//   SkipUnsupportedCompilerOptions), following tools/oracle/harness.go step by step.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Ast;
using TsSharp.Bundled;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.Parsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;


namespace TsSharp.Baselines.Harness;

/// <summary>Go: <c>harnessutil.HarnessOptions</c>.</summary>
public sealed class HarnessOptions
{
    public CaseSensitivity CaseSensitivity;
    public string BaselineFile = "";
    public string IncludeBuiltFile = "";
    public string FileName = "";
    public List<string> LibFiles;
    public bool NoImplicitReferences;
    public RootedDirectoryPath CurrentDirectory;
    public string Symlink = "";
    public string Link = "";
    public bool NoTypesAndSymbols;
    public bool FullEmitPaths;
    public bool ReportDiagnostics;
    public bool CaptureSuggestions;
    public string TypescriptVersion = "";
    public string CheckOrder = "";

    /// <summary>Go: <c>newHarnessOptions := *harnessOptions</c> (a shallow copy).</summary>
    public HarnessOptions Clone() => (HarnessOptions)MemberwiseClone();
}

/// <summary>A program built for one test configuration, as the Go oracle builds it (tools/oracle/harness.go).</summary>
public sealed class BuiltProgram
{
    public ParsedCommandLine Config;
    public TsSharp.Compiling.Program Program;
    public RootedDirectoryPath CurrentDirectory;
    public CompilerOptions Options;
    public TracerForBaselining Tracer;

    /// <summary>The in-process content mapper host (harnessutil.CompileFilesEx), when the test runs content mappers.</summary>
    public Host ContentMapperHost;
    public Project ContentMapperProject;

    /// <summary>Whether the test configures content mappers and trusts them (runExternalCode), so the runner serves them.</summary>
    public bool UsesContentMappers => Options.RunExternalCode.IsTrue() && Config.ContentMappers() is { Length: > 0 };

    /// <summary>Go: the deferred <c>contentMapperProject.Close()</c> and <c>contentMapperHost.Close()</c> of CompileFilesEx.</summary>
    public void Close()
    {
        ContentMapperProject?.Close();
        ContentMapperHost?.Close();
        ContentMapperProject = null;
        ContentMapperHost = null;
    }
}

/// <summary>Go: <c>harnessutil.TestFile</c>.</summary>
public sealed class TestFile
{
    public string UnitName = "";
    public string Content = "";
}

/// <summary>compiler_runner.go: the parts of <c>compilerTest</c> known before harnessutil.CompileFiles runs.</summary>
public sealed class CompilerTestSetup
{
    public Dictionary<string, string> HarnessConfig;
    public RootedDirectoryPath CurrentDirectory;
    public List<TestFile> ToBeCompiled;
    public List<TestFile> OtherFiles;
    public List<TestFile> TsConfigFiles;
    public ParsedCommandLine TsConfig;
    public Dictionary<string, string> Symlinks;
    public bool HasNonDtsFiles;
}

/// <summary>Thrown where tsgo's harness calls t.Fatal (the oracle reports "fatal").</summary>
public sealed class HarnessFatal(string message) : Exception(message);

/// <summary>Thrown where tsgo's harness calls t.Skip (the oracle reports "skip: &lt;reason&gt;").</summary>
public sealed class HarnessSkip(string message) : Exception(message);

/// <summary>Go: <c>harnessutil.TracerForBaselining</c>.</summary>
public sealed class TracerForBaselining
{
    private readonly RootedDirectoryPath _currentDirectory;
    private readonly CaseSensitivity _caseSensitivity;
    private Dictionary<PathKey, bool> _packageJsonCache = [];
    private readonly StringBuilder _builder;

    /// <summary>Go: <c>harnessutil.FakeTSVersion</c>.</summary>
    public const string FakeTSVersion = "FakeTSVersion";

    public TracerForBaselining(RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity, StringBuilder builder)
    {
        _currentDirectory = currentDirectory;
        _caseSensitivity = caseSensitivity;
        _builder = builder;
    }

    public void Trace(Message msg, object[] args) => TraceWithWriter(_builder, msg.Localize(Locale.Default, args), true);

    public void TraceWithWriter(StringBuilder w, string msg, bool usePackageJsonCache) => w.Append(SanitizeTrace(msg, usePackageJsonCache)).Append('\n');

    private string SanitizeTrace(string msg, bool usePackageJsonCache)
    {
        // Version
        string versionQuoted = "'" + CoreUtil.Version() + "'";
        int vi = msg.IndexOf(versionQuoted, StringComparison.Ordinal);
        if (vi >= 0)
        {
            return string.Concat(msg.AsSpan(0, vi), "'" + FakeTSVersion + "'", msg.AsSpan(vi + versionQuoted.Length));
        }
        // caching of fs in trace to be replaces with non caching version
        const string notExistCached = "' does not exist according to earlier cached lookups.";
        if (msg.EndsWith(notExistCached, StringComparison.Ordinal))
        {
            string str = msg[..^notExistCached.Length];
            string file = str.StartsWith("File '", StringComparison.Ordinal) ? str[6..] : str;
            if (usePackageJsonCache)
            {
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (_packageJsonCache.ContainsKey(filePath))
                {
                    return msg;
                }
                _packageJsonCache[filePath] = false;
            }
            return "File '" + file + "' does not exist.";
        }
        const string existCached = "' exists according to earlier cached lookups.";
        if (msg.EndsWith(existCached, StringComparison.Ordinal))
        {
            string str = msg[..^existCached.Length];
            string file = str.StartsWith("File '", StringComparison.Ordinal) ? str[6..] : str;
            if (usePackageJsonCache)
            {
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (_packageJsonCache.ContainsKey(filePath))
                {
                    return msg;
                }
                _packageJsonCache[filePath] = true;
            }
            return "Found 'package.json' at '" + file + "'.";
        }
        if (usePackageJsonCache)
        {
            const string notExist = "' does not exist.";
            if (msg.EndsWith(notExist, StringComparison.Ordinal))
            {
                string str = msg[..^notExist.Length];
                string file = str.StartsWith("File '", StringComparison.Ordinal) ? str[6..] : str;
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (!_packageJsonCache.ContainsKey(filePath))
                {
                    _packageJsonCache[filePath] = false;
                    return msg;
                }
                return "File '" + file + "' does not exist according to earlier cached lookups.";
            }
            const string found = "Found 'package.json' at '";
            if (msg.StartsWith(found, StringComparison.Ordinal))
            {
                string str = msg[found.Length..];
                string file = str.EndsWith("'.", StringComparison.Ordinal) ? str[..^2] : str;
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (!_packageJsonCache.ContainsKey(filePath))
                {
                    _packageJsonCache[filePath] = true;
                    return msg;
                }
                return "File '" + file + "' exists according to earlier cached lookups.";
            }
        }
        return msg;
    }

    public override string ToString() => _builder.ToString();

    public void Reset() => _packageJsonCache = [];
}

/// <summary>Go: <c>harnessutil.cachedCompilerHost</c> as the oracle uses it: only lib files are cached.</summary>
internal sealed class CachingHost(CompilerHost inner) : CompilerHost
{
    private readonly record struct CacheKey(RootedFilePath FileName, PathKey Path, bool Jsx, bool Force, string Text, ScriptKind Kind);

    private static readonly ConcurrentDictionary<CacheKey, SourceFile> s_libSourceFileCache = new();

    public IFS FS() => inner.FS();

    public RootedDirectoryPath DefaultLibraryPath() => inner.DefaultLibraryPath();

    public void Trace(Message msg, params object[] args) => inner.Trace(msg, args);

    public SourceFile GetSourceFile(SourceFileParseOptions opts)
    {
        var (text, ok) = FS().ReadFile(opts.FileName);
        if (!ok)
        {
            return null;
        }
        var scriptKind = CoreUtil.GetScriptKindFromFileName(opts.FileName);
        if (scriptKind == ScriptKind.Unknown)
        {
            throw new InvalidOperationException("Unknown script kind for file  " + opts.FileName.AsString());
        }
        string fileName = opts.FileName.AsString();
        if (!TsPathUtil.ContainsPath(DefaultLibraryPath().AsString(), fileName, FS().CaseSensitivity()) && !TsPathUtil.ContainsPath(ProgramBuilder.TestLibFolder, fileName, FS().CaseSensitivity()))
        {
            return ParserUtil.ParseSourceFile(opts, text, scriptKind);
        }
        var key = new CacheKey(opts.FileName, opts.PathKey, opts.ExternalModuleIndicatorOptions.JSX, opts.ExternalModuleIndicatorOptions.Force, text, scriptKind);
        return s_libSourceFileCache.GetOrAdd(key, static (_, state) => ParserUtil.ParseSourceFile(state.opts, state.text, state.scriptKind), (opts, text, scriptKind));
    }

    public (SourceFiles files, Exception err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper) => inner.GetContentMappedSourceFiles(parseOptions, mapper);

    public Project ContentMapperProject() => inner.ContentMapperProject();

    public ParsedCommandLine GetResolvedProjectReference(RootedFilePath fileName, PathKey path) => inner.GetResolvedProjectReference(fileName, path);
}

public static partial class ProgramBuilder
{
    /// <summary>compiler_runner.go: srcFolder.</summary>
    public static readonly RootedDirectoryPath SrcFolder = TsPathUtil.RootedDirectoryPathFromNormalized("/.src");

    /// <summary>harnessutil.go: testLibFolder.</summary>
    public const string TestLibFolder = "/.lib";

    [GeneratedRegex(@"reference[\t\n\f\r ]path", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencesRegex();

    private static readonly bool s_parallelPrograms = Environment.GetEnvironmentVariable("TSSHARP_PARALLEL_PROGRAMS") is not null;

    private static Dictionary<string, byte[]> s_testLibFolderMap;
    private static readonly object s_testLibFolderLock = new();

    /// <summary>harnessutil.go: testLibFolderMap.</summary>
    private static Dictionary<string, byte[]> TestLibFolderMap(string testDataPath)
    {
        lock (s_testLibFolderLock)
        {
            if (s_testLibFolderMap == null)
            {
                var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                string root = testDataPath + "/tests/lib";
                foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    string rel = f[(root.Length + 1)..].Replace('\\', '/');
                    map[TestLibFolder + "/" + rel] = File.ReadAllBytes(f);
                }
                s_testLibFolderMap = map;
            }
            return s_testLibFolderMap;
        }
    }

    private sealed class TestCaseContent
    {
        public List<TestUnit> TestUnitData;
        public ParsedCommandLine TsConfig;
        public TestUnit TsConfigFileUnitData;
        public Dictionary<string, string> Symlinks;
    }

    /// <summary>test_case_parser.go: makeUnitsFromTest.</summary>
    private static TestCaseContent MakeUnitsFromTest(string code, string fileName, Dictionary<string, string> configuration)
    {
        ParsedTestFiles parsed = TestCaseParser.ParseTestFilesAndSymlinks(code, fileName);
        var testUnits = parsed.Units;
        var symlinks = parsed.Symlinks;

        var currentDirectory = SrcFolder;
        if (parsed.CurrentDirectory.Length != 0)
        {
            currentDirectory = TsPathUtil.ToRootedDirectoryPath(parsed.CurrentDirectory, SrcFolder);
        }

        var allFiles = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var data in testUnits)
        {
            allFiles[TsPathUtil.ToRootedFilePath(data.Name, currentDirectory).AsString()] = data.Content;
        }
        // tsoptionstest.NewVFSWithSymlinks
        foreach (var (link, target) in symlinks)
        {
            allFiles[TsPathUtil.GetNormalizedAbsolutePath(link, currentDirectory)] = MapFS.Symlink(TsPathUtil.GetNormalizedAbsolutePath(target, currentDirectory));
        }
        IFS configFS = VfsTestUtil.FromMap(allFiles, TsPathUtil.CaseSensitive);

        string runExternalCode = null;
        if (configuration == null || !configuration.TryGetValue("runexternalcode", out runExternalCode))
        {
            parsed.GlobalOptions.TryGetValue("runexternalcode", out runExternalCode);
        }
        CompilerOptions existingOptions = null;
        if (runExternalCode == "true")
        {
            existingOptions = new CompilerOptions { RunExternalCode = Tristate.TSTrue };
        }

        ParsedCommandLine tsConfig = null;
        TestUnit tsConfigFileUnitData = null;
        for (int i = 0; i < testUnits.Count; i++)
        {
            var data = testUnits[i];
            if (CompilerTestLoader.GetConfigNameFromFileName(data.Name) != "")
            {
                var configFileName = TsPathUtil.ToRootedFilePath(data.Name, currentDirectory);
                var path = configFS.CaseSensitivity().PathKey(configFileName.AsPath());
                var configJson = ParserUtil.ParseSourceFile(new SourceFileParseOptions
                {
                    FileName = configFileName,
                    PathKey = path,
                }, data.Content, ScriptKind.JSON);
                var tsConfigSourceFile = new TsConfigSourceFile { SourceFile = configJson };
                var configDir = configFileName.Directory();
                tsConfig = TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
                    tsConfigSourceFile,
                    TsOptionsUtil.NewDefaultParseConfigHost(configFS),
                    configDir,
                    existingOptions,
                    null,
                    null,
                    null);
                tsConfigFileUnitData = data;
                testUnits.RemoveAt(i);
                break;
            }
        }

        return new TestCaseContent
        {
            TestUnitData = testUnits,
            TsConfig = tsConfig,
            TsConfigFileUnitData = tsConfigFileUnitData,
            Symlinks = symlinks,
        };
    }

    /// <summary>compiler_runner.go: createHarnessTestFile.</summary>
    private static TestFile CreateHarnessTestFile(TestUnit unit, RootedDirectoryPath currentDirectory) => new()
    {
        UnitName = TsPathUtil.ToRootedFilePath(unit.Name, currentDirectory).AsString(),
        Content = unit.Content,
    };

    /// <summary>
    /// test_case_parser.go makeUnitsFromTest + compiler_runner.go newCompilerTest up to (not including)
    /// harnessutil.CompileFiles: which units are compiled, which are other files on the VFS, the tsconfig.
    /// </summary>
    public static CompilerTestSetup NewCompilerTest(string filePath, string content, NamedTestConfiguration namedConfiguration)
    {
        Dictionary<string, string> configuration = null;
        if (namedConfiguration != null)
        {
            configuration = new Dictionary<string, string>(namedConfiguration.Config, StringComparer.Ordinal);
        }
        var payload = MakeUnitsFromTest(content, filePath, configuration);

        // newCompilerTest
        var harnessConfig = configuration;
        var currentDirectory = SrcFolder;
        if (harnessConfig != null && harnessConfig.TryGetValue("currentdirectory", out var rawCurrentDirectory) && rawCurrentDirectory != "")
        {
            currentDirectory = TsPathUtil.ToRootedDirectoryPath(rawCurrentDirectory, SrcFolder);
        }
        var units = payload.TestUnitData;
        var toBeCompiled = new List<TestFile>();
        var otherFiles = new List<TestFile>();
        var tsConfigFiles = new List<TestFile>();
        ParsedCommandLine tsConfig = null;
        bool hasNonDtsFiles = units.Exists(static unit => !TsPathUtil.FileExtensionIs(unit.Name, TsPathUtil.ExtensionDts));
        if (payload.TsConfig != null)
        {
            tsConfig = payload.TsConfig;
            tsConfigFiles.Add(CreateHarnessTestFile(payload.TsConfigFileUnitData, currentDirectory));
            foreach (var unit in units)
            {
                var name = TsPathUtil.ToRootedFilePath(unit.Name, currentDirectory);
                if (Array.IndexOf(tsConfig.ParsedConfig.FileNames ?? [], name) >= 0)
                {
                    toBeCompiled.Add(CreateHarnessTestFile(unit, currentDirectory));
                }
                else
                {
                    otherFiles.Add(CreateHarnessTestFile(unit, currentDirectory));
                }
            }
        }
        else
        {
            if (harnessConfig != null && harnessConfig.TryGetValue("baseurl", out var baseUrl) && !TsPathUtil.IsRootedDiskPath(baseUrl))
            {
                harnessConfig["baseurl"] = TsPathUtil.ToRootedDirectoryPath(baseUrl, currentDirectory).AsString();
            }
            var lastUnit = units[^1];
            if ((harnessConfig != null && harnessConfig.TryGetValue("noimplicitreferences", out var nir) && nir != "") ||
                lastUnit.Content.Contains("require(", StringComparison.Ordinal) ||
                ReferencesRegex().IsMatch(lastUnit.Content))
            {
                toBeCompiled.Add(CreateHarnessTestFile(lastUnit, currentDirectory));
                for (int i = 0; i < units.Count - 1; i++)
                {
                    otherFiles.Add(CreateHarnessTestFile(units[i], currentDirectory));
                }
            }
            else
            {
                foreach (var unit in units)
                {
                    toBeCompiled.Add(CreateHarnessTestFile(unit, currentDirectory));
                }
            }
        }
        return new CompilerTestSetup
        {
            HarnessConfig = harnessConfig,
            CurrentDirectory = currentDirectory,
            ToBeCompiled = toBeCompiled,
            OtherFiles = otherFiles,
            TsConfigFiles = tsConfigFiles,
            TsConfig = tsConfig,
            Symlinks = payload.Symlinks,
            HasNonDtsFiles = hasNonDtsFiles,
        };
    }

    /// <summary>harnessutil.CompileFiles: the default test options plus the test configuration's options.</summary>
    public static (CompilerOptions compilerOptions, HarnessOptions harnessOptions) GetCompileFilesOptions(Dictionary<string, string> testConfig, ParsedCommandLine tsconfig, RootedDirectoryPath currentDirectory)
    {
        CompilerOptions compilerOptions = null;
        if (tsconfig != null)
        {
            compilerOptions = tsconfig.ParsedConfig.CompilerOptions?.Clone();
        }
        compilerOptions ??= new CompilerOptions();
        // Set default options for tests
        if (compilerOptions.NewLine == NewLineKind.None)
        {
            compilerOptions.NewLine = NewLineKind.CRLF;
        }
        if (compilerOptions.SkipDefaultLibCheck == Tristate.TSUnknown)
        {
            compilerOptions.SkipDefaultLibCheck = Tristate.TSTrue;
        }
        compilerOptions.NoErrorTruncation = Tristate.TSTrue;
        var harnessOptions = new HarnessOptions { CaseSensitivity = TsPathUtil.CaseSensitive, CurrentDirectory = currentDirectory };
        if (testConfig != null)
        {
            SetOptionsFromTestConfig(testConfig, compilerOptions, harnessOptions, currentDirectory, false);
        }
        return (compilerOptions, harnessOptions);
    }

    /// <summary>harnessutil.CompileFilesEx up to the compiler host: the root file names, the test file system and the
    /// parsed command line.</summary>
    public static (ParsedCommandLine config, IFS fs) CreateCompileFilesInputs(
        string testDataPath,
        List<TestFile> inputFiles,
        List<TestFile> otherFiles,
        HarnessOptions harnessOptions,
        CompilerOptions compilerOptions,
        RootedDirectoryPath currentDirectory,
        Dictionary<string, string> symlinks,
        ParsedCommandLine tsconfig)
    {
        var programFileNames = new List<RootedFilePath>();
        foreach (var file in inputFiles)
        {
            var fileName = TsPathUtil.ToRootedFilePath(file.UnitName, currentDirectory);
            if (!fileName.ExtensionIs(TsPathUtil.ExtensionJson) && !fileName.ExtensionIs(TsPathUtil.ExtensionTsBuildInfo))
            {
                programFileNames.Add(fileName);
            }
        }
        // Performance optimization; avoid copying in the /.lib folder if the test doesn't need it.
        bool includeLibDir = inputFiles.Exists(static file => file.Content.Contains(TestLibFolder + "/", StringComparison.Ordinal));
        foreach (var libFile in harnessOptions.LibFiles ?? [])
        {
            if (libFile == "lib.d.ts" && compilerOptions.NoLib != Tristate.TSTrue)
            {
                continue;
            }
            programFileNames.Add(currentDirectory.ResolveFile(TsPathUtil.CombinePaths(TestLibFolder, libFile)));
            includeLibDir = true;
        }
        var contentMappers = tsconfig?.ParsedConfig?.ContentMappers;

        var testfs = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var file in inputFiles)
        {
            testfs[TsPathUtil.GetNormalizedAbsolutePath(file.UnitName, currentDirectory)] = file.Content;
        }
        foreach (var file in otherFiles)
        {
            testfs[TsPathUtil.GetNormalizedAbsolutePath(file.UnitName, currentDirectory)] = file.Content;
        }
        foreach (var (src, target) in symlinks ?? [])
        {
            testfs[TsPathUtil.GetNormalizedAbsolutePath(src, currentDirectory)] = MapFS.Symlink(TsPathUtil.GetNormalizedAbsolutePath(target, currentDirectory));
        }
        if (includeLibDir)
        {
            foreach (var (k, v) in TestLibFolderMap(testDataPath))
            {
                testfs[k] = new MapFile { Data = v };
            }
        }
        IFS fsys = VfsTestUtil.FromMap(testfs, harnessOptions.CaseSensitivity);
        fsys = BundledUtil.WrapFS(fsys);

        TsConfigSourceFile configFile = null;
        ProjectReference[] projectReferences = null;
        if (tsconfig != null)
        {
            configFile = tsconfig.ConfigFile;
            projectReferences = tsconfig.ProjectReferences();
        }
        var baseDirectory = currentDirectory;
        if (tsconfig != null && !tsconfig.BaseDirectory().IsEmpty)
        {
            baseDirectory = tsconfig.BaseDirectory();
        }
        var config = TsOptionsUtil.NewParsedCommandLine(compilerOptions, programFileNames.ToArray(), projectReferences, baseDirectory, harnessOptions.CaseSensitivity);
        config.ParsedConfig.ContentMappers = contentMappers;
        config.ConfigFile = configFile;
        if (tsconfig != null)
        {
            config.Errors = tsconfig.Errors;
        }
        return (config, fsys);
    }

    /// <summary>
    /// tools/oracle/harness.go buildProgramFiles: compiler_runner.go runSingleConfigTest/newCompilerTest and
    /// harnessutil.CompileFiles/CompileFilesEx up to (and including) program construction. When
    /// <paramref name="traceResolution"/> is set, the host traces into a <see cref="TracerForBaselining"/> like the
    /// runner's (harnessutil.createCompilerHost).
    /// </summary>
    /// <remarks>
    /// With <paramref name="runContentMappers"/>, content mappers of a test that sets runExternalCode are served in-process
    /// by the test mappers (contentmappertest), as harnessutil.CompileFilesEx does; the caller closes the result. The Go
    /// oracle builds its program dumps without them, so the program comparison leaves this off.
    /// </remarks>
    public static BuiltProgram Build(string testDataPath, string filePath, string content, NamedTestConfiguration namedConfiguration, bool traceResolution, bool runContentMappers = false)
    {
        var setup = NewCompilerTest(filePath, content, namedConfiguration);
        var currentDirectory = setup.CurrentDirectory;
        var (compilerOptions, harnessOptions) = GetCompileFilesOptions(setup.HarnessConfig, setup.TsConfig, currentDirectory);
        var (config, fsys) = CreateCompileFilesInputs(testDataPath, setup.ToBeCompiled, setup.OtherFiles, harnessOptions, compilerOptions, currentDirectory, setup.Symlinks, setup.TsConfig);
        TracerForBaselining tracer = null;
        Action<Message, object[]> trace = null;
        if (traceResolution)
        {
            tracer = new TracerForBaselining(currentDirectory, fsys.CaseSensitivity(), new StringBuilder());
            trace = tracer.Trace;
        }
        var (contentMapperHost, contentMapperProject) = runContentMappers ? NewContentMapperHost(compilerOptions, config) : (null, null);
        var host = new CachingHost(CompilerUtil.NewCompilerHost(fsys, TsPathUtil.RootedDirectoryPathFromNormalized(BundledUtil.LibPath), null, trace, contentMapperProject));
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            // TSSHARP_PARALLEL_PROGRAMS: build with the parallel work groups instead (determinism check).
            ProgramConfig = new ProgramConfig { Config = config, SingleThreaded = s_parallelPrograms ? Tristate.TSFalse : Tristate.TSTrue },
            ProgramHosts = new ProgramHosts { Host = host },
        });
        if (err != null)
        {
            contentMapperProject?.Close();
            contentMapperHost?.Close();
            throw new HarnessFatal(err.Message);
        }
        return new BuiltProgram
        {
            Config = config,
            Program = program,
            CurrentDirectory = currentDirectory,
            Options = config.CompilerOptions(),
            Tracer = tracer,
            ContentMapperHost = contentMapperHost,
            ContentMapperProject = contentMapperProject,
        };
    }

    /// <summary>
    /// harnessutil.CompileFilesEx: content mappers, when trusted (runExternalCode), are served in-process by the test
    /// mappers (contentmappertest). The caller closes the project, then the host. Both are null when the test runs none.
    /// </summary>
    public static (Host host, Project project) NewContentMapperHost(CompilerOptions compilerOptions, ParsedCommandLine config)
    {
        if (!compilerOptions.RunExternalCode.IsTrue() || config.ContentMappers() is not { Length: > 0 })
        {
            return (null, null);
        }
        Host host = ContentMapperUtil.NewHost(Context.Background, ContentMapperTestUtil.NewSpawner(), Locale.Default);
        Project project = host.Project(new ProjectSpec
        {
            ConfigFileName = config.ConfigName(),
            Mappers = config.ContentMappers(),
            CompilerOptions = config.CompilerOptions(),
        });
        return (host, project);
    }

    // harnessutil.go: compilerOptions (OptionsDeclarations plus the harness-only boolean compiler options).
    private static readonly CommandLineOption[] s_extraCompilerOptions =
    [
        new CommandLineOption { Name = "allowNonTsExtensions", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "noErrorTruncation", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "suppressOutputPathCheck", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "noCheck", Kind = CommandLineOptionKind.Boolean },
    ];

    // harnessutil.go: harnessCommandLineOptions.
    private static readonly CommandLineOption[] s_harnessCommandLineOptions =
    [
        new CommandLineOption { Name = "useCaseSensitiveFileNames", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "baselineFile", Kind = CommandLineOptionKind.String },
        new CommandLineOption { Name = "includeBuiltFile", Kind = CommandLineOptionKind.String },
        new CommandLineOption { Name = "fileName", Kind = CommandLineOptionKind.String },
        new CommandLineOption { Name = "libFiles", Kind = CommandLineOptionKind.List },
        new CommandLineOption { Name = "noImplicitReferences", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "currentDirectory", Kind = CommandLineOptionKind.String },
        new CommandLineOption { Name = "symlink", Kind = CommandLineOptionKind.String },
        new CommandLineOption { Name = "link", Kind = CommandLineOptionKind.String },
        new CommandLineOption { Name = "noTypesAndSymbols", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "fullEmitPaths", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "reportDiagnostics", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "captureSuggestions", Kind = CommandLineOptionKind.Boolean },
        new CommandLineOption { Name = "checkOrder", Kind = CommandLineOptionKind.String },
    ];

    private static readonly string[] s_checkOrders = ["default", "reverse", "isolated", "typesfirst", "editorfirst"];

    private static CommandLineOption GetCommandLineOption(string option)
    {
        foreach (var decl in TsOptionsUtil.OptionsDeclarations)
        {
            if (string.Equals(decl.Name, option, StringComparison.OrdinalIgnoreCase)) return decl;
        }
        foreach (var decl in s_extraCompilerOptions)
        {
            if (string.Equals(decl.Name, option, StringComparison.OrdinalIgnoreCase)) return decl;
        }
        return null;
    }

    private static CommandLineOption GetHarnessOption(string name)
    {
        foreach (var decl in s_harnessCommandLineOptions)
        {
            if (string.Equals(decl.Name, name, StringComparison.OrdinalIgnoreCase)) return decl;
        }
        return null;
    }

    /// <summary>harnessutil.go: SetOptionsFromTestConfig.</summary>
    public static void SetOptionsFromTestConfig(Dictionary<string, string> testConfig, CompilerOptions compilerOptions, HarnessOptions harnessOptions, RootedDirectoryPath currentDirectory, bool allowUnknownOptions)
    {
        // Go ranges over a map; options are independent of each other here.
        foreach (var (name, value) in testConfig)
        {
            if (name == "typescriptversion")
            {
                continue;
            }

            var commandLineOption = GetCommandLineOption(name);
            if (commandLineOption != null)
            {
                var parsedValue = GetOptionValue(commandLineOption, value, currentDirectory);
                TsOptionsUtil.ParseCompilerOptions(commandLineOption.Name, parsedValue, compilerOptions);
                continue;
            }
            var harnessOption = GetHarnessOption(name);
            if (harnessOption != null)
            {
                var parsedValue = GetOptionValue(harnessOption, value, currentDirectory);
                ParseHarnessOption(harnessOption.Name, parsedValue, harnessOptions);
                continue;
            }
            if (!allowUnknownOptions)
            {
                throw new HarnessFatal($"Unknown compiler option '{name}'.");
            }
        }
    }

    /// <summary>harnessutil.go: parseHarnessOption.</summary>
    private static void ParseHarnessOption(string key, object value, HarnessOptions harnessOptions)
    {
        switch (key)
        {
            case "useCaseSensitiveFileNames":
                harnessOptions.CaseSensitivity = (bool)value ? TsPathUtil.CaseSensitive : TsPathUtil.CaseInsensitive;
                break;
            case "baselineFile":
                harnessOptions.BaselineFile = (string)value;
                break;
            case "includeBuiltFile":
                harnessOptions.IncludeBuiltFile = (string)value;
                break;
            case "fileName":
                harnessOptions.FileName = (string)value;
                break;
            case "libFiles":
            {
                var list = (object[])value;
                harnessOptions.LibFiles = new List<string>(list.Length);
                foreach (var v in list)
                {
                    harnessOptions.LibFiles.Add((string)v);
                }
                break;
            }
            case "noImplicitReferences":
                harnessOptions.NoImplicitReferences = (bool)value;
                break;
            case "currentDirectory":
                harnessOptions.CurrentDirectory = TsPathUtil.ToRootedDirectoryPath((string)value, harnessOptions.CurrentDirectory);
                break;
            case "symlink":
                harnessOptions.Symlink = (string)value;
                break;
            case "link":
                harnessOptions.Link = (string)value;
                break;
            case "noTypesAndSymbols":
                harnessOptions.NoTypesAndSymbols = (bool)value;
                break;
            case "fullEmitPaths":
                harnessOptions.FullEmitPaths = (bool)value;
                break;
            case "reportDiagnostics":
                harnessOptions.ReportDiagnostics = (bool)value;
                break;
            case "captureSuggestions":
                harnessOptions.CaptureSuggestions = (bool)value;
                break;
            case "typescriptVersion":
                harnessOptions.TypescriptVersion = (string)value;
                break;
            case "checkOrder":
            {
                string order = ((string)value).ToLowerInvariant();
                if (Array.IndexOf(s_checkOrders, order) < 0)
                {
                    throw new HarnessFatal($"Unknown check order '{value}'.");
                }
                harnessOptions.CheckOrder = order;
                break;
            }
            default:
                throw new HarnessFatal($"Unknown harness option '{key}'.");
        }
    }

    /// <summary>harnessutil.go: getOptionValue.</summary>
    private static object GetOptionValue(CommandLineOption option, string value, RootedDirectoryPath cwd)
    {
        switch (option.Kind)
        {
            case CommandLineOptionKind.String:
                if (option.PathKind.IsRooted())
                {
                    return TsPathUtil.GetNormalizedAbsolutePath(value, cwd);
                }
                return value;
            case CommandLineOptionKind.Number:
                if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int numVal))
                {
                    throw new HarnessFatal($"Value for option '{option.Name}' must be a number, got: {value}");
                }
                return numVal;
            case CommandLineOptionKind.Boolean:
                switch (value.ToLowerInvariant())
                {
                    case "true":
                        return true;
                    case "false":
                        return false;
                    default:
                        throw new HarnessFatal($"Value for option '{option.Name}' must be a boolean, got: {value}");
                }
            case CommandLineOptionKind.Enum:
            {
                var (enumVal, ok) = option.EnumMap().Get(value.ToLowerInvariant());
                if (!ok)
                {
                    throw new HarnessFatal($"Value for option '{option.Name}' must be one of ..., got: {value}");
                }
                return enumVal;
            }
            case CommandLineOptionKind.List:
            case CommandLineOptionKind.ListOrElement:
            {
                var (listVal, errors) = TsOptionsUtil.ParseListTypeOption(option, value);
                if (option.Elements().PathKind.IsRooted())
                {
                    var mapped = new object[listVal?.Length ?? 0];
                    for (int i = 0; i < mapped.Length; i++)
                    {
                        mapped[i] = TsPathUtil.GetNormalizedAbsolutePath((string)listVal[i], cwd);
                    }
                    return mapped;
                }
                if (errors is { Count: > 0 })
                {
                    throw new HarnessFatal($"Unknown value '{value}' for compiler option '{option.Name}'");
                }
                return listVal;
            }
            case CommandLineOptionKind.Object:
                throw new HarnessFatal($"Object type options like '{option.Name}' are not supported");
        }
        return null;
    }

    /// <summary>harnessutil.go: SkipUnsupportedCompilerOptions (with failOnUnsupportedCompilerOptions).</summary>
    public static void SkipUnsupportedCompilerOptions(CompilerOptions options)
    {
        if (options.Module == ModuleKind.AMD)
        {
            throw new HarnessFatal($"unsupported module kind {options.Module.String()}");
        }
        if (!options.OutFile.IsEmpty)
        {
            throw new HarnessFatal($"unsupported outFile {options.OutFile.AsString()}");
        }
        switch (options.Module)
        {
            case ModuleKind.UMD:
            case ModuleKind.System:
                throw new HarnessSkip($"unsupported module kind {options.Module.String()}");
        }
        switch (options.ModuleResolution)
        {
            case ModuleResolutionKind.Node10:
            case ModuleResolutionKind.Classic:
                throw new HarnessSkip($"unsupported module resolution kind {(int)options.ModuleResolution}");
        }
        if (options.ESModuleInterop.IsFalse())
        {
            throw new HarnessSkip("esModuleInterop=false is unsupported");
        }
        if (options.AllowSyntheticDefaultImports.IsFalse())
        {
            throw new HarnessSkip("allowSyntheticDefaultImports=false is unsupported");
        }
        if (!options.BaseUrl.IsEmpty)
        {
            throw new HarnessSkip("unsupported baseUrl");
        }
        if (options.Target == ScriptTarget.ES5)
        {
            throw new HarnessSkip($"unsupported target {options.Target.String()}");
        }
        if (options.AlwaysStrict.IsFalse())
        {
            throw new HarnessSkip("alwaysStrict=false is unsupported");
        }
    }
}
