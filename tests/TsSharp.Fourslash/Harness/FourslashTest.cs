// Ported from TypeScript v7.1.2: tsc/internal/fourslash/fourslash.go (the session of a test, navigation, options)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Fourslash;

/// <summary>Go: <c>scriptInfo</c>: the client's copy of a file.</summary>
internal sealed class scriptInfo : Script
{
    internal readonly RootedFilePath fileName;
    internal string content;
    internal LSPLineMap lineMap;
    internal int version = 1;

    internal scriptInfo(RootedFilePath fileName, string content)
    {
        this.fileName = fileName;
        this.content = content;
        lineMap = LsConvUtil.ComputeLSPLineStarts(content);
    }

    internal void editContent(TextChange change)
    {
        content = change.ApplyTo(content);
        lineMap = LsConvUtil.ComputeLSPLineStarts(content);
        version++;
    }

    public string Text() => content;

    public string OriginalText() => content;

    public SpanMapping.SpanMap? SpanMap() => null;

    public RootedFilePath FileName() => fileName;

    public RootedFilePath OriginalFileName() => fileName;

    internal string GetLineContent(int line)
    {
        int numLines = lineMap.LineStarts.Length;
        if (line < 0 || line >= numLines) return "";
        int start = lineMap.LineStarts[line];
        int end = line + 1 < numLines ? lineMap.LineStarts[line + 1] : content.Length;
        return content[start..end].TrimEnd('\r', '\n');
    }
}

/// <summary>Go: <c>testConverters</c>: the client's own view of positions, always UTF-8 as in Go's harness.</summary>
internal sealed class testConverters(Func<RootedFilePath, LSPLineMap> getLineMap)
{
    internal readonly Converters Converters = new(PositionEncodingKind.UTF8, getLineMap);

    internal Position PositionToLineAndCharacter(Script script, int position) => Converters.ToLSPPosition(script, position).position;

    internal int LineAndCharacterToPosition(Script script, Position position)
    {
        MappedPosition<Script>[] positions = Converters.FromLSPPosition(script, position, SpanMapping.Feature.All);
        return positions.Length == 1 ? positions[0].Position : throw new InvalidOperationException("fourslash script must have exactly one position projection");
    }

    internal Range ToLSPRange(Script script, TextRange range) => Converters.ToLSPRange(script, range).range;
}

internal sealed class FourslashOptions
{
    public ClientCapabilities? Capabilities;
    public InitializeParams? InitializeParams;
    public ContentMapping.Spawner? ContentMapperSpawner;
    public bool RunExternalCode;

    /// <summary>
    /// Makes every textDocument/diagnostic request also emit the program and compare the diagnostics before and after
    /// emit, e.g. to catch ones added by the emit resolver.
    /// </summary>
    public DiagnosticFlakeLogLevel? TrackFlakyDiagnostics;
}

/// <summary>
/// Go: <c>FourslashTest</c>. The tests are translated from Go, so the members have Go's names and order of parameters.
/// Dispose is Go's <c>done()</c>: it compares the baselines.
/// </summary>
internal sealed partial class FourslashTest : IDisposable
{
    internal static readonly RootedDirectoryPath rootDir = TsPathUtil.RootedDirectoryPathFromNormalized("/");

    private const string showCodeLensLocationsCommandName = "typescript.showCodeLensLocations";

    private readonly T test;
    /// <summary>Whether tests run through a real server.</summary>
    internal static bool UsesServer { get; set; }

    private readonly IFourslashClient client;
    private readonly Vfs.IFS vfs;

    private readonly TestData testData; // !!! consolidate test files from test data and script info
    private readonly Dictionary<string, StringBuilder> baselines = [];
    private MultiMap<string, RangeMarker>? rangesByText;
    private readonly HashSet<RootedFilePath> openFiles = [];

    private readonly Dictionary<RootedFilePath, scriptInfo> scriptInfos = [];
    private readonly testConverters converters;

    private readonly bool stateEnableFormatting = true;
    private bool reportFormatOnTypeCrash = true;
    private UserPreferences userPreferences = UserPreferences.Default;
    private Position currentCaretPosition;
    private string? lastKnownMarkerName;
    private RootedFilePath activeFilename;
    private Position? selectionEnd;

    private ClientCapabilities? capabilities;
    private bool isStradaServer; // Whether this is a fourslash server test in Strada. !!! Remove once we don't need to diff baselines.

    // Semantic token configuration
    private readonly string[] semanticTokenTypes = defaultSemanticTokenTypes();
    private readonly string[] semanticTokenModifiers = defaultSemanticTokenModifiers();

