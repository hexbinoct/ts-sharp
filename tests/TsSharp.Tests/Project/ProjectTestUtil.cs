// Ported from TypeScript v7.1.2: tsc/internal/testutil/projecttestutil/projecttestutil.go and the mocks beside it
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Projects.Ata;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Message = TsSharp.DiagnosticMessages.Message;
using SessionInit = TsSharp.Projects.SessionInit;

namespace TsSharp.Tests.Projects;

/// <summary>Records calls, and does what the functions say. Without a function a call does nothing.</summary>
internal sealed class ClientMock : Client
{
    private readonly Lock mu = new();
    private readonly List<(WatcherID ID, FileSystemWatcher[] Watchers)> watchFilesCalls = [];
    private readonly List<WatcherID> unwatchFilesCalls = [];
    private readonly List<(Context Ctx, ContentMapperSelector[] Selectors)> registerContentMapperSelectorsCalls = [];
    private readonly List<(Context Ctx, PublishDiagnosticsParams Params)> publishDiagnosticsCalls = [];
    private readonly List<(Message Message, object[] Args)> progressStartCalls = [], progressFinishCalls = [];
    private readonly List<string> setLocaleCalls = [];
    private readonly List<TelemetryEvent> sendTelemetryCalls = [];
    private readonly List<Context> refreshDiagnosticsCalls = [], refreshInlayHintsCalls = [], refreshCodeLensCalls = [];
    private readonly List<bool> getLocaleCalls = [];

    public Func<Context, WatcherID, FileSystemWatcher[], Exception?>? WatchFilesFunc = null;
    public Func<Context, WatcherID, Exception?>? UnwatchFilesFunc = null;
    public Func<Context, ContentMapperSelector[], Exception?>? RegisterContentMapperSelectorsFunc = null;
    public Func<Context, Exception?>? RefreshDiagnosticsFunc = null;
    public Func<Context, PublishDiagnosticsParams, Exception?>? PublishDiagnosticsFunc = null;
    public Func<Context, Exception?>? RefreshInlayHintsFunc = null;
    public Func<Context, Exception?>? RefreshCodeLensFunc = null;
    public Func<Context, TelemetryEvent, Exception?>? SendTelemetryFunc = null;
    public Func<bool>? IsActiveFunc = null;
    public Action<string>? SetLocaleFunc;
    public Func<Locale>? GetLocaleFunc = null;

    private void record<T>(List<T> calls, T call)
    {
        lock (mu) calls.Add(call);
    }

    private T[] recorded<T>(List<T> calls)
    {
        lock (mu) return [.. calls];
    }

    public Exception? WatchFiles(Context ctx, WatcherID id, FileSystemWatcher[] watchers)
    {
        record(watchFilesCalls, (id, watchers));
        return WatchFilesFunc?.Invoke(ctx, id, watchers);
    }

    public Exception? UnwatchFiles(Context ctx, WatcherID id)
    {
        record(unwatchFilesCalls, id);
        return UnwatchFilesFunc?.Invoke(ctx, id);
    }

    public Exception? RegisterContentMapperSelectors(Context ctx, ContentMapperSelector[] selectors)
    {
        record(registerContentMapperSelectorsCalls, (ctx, selectors));
        return RegisterContentMapperSelectorsFunc?.Invoke(ctx, selectors);
    }

    public Exception? RefreshDiagnostics(Context ctx)
    {
        record(refreshDiagnosticsCalls, ctx);
        return RefreshDiagnosticsFunc?.Invoke(ctx);
    }

    public Exception? PublishDiagnostics(Context ctx, PublishDiagnosticsParams @params)
    {
        record(publishDiagnosticsCalls, (ctx, @params));
        return PublishDiagnosticsFunc?.Invoke(ctx, @params);
    }

    public Exception? RefreshInlayHints(Context ctx)
    {
        record(refreshInlayHintsCalls, ctx);
        return RefreshInlayHintsFunc?.Invoke(ctx);
    }

    public Exception? RefreshCodeLens(Context ctx)
    {
        record(refreshCodeLensCalls, ctx);
        return RefreshCodeLensFunc?.Invoke(ctx);
    }

    public void ProgressStart(Message message, params object[] args) => record(progressStartCalls, (message, args));

    public void ProgressFinish(Message message, params object[] args) => record(progressFinishCalls, (message, args));