    public static FourslashTest NewFourslash(T t, ClientCapabilities? capabilities, string content) =>
        new(t, content, new FourslashOptions { Capabilities = capabilities });

    public static FourslashTest NewFourslashWithOptions(T t, string content, FourslashOptions? options) =>
        new(t, content, options ?? new FourslashOptions());

    /// <summary>Go: <c>newFourslash</c>.</summary>
    private FourslashTest(T t, string content, FourslashOptions options)
    {
        test = t;
        string fileName = getBaseFileNameFromTest(t) + TsPathUtil.ExtensionTs;
        var testfs = new Dictionary<string, Vfs.VfsTest.MapFile>();
        testData = TestParser.ParseTestData(t, content, fileName);
        foreach (TestFileInfo file in testData.Files)
        {
            // Dynamic files (e.g., untitled:) shouldn't be added to the VFS
            if (!file.fileName.IsDynamic()) testfs[file.fileName.AsString()] = new Vfs.VfsTest.MapFile { Data = Encoding.UTF8.GetBytes(file.Content) };
            scriptInfos[file.fileName] = new scriptInfo(file.fileName, file.Content);
        }

        foreach ((string link, string target) in testData.Symlinks)
        {
            testfs[TsPathUtil.GetNormalizedAbsolutePath(link, rootDir)] =
                Vfs.VfsTest.MapFS.Symlink(TsPathUtil.GetNormalizedAbsolutePath(target, rootDir));
        }

        // !!! use default compiler options for inferred project as base
        var compilerOptions = new CompilerOptions
        {
            SkipDefaultLibCheck = Tristate.TSTrue,
            Target = ScriptTarget.LatestStandard,
            Jsx = JsxEmit.Preserve,
        };
        var harnessOptions = new Baselines.Harness.HarnessOptions { CaseSensitivity = CaseSensitivity.CaseSensitive, CurrentDirectory = rootDir };
        Baselines.Harness.ProgramBuilder.SetOptionsFromTestConfig(testData.GlobalOptions, compilerOptions, harnessOptions, rootDir, allowUnknownOptions: true);
        if (testData.GlobalOptions.GetValueOrDefault("tsc") is { Length: > 0 } commandLines)
        {
            foreach (string commandLine in commandLines.Split(',')) Baselines.Tsc.TestSys.AddFilesOfBuild(testfs, commandLine.Split(' '));
        }
        Baselines.Harness.ProgramBuilder.SkipUnsupportedCompilerOptions(compilerOptions);

        Vfs.IoVfs.IFsWithSys fsFromMap = Vfs.VfsTest.VfsTestUtil.FromMap(testfs, harnessOptions.CaseSensitivity);
        vfs = Bundled.BundledUtil.WrapFS(fsFromMap);
        converters = new testConverters(name => scriptInfos.GetValueOrDefault(name)?.lineMap!);
        client = UsesServer
            ? new ServerClient(rootDir, vfs, compilerOptions, options.ContentMapperSpawner)
            : new InProcessClient(rootDir, vfs, compilerOptions, options.ContentMapperSpawner);
        initialize(t, options);

        if (testData.isStateBaseliningEnabled())
        {
            // Single baseline, so initialize project state baseline too
            state = new stateBaseline(fsFromMap);
            return;
        }
        foreach (TestFileInfo file in testData.Files)
        {
            if (file.open) openFile(t, file.fileName);
        }
        activeFilename = testData.Files[0].fileName;
    }

    private bool isDone;

    /// <summary>Go: the function that <c>NewFourslash</c> returns. A test may call it, too.</summary>
    public void Dispose()
    {
        if (isDone) return;
        isDone = true;
        client.Dispose();
        // DIVERGENCE: Go compares the baselines of a test that already failed, too; this would only repeat the failure.
        if (!test.IsAborted) verifyBaselines(test);
    }

    internal static string getBaseFileNameFromTest(T t)
    {
        string name = t.Name();
        name = name[(name.LastIndexOf('/') + 1)..];
        if (name.StartsWith("Test", StringComparison.Ordinal)) name = name["Test".Length..];
        name = StringUtil.LowerFirstChar(name);

        // Special case: TypeScript has "callHierarchyFunctionAmbiguity.N" with periods
        return name switch
        {
            "callHierarchyFunctionAmbiguity1" => "callHierarchyFunctionAmbiguity.1",
            "callHierarchyFunctionAmbiguity2" => "callHierarchyFunctionAmbiguity.2",
            "callHierarchyFunctionAmbiguity3" => "callHierarchyFunctionAmbiguity.3",
            "callHierarchyFunctionAmbiguity4" => "callHierarchyFunctionAmbiguity.4",
            "callHierarchyFunctionAmbiguity5" => "callHierarchyFunctionAmbiguity.5",
            _ => name,
        };
    }

    private void initialize(T t, FourslashOptions options)
    {
        var initializationOptions = new InitializationOptions
        {
            CodeLensShowLocationsCommandName = showCodeLensLocationsCommandName,
            TrackFlakyDiagnostics = options.TrackFlakyDiagnostics,
        };
        if (options.RunExternalCode) initializationOptions.RunExternalCode = true;
        var @params = new InitializeParams
        {
            Locale = "en-US",
            InitializationOptions = new InitializationOptionsOrNull(initializationOptions),
        };
        if (options.InitializeParams is not null)
        {
            @params.RootUri = options.InitializeParams.RootUri;
            @params.RootPath = options.InitializeParams.RootPath;
            @params.WorkspaceFolders = options.InitializeParams.WorkspaceFolders;
        }
        if (options.RunExternalCode) @params.RootUri = new DocumentUriOrNull((DocumentUri)"file:///");
        @params.Capabilities = getCapabilitiesWithDefaults(options.Capabilities);
        capabilities = @params.Capabilities;
        (_, JsonRpc.ResponseError? error) = client.SendRequest(Methods.InitializeInfo, @params);
        if (error is not null) t.Fatal($"Initialize request returned error: {error}");
        client.SendNotification(Methods.InitializedInfo, new InitializedParams());
    }

    // ---- requests ----------------------------------------------------------------------------------------------

    /// <summary>Go: <c>sendRequest</c> and <c>sendRequestAndBaselineWorker</c>.</summary>
    private TResult sendRequest<TParams, TResult>(T t, RequestInfo<TParams, TResult> info, TParams @params, bool baselineProjects = true)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
    {
        string prefix = getCurrentPositionPrefix();
        if (baselineProjects) baselineState();
        baselineRequestOrNotification(info.Method, @params);
        (TResult result, JsonRpc.ResponseError? error) = client.SendRequest(info, @params);
        if (baselineProjects) baselineState();
        if (error is not null && (info.Method != Method.TextDocumentOnTypeFormatting || reportFormatOnTypeCrash))
        {
            t.Fatal($"{prefix}{info.Method} request returned error: {error}");
        }
        return result;
    }

    private void sendNotification<TParams>(NotificationInfo<TParams> info, TParams @params, Action? updateOpenFiles = null) where TParams : ILspValue<TParams>
    {
        if (info.Method != Method.TextDocumentDidChange)
        {
            // This is called eg when doing typeText = which is series of edits and formatting - which becomes non deterministic "after state"
            // The notification can only guarantee before state and thats what it baselines, but in case of type it creates
            // multiple edits which results in getting different state -based on if the snapshot was updated or not at the time of formatting requests
            // So this is used for all the incremental edits - to baseline only request data but not project state between those edits
            baselineState();
            updateOpenFiles?.Invoke();
        }
        baselineRequestOrNotification(info.Method, @params);
        client.SendNotification(info, @params);
    }

    private TextDocumentIdentifier activeDocument() => documentOf(activeFilename);

    private static TextDocumentIdentifier documentOf(RootedFilePath fileName) => new() { Uri = LsConvUtil.FileNameToDocumentURI(fileName) };

    // ---- options -----------------------------------------------------------------------------------------------

    public UserPreferences GetOptions() => userPreferences;

    public void Configure(T t, UserPreferences config)
    {
        // We send 'js/ts' by default because that is what we expect the primary config to be in vscode and VS (one
        // set of preferences for both languages). This should be fine in fourslash since tests that need
        // multiple options usually send reconfiguration commands for each `verify` anyways
        userPreferences = config;
        sendNotification(Methods.WorkspaceDidChangeConfigurationInfo, new DidChangeConfigurationParams
        {
            Settings = new Dictionary<string, object?> { ["js/ts"] = sortedByKey(config.ToConfig()) },
        });
    }

    /// <summary>As Go writes a map.</summary>
    private static Dictionary<string, object?> sortedByKey(Dictionary<string, object?> map)
    {
        var keys = new List<string>(map.Keys);
        GoSort.SortFunc(keys, StringUtil.CompareCodePoints);
        var result = new Dictionary<string, object?>(map.Count);
        foreach (string key in keys) result.Add(key, map[key] is Dictionary<string, object?> inner ? sortedByKey(inner) : map[key]);
        return result;
    }