    public Exception? SendTelemetry(Context ctx, TelemetryEvent telemetry)
    {
        record(sendTelemetryCalls, telemetry);
        return SendTelemetryFunc?.Invoke(ctx, telemetry);
    }

    public bool IsActive() => IsActiveFunc?.Invoke() ?? false;

    public void SetLocale(string locale)
    {
        record(setLocaleCalls, locale);
        SetLocaleFunc?.Invoke(locale);
    }

    public Locale GetLocale()
    {
        record(getLocaleCalls, true);
        return GetLocaleFunc?.Invoke() ?? default;
    }

    public (WatcherID ID, FileSystemWatcher[] Watchers)[] WatchFilesCalls() => recorded(watchFilesCalls);

    public WatcherID[] UnwatchFilesCalls() => recorded(unwatchFilesCalls);

    public (Context Ctx, ContentMapperSelector[] Selectors)[] RegisterContentMapperSelectorsCalls() => recorded(registerContentMapperSelectorsCalls);

    public (Context Ctx, PublishDiagnosticsParams Params)[] PublishDiagnosticsCalls() => recorded(publishDiagnosticsCalls);

    public (Message Message, object[] Args)[] ProgressStartCalls() => recorded(progressStartCalls);

    public (Message Message, object[] Args)[] ProgressFinishCalls() => recorded(progressFinishCalls);

    public string[] SetLocaleCalls() => recorded(setLocaleCalls);

    public TelemetryEvent[] SendTelemetryCalls() => recorded(sendTelemetryCalls);

    public Context[] RefreshDiagnosticsCalls() => recorded(refreshDiagnosticsCalls);

    public Context[] RefreshInlayHintsCalls() => recorded(refreshInlayHintsCalls);

    public Context[] RefreshCodeLensCalls() => recorded(refreshCodeLensCalls);

    public bool[] GetLocaleCalls() => recorded(getLocaleCalls);
}

internal sealed class NpmExecutorMock : NpmExecutor
{
    private readonly Lock mu = new();
    private readonly List<(RootedDirectoryPath Cwd, string[] NpmInstallArgs)> calls = [];

    public Func<Context, RootedDirectoryPath, string[], Task<(string output, Exception? err)>>? NpmInstallFunc = null;

    public Task<(string output, Exception? err)> NpmInstall(Context ctx, RootedDirectoryPath cwd, string[] args)
    {
        lock (mu) calls.Add((cwd, args));
        return NpmInstallFunc?.Invoke(ctx, cwd, args) ?? Task.FromResult(("", (Exception?)null));
    }

    public (RootedDirectoryPath Cwd, string[] NpmInstallArgs)[] NpmInstallCalls()
    {
        lock (mu) return [.. calls];
    }
}

internal sealed class TypingsInstallerSetup
{
    public string[] TypesRegistry { get; init; } = [];
    public Dictionary<string, string> PackageToFile { get; init; } = [];
}

internal sealed class SessionUtils(IFsWithSys? fsFromFileMap, IFS fs, TypingsInstallerSetup? tiOptions)
{
    private readonly ClientMock client = new();
    private readonly NpmExecutorMock npmExecutor = new();
    internal readonly LogCollector Logger = LoggingUtil.NewTestLogger();

    public IFsWithSys FsFromFileMap() => fsFromFileMap!;

    public ClientMock Client() => client;

    public NpmExecutorMock NpmExecutor() => npmExecutor;

    public IFS FS() => fs;

    public string Logs() => Logger.String();

    internal void SetupNpmExecutorForTypingsInstaller()
    {
        if (tiOptions is not null) npmExecutor.NpmInstallFunc = (_, currentDirectory, npmInstallArgs) => Task.FromResult(("", install(currentDirectory, npmInstallArgs)));
    }

    private Exception? install(RootedDirectoryPath currentDirectory, string[] npmInstallArgs)
    {
        if (npmInstallArgs.Length < 3) return new InvalidOperationException($"unexpected npm install: {currentDirectory} {string.Join(' ', npmInstallArgs)}");
        if (npmInstallArgs.Length == 3 && npmInstallArgs[2] == "types-registry@latest")
        {
            // Write typings file
            return fs.WriteFile(currentDirectory.ResolveFile("node_modules/types-registry/index.json"), createTypesRegistryFileContent());
        }
        // Find the packages: they start at index 2 and continue until we hit a flag starting with --
        for (int i = 2; i < npmInstallArgs.Length && !npmInstallArgs[i].StartsWith("--", StringComparison.Ordinal); i++)
        {
            // @types/packageName@TsVersionToUse
            string atTypesPackage = npmInstallArgs[i];
            // Remove version suffix
            int versionIndex = atTypesPackage.LastIndexOf('@');
            if (versionIndex > 6) atTypesPackage = atTypesPackage[..versionIndex]; // "@types/".length is 7, so version @ must be after
            string packageBaseName = atTypesPackage["@types/".Length..];
            if (!tiOptions!.PackageToFile.TryGetValue(packageBaseName, out string? content)) return new InvalidOperationException("content not provided for " + packageBaseName);
            if (fs.WriteFile(currentDirectory.ResolveFile("node_modules/@types/" + packageBaseName + "/index.d.ts"), content) is { } err) return err;
        }
        return null;
    }

    private string createTypesRegistryFileContent()
    {
        var builder = new StringBuilder("{\n  \"entries\": {");
        int index = 0;
        void append(string entry) => builder.Append(index++ > 0 ? "," : "").Append($"\n    \"{entry}\": {{{ProjectTestUtil.TypesRegistryConfigText()}\n    }}");
        foreach (string entry in tiOptions!.TypesRegistry) append(entry);
        foreach (string key in tiOptions.PackageToFile.Keys)
        {
            if (Array.IndexOf(tiOptions.TypesRegistry, key) < 0) append(key);
        }
        return builder.Append("\n  }\n}").ToString();
    }

    public PathKey PathKey(string fileName) => fs.CaseSensitivity().PathKey(TsPathUtil.ToRootedPath(fileName, (RootedDirectoryPath)"/"));

    /// <summary>
    /// WatchesFile reports whether any registered file watcher would match the given
    /// file path. It handles both absolute glob patterns and relative patterns with
    /// a base URI according to the test file system's case sensitivity.
    /// </summary>
    public bool WatchesFile(string filePath)
    {
        CaseSensitivity caseSensitivity = fs.CaseSensitivity();
        RootedFilePath fileName = TsPathUtil.ToRootedFilePath(filePath, (RootedDirectoryPath)"/");
        foreach ((_, FileSystemWatcher[] watchers) in client.WatchFilesCalls())
        {
            foreach (FileSystemWatcher watcher in watchers)
            {
                if (watcher.GlobPattern.Pattern is { } pattern)
                {
                    if (matches(pattern, fileName.AsString())) return true;
                }
                else if (watcher.GlobPattern.RelativePattern is { } relativePattern)
                {
                    var baseDir = (RootedDirectoryPath)(RootedPath)new DocumentUri(relativePattern.BaseUri.URI!.Value.ToString()).FileName();
                    if (caseSensitivity.RelativeFilePathFromDirectory(baseDir, fileName) is (var relativePath, true) && matches(relativePattern.Pattern, relativePath.AsString())) return true;
                }
            }
        }
        return false;

        bool matches(string pattern, string path)
        {
            (Globbing.Glob? glob, Exception? err) = Globbing.GlobUtil.Parse(caseSensitivity.Canonicalize(pattern));
            return err is null && glob!.Match(caseSensitivity.Canonicalize(path));
        }
    }
}

internal static class ProjectTestUtil
{
    internal const string TestTypingsLocation = "/home/src/Library/Caches/typescript";
    internal static readonly RootedDirectoryPath TestTypingsDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(TestTypingsLocation);

    internal static readonly Dictionary<string, string> TypesRegistryConfig = new()
    {
        ["latest"] = "1.3.0",
        ["ts2.0"] = "1.0.0",
        ["ts2.1"] = "1.0.0",
        ["ts2.2"] = "1.2.0",
        ["ts2.3"] = "1.3.0",
        ["ts2.4"] = "1.3.0",
        ["ts2.5"] = "1.3.0",
        ["ts2.6"] = "1.3.0",
        ["ts2.7"] = "1.3.0",
    };

    internal static string TypesRegistryConfigText()
    {
        var result = new StringBuilder();
        foreach ((string key, string value) in TypesRegistryConfig) result.Append(result.Length != 0 ? "," : "").Append($"\n      \"{key}\": \"{value}\"");
        return result.ToString();
    }

    internal static (Session, SessionUtils) Setup(Dictionary<string, object> files) => SetupWithTypingsInstaller(files, new TypingsInstallerSetup());

    internal static (Session, SessionUtils) SetupWithOptions(Dictionary<string, object> files, SessionOptions options) =>
        SetupWithOptionsAndTypingsInstaller(files, options, new TypingsInstallerSetup());