    /// <summary>Returns the action that restores the options.</summary>
    public Action ConfigureWithReset(T t, UserPreferences config)
    {
        UserPreferences originalConfig = userPreferences;
        Configure(t, config);
        return () => Configure(t, originalConfig);
    }

    /// <summary>Go: <c>if preferences != nil { defer f.ConfigureWithReset(t, *preferences)() }</c>.</summary>
    private Deferred configureUntilDisposed(T t, UserPreferences? preferences) =>
        // DIVERGENCE: after a failure Go still restores the options; the test is over then.
        new(preferences is null ? static () => { } : resetUnlessAborted(t, ConfigureWithReset(t, preferences)));

    private static Action resetUnlessAborted(T t, Action reset) => () =>
    {
        if (!t.IsAborted) reset();
    };

    public void MarkTestAsStradaServer() => isStradaServer = true;

    // ---- navigation --------------------------------------------------------------------------------------------

    public void GoToMarkerOrRange(T t, MarkerOrRange markerOrRange) => goToMarker(t, markerOrRange);

    public void GoToMarker(T t, string markerName) => goToMarker(t, markerNamed(t, markerName));

    private Marker markerNamed(T t, string markerName)
    {
        if (!testData.MarkerPositions.TryGetValue(markerName, out Marker? marker)) t.Fatal($"Marker '{markerName}' not found");
        return marker;
    }

    private void goToMarker(T t, MarkerOrRange markerOrRange)
    {
        ensureActiveFile(t, markerOrRange.FileName());
        goToPosition(markerOrRange.LSPos());
        lastKnownMarkerName = markerOrRange.GetName();
    }

    public void GoToEOF(T t)
    {
        scriptInfo script = getScriptInfo(activeFilename);
        goToPosition(converters.PositionToLineAndCharacter(script, script.content.Length));
    }

    public void GoToBOF(T t) => goToPosition(default);

    // UTF16: Go's position is a byte offset; the tests that call this have only ASCII before it.
    public void GoToPosition(T t, int position) => goToPosition(converters.PositionToLineAndCharacter(getScriptInfo(activeFilename), position));

    private void goToPosition(Position position)
    {
        currentCaretPosition = position;
        selectionEnd = null;
    }

    public void GoToEachMarker(T t, string[]? markerNames, Action<Marker, int> action)
    {
        Marker[] markers = markerNames is null or [] ? Markers() : Array.ConvertAll(markerNames, name => markerNamed(t, name));
        for (int i = 0; i < markers.Length; i++)
        {
            goToMarker(t, markers[i]);
            action(markers[i], i);
        }
    }

    /// <summary>For the test of GoToEachMarker: the caret has just been moved to the marker.</summary>
    internal bool IsAt(Marker marker) => currentCaretPosition == marker.LSPos() && lastKnownMarkerName == marker.GetName() && selectionEnd is null;

    internal void SelectForTest(Position end) => selectionEnd = end;

    public void GoToEachRange(T t, Action<T, RangeMarker> action)
    {
        foreach (RangeMarker rangeMarker in Ranges())
        {
            goToPosition(rangeMarker.LSRange.Start);
            action(t, rangeMarker);
        }
    }

    public void GoToRangeStart(T t, RangeMarker rangeMarker)
    {
        openFile(t, rangeMarker.FileName());
        goToPosition(rangeMarker.LSRange.Start);
    }

    public void GoToSelect(T t, string startMarkerName, string endMarkerName)
    {
        Marker startMarker = markerNamed(t, startMarkerName);
        Marker endMarker = markerNamed(t, endMarkerName);
        if (startMarker.FileName() != endMarker.FileName()) t.Fatal($"Markers '{startMarkerName}' and '{endMarkerName}' are in different files");
        ensureActiveFile(t, startMarker.FileName());
        goToPosition(startMarker.LSPosition);
        selectionEnd = endMarker.LSPosition;
    }

    public void GoToSelectRange(T t, RangeMarker rangeMarker)
    {
        GoToRangeStart(t, rangeMarker);
        selectionEnd = rangeMarker.LSRange.End;
    }

    public void GoToFile(T t, string filename) => openFile(t, TsPathUtil.ToRootedFilePath(filename, rootDir));

    public void GoToFileNumber(T t, int index)
    {
        if (index < 0 || index >= testData.Files.Count) t.Fatal($"File index {index} out of range (0-{testData.Files.Count - 1})");
        openFile(t, testData.Files[index].fileName);
    }

    public Marker[] Markers() => testData.Markers;