    internal static (Session, SessionUtils) SetupWithTypingsInstaller(Dictionary<string, object> files, TypingsInstallerSetup? tiOptions) =>
        SetupWithOptionsAndTypingsInstaller(files, null, tiOptions);

    internal static (Session, SessionUtils) SetupWithOptionsAndTypingsInstaller(Dictionary<string, object> files, SessionOptions? options, TypingsInstallerSetup? tiOptions)
    {
        (SessionInit init, SessionUtils utils) = GetSessionInitOptions(files, options, tiOptions);
        return (new Session(init), utils);
    }

    /// <summary>A session without a client, for tests that need one file system and no more.</summary>
    internal static Session NewSession(IFS fs, string currentDirectory = "/", CompilerOptions? inferredOptions = null, Spawner? spawner = null)
    {
        var session = new Session(new SessionInit
        {
            Options = new SessionOptions
            {
                CurrentDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(currentDirectory),
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                PositionEncoding = PositionEncodingKind.UTF16,
                RunExternalCode = spawner is not null,
            },
            FS = fs,
            Spawner = spawner,
        });
        if (inferredOptions is not null) session.DidChangeCompilerOptionsForInferredProjects(Context.Background, inferredOptions);
        return session;
    }

    internal static Context WithRequestID(Context ctx) => CoreUtil.WithRequestID(ctx, "0");

    internal static SessionOptions DefaultOptions(bool pushDiagnosticsEnabled = true, bool telemetryEnabled = false, TimeSpan debounceDelay = default) => new()
    {
        CurrentDirectory = (RootedDirectoryPath)"/",
        DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
        TypingsLocation = TestTypingsDirectory,
        PositionEncoding = PositionEncodingKind.UTF8,
        WatchEnabled = true,
        LoggingEnabled = true,
        PushDiagnosticsEnabled = pushDiagnosticsEnabled,
        TelemetryEnabled = telemetryEnabled,
        DebounceDelay = debounceDelay,
    };

    internal static (SessionInit init, SessionUtils utils) GetSessionInitOptions(Dictionary<string, object> files, SessionOptions? options, TypingsInstallerSetup? tiOptions, TimeProvider? time = null)
    {
        IFsWithSys fsFromFileMap = VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive);
        IFS fs = BundledUtil.WrapFS(fsFromFileMap);
        var sessionUtils = new SessionUtils(fsFromFileMap, fs, tiOptions);
        // Configure the npm executor mock to handle typings installation
        sessionUtils.SetupNpmExecutorForTypingsInstaller();
        return (
            new SessionInit
            {
                Options = options ?? DefaultOptions(),
                FS = fs,
                Client = sessionUtils.Client(),
                NpmExecutor = sessionUtils.NpmExecutor(),
                Logger = sessionUtils.Logger,
                Time = time ?? TimeProvider.System,
            },
            sessionUtils);
    }
}

/// <summary>Go: <c>atomic.Int32</c>.</summary>
internal sealed class AtomicInt
{
    private int value;

    internal int Load() => Volatile.Read(ref value);

    internal void Store(int n) => Volatile.Write(ref value, n);

    internal int Add(int n) => Interlocked.Add(ref value, n);
}

/// <summary>What the ported tests use of Go itself.</summary>
internal static class GoTest
{
    internal static readonly Context Background = Context.Background;

    /// <summary>Go: <c>t.Logf</c>.</summary>
    internal static void log(string message) => TestContext.Current.TestOutputHelper?.WriteLine(message);

    internal static T ifElse<T>(bool condition, T whenTrue, T whenFalse) => condition ? whenTrue : whenFalse;

    /// <summary>Go: <c>defer f()</c>.</summary>
    internal static IDisposable defer(Action action) => new Deferred(action);

    private sealed class Deferred(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>Go: <c>go f()</c>. On a thread of its own, with a stack for the checker.</summary>
    internal static Task go(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }, 64 << 20) { IsBackground = true }.Start();
        return done.Task;
    }

    /// <summary>Waits for tasks of <see cref="go"/>, not forever.</summary>
    internal static void wait(params Task[] tasks) => Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(60)), "timeout");

    /// <summary>Whether something is still not true after a while in which it could have become true.</summary>
    internal static bool staysPending(Task task) => !task.Wait(TimeSpan.FromMilliseconds(50));

    internal static void waitUntil(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(60)), "timeout");
}