    public string[] MarkerNames()
    {
        var names = new List<string>();
        foreach (Marker marker in testData.Markers)
        {
            if (marker.Name is not null) names.Add(marker.Name);
        }
        return [.. names];
    }

    public Marker? MarkerByName(T t, string name) => testData.MarkerPositions.GetValueOrDefault(name);

    public RangeMarker[] Ranges() => testData.Ranges;

    private List<RangeMarker> getRangesInFile(RootedFilePath fileName)
    {
        var rangesInFile = new List<RangeMarker>();
        foreach (RangeMarker rangeMarker in testData.Ranges)
        {
            if (rangeMarker.FileName() == fileName) rangesInFile.Add(rangeMarker);
        }
        return rangesInFile;
    }

    private void ensureActiveFile(T t, RootedFilePath filename)
    {
        if (activeFilename == filename) return;
        if (openFiles.Contains(filename)) activeFilename = filename;
        else openFile(t, filename);
    }

    public void CloseFileOfMarker(T t, string markerName)
    {
        Marker marker = markerNamed(t, markerName);
        if (activeFilename == marker.FileName()) activeFilename = default;
        if (testData.Files.Find(file => file.fileName == marker.FileName()) is { } testFile)
        {
            scriptInfos[testFile.fileName] = new scriptInfo(testFile.fileName, testFile.Content);
        }
        else
        {
            scriptInfos.Remove(marker.FileName());
        }
        closeFile(marker.FileName());
    }

    private void closeFile(RootedFilePath fileName)
    {
        sendNotification(Methods.TextDocumentDidCloseInfo, new DidCloseTextDocumentParams { TextDocument = documentOf(fileName) }, () => openFiles.Remove(fileName));
    }

    private void openFile(T t, RootedFilePath filename)
    {
        scriptInfo? script = getOrLoadScriptInfo(filename);
        if (script is null) t.Fatal($"File {filename.AsString()} not found in test data");
        activeFilename = filename;
        sendDidOpen(filename, script.content);
        baselineProjectsAfterNotification(t, filename);
    }

    private void sendDidOpen(RootedFilePath filename, string text)
    {
        sendNotification(Methods.TextDocumentDidOpenInfo, new DidOpenTextDocumentParams
        {
            TextDocument = new TextDocumentItem
            {
                Uri = LsConvUtil.FileNameToDocumentURI(filename),
                LanguageId = getLanguageKind(filename.AsString()),
                Text = text,
            },
        }, () => openFiles.Add(filename));
    }

    private static LanguageKind getLanguageKind(string filename)
    {
        if (TsPathUtil.FileExtensionIsOneOf(filename, [TsPathUtil.ExtensionTs, TsPathUtil.ExtensionMts, TsPathUtil.ExtensionCts,
            TsPathUtil.ExtensionDmts, TsPathUtil.ExtensionDcts, TsPathUtil.ExtensionDts]))
        {
            return LanguageKind.TypeScript;
        }
        if (TsPathUtil.FileExtensionIsOneOf(filename, [TsPathUtil.ExtensionJs, TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionCjs])) return LanguageKind.JavaScript;
        if (TsPathUtil.FileExtensionIs(filename, TsPathUtil.ExtensionJsx)) return LanguageKind.JavaScriptReact;
        if (TsPathUtil.FileExtensionIs(filename, TsPathUtil.ExtensionTsx)) return LanguageKind.TypeScriptReact;
        if (TsPathUtil.FileExtensionIs(filename, TsPathUtil.ExtensionJson)) return LanguageKind.JSON;
        return LanguageKind.TypeScript; // !!! should we error in this case?
    }

    private scriptInfo getScriptInfo(RootedFilePath fileName) => scriptInfos.GetValueOrDefault(fileName)!;

    private scriptInfo? getOrLoadScriptInfo(RootedFilePath fileName)
    {
        if (scriptInfos.TryGetValue(fileName, out scriptInfo? script)) return script;
        (string content, bool ok) = vfs.ReadFile(fileName);
        return ok ? scriptInfos[fileName] = new scriptInfo(fileName, content) : null;
    }

    private string getCurrentPositionPrefix() => lastKnownMarkerName is not null
        ? $"At marker '{lastKnownMarkerName}': "
        : $"At position {activeFilename.AsString()}(Ln {currentCaretPosition.Line}, Col {currentCaretPosition.Character}): ";

    private static void assertDeepEqual(T t, object? actual, object? expected, string prefix, params string[] ignored)
    {
        string diff = Comparison.Diff.Compare(actual, expected, ignored);
        if (diff != "") t.Fatal($"{prefix}:\n{diff}");
    }
}
