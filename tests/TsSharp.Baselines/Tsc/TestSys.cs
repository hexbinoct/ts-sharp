// Ported from TypeScript v7.1.2: tsc/internal/execute/tsctests/sys.go, fs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Baselines.Harness;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Incremental;
using TsSharp.Execute.Tsc;
using TsSharp.Execute.WatchManaging;
using TsSharp.Json;
using TsSharp.Localization;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Vfs.VfsTest;
using IncrementalProgram = TsSharp.Execute.Incremental.Program;

namespace TsSharp.Baselines.Tsc;

/// <summary>Go: <c>tsctests.TestClock</c>.</summary>
public sealed class TestClock : IClock
{
    private readonly DateTime start;
    private DateTime now;
    private readonly System.Threading.Lock nowMu = new();

    public TestClock(DateTime start) => this.start = start;

    public DateTime Now()
    {
        lock (nowMu)
        {
            if (now == default)
            {
                now = start;
            }
            now = now.AddSeconds(1); // Simulate some time passing
            return now;
        }
    }

    public TimeSpan SinceStart() => Now() - start;
}

/// <summary>Go: <c>tsctests.testFs</c>.</summary>
public sealed class TestFs : IFS
{
    internal readonly IFsWithSys FS;
    internal SyncSet<RootedPath> defaultLibs;
    internal SyncSet<RootedFilePath> writtenFiles = new();

    internal TestFs(IFsWithSys fs) => FS = fs;

    private void removeIgnoreLibPath(RootedPath path)
    {
        if (defaultLibs != null && defaultLibs.Has(path))
        {
            defaultLibs.Delete(path);
        }
    }

    public CaseSensitivity CaseSensitivity() => FS.CaseSensitivity();

    public bool FileExists(RootedFilePath path) => FS.FileExists(path);

    /// <summary>ReadFile reads the file specified by path and returns the content. If the file fails to be read, ok will be false.</summary>
    public (string contents, bool ok) ReadFile(RootedFilePath path)
    {
        removeIgnoreLibPath(path.AsPath());
        return readFileHandlingBuildInfo(path);
    }

    private (string contents, bool ok) readFileHandlingBuildInfo(RootedFilePath path)
    {
        var (contents, ok) = FS.ReadFile(path);
        if (ok && path.ExtensionIs(TsPathUtil.ExtensionTsBuildInfo))
        {
            // read buildinfo and modify version
            var buildInfo = new BuildInfo();
            var err = JsonUtil.Unmarshal(contents, buildInfo);
            if (err == null && buildInfo.Version == TracerForBaselining.FakeTSVersion)
            {
                buildInfo.Version = CoreUtil.Version();
                var (newContents, marshalErr) = JsonUtil.Marshal(buildInfo);
                if (marshalErr != null)
                {
                    throw new InvalidOperationException("testFs.ReadFile: failed to marshal build info after fixing version: " + marshalErr.Message);
                }
                contents = newContents;
            }
        }
        return (contents, ok);
    }

    public Exception WriteFile(RootedFilePath path, string data)
    {
        removeIgnoreLibPath(path.AsPath());
        writtenFiles.Add(path);
        return writeFileHandlingBuildInfo(path, data);
    }

    private Exception writeFileHandlingBuildInfo(RootedFilePath path, string data)
    {
        if (path.ExtensionIs(TsPathUtil.ExtensionTsBuildInfo))
        {
            var buildInfo = new BuildInfo();
            var err = JsonUtil.Unmarshal(data, buildInfo);
            if (err == null)
            {
                if (buildInfo.Version == CoreUtil.Version())
                {
                    // Change it to harnessutil.FakeTSVersion
                    buildInfo.Version = TracerForBaselining.FakeTSVersion;
                    var (newData, marshalErr) = JsonUtil.Marshal(buildInfo);
                    if (marshalErr != null)
                    {
                        return new InvalidOperationException("testFs.WriteFile: failed to marshal build info after fixing version: " + marshalErr.Message);
                    }
                    data = newData;
                }
                // Write readable build info version
                var readableErr = WriteFile(
                    path.AppendSuffix(".readable.baseline.txt"),
                    ReadableBuildInfo.ToReadableBuildInfo(buildInfo, FSDiffer.SanitizeInternalSymbolName(data)));
                if (readableErr != null)
                {
                    return new InvalidOperationException("testFs.WriteFile: failed to write readable build info: " + readableErr.Message);
                }
            }
            else
            {
                throw new InvalidOperationException("testFs.WriteFile: failed to unmarshal build info: - use underlying FS's write method if this is intended use for testcase" + err.Message);
            }
        }
        return FS.WriteFile(path, data);
    }

    public Exception AppendFile(RootedFilePath path, string data) => FS.AppendFile(path, data);

    /// <summary>Removes `path` and all its contents. Will return the first error it encounters.</summary>
    public Exception Remove(RootedPath path)
    {
        removeIgnoreLibPath(path);
        return FS.Remove(path);
    }

    public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => FS.Chtimes(path, aTime, mTime);

    public bool DirectoryExists(RootedDirectoryPath path) => FS.DirectoryExists(path);

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => FS.GetAccessibleEntries(path);

    public IFileInfo Stat(RootedPath path) => FS.Stat(path);

    public RootedPath Realpath(RootedPath path) => FS.Realpath(path);
}

/// <summary>Go: <c>tsctests.TestSys</c>.</summary>
public sealed class TestSys : ISystem, ICommandLineTesting, CommandLineTestingWithWatchBackend
{
    internal const string tscLibPath = "/home/src/tslibs/TS/Lib";

    internal static readonly string tscDefaultLibContent = """
        /// <reference no-default-lib="true"/>
        interface Boolean {}
        interface Function {}
        interface CallableFunction {}
        interface NewableFunction {}
        interface IArguments {}
        interface Number { toExponential: any; }
        interface Object {}
        interface RegExp {}
        interface String { charAt: any; }
        interface Array<T> { length: number; [n: number]: T; }
        interface ReadonlyArray<T> {}
        interface SymbolConstructor {
            (desc?: string | number): symbol;
            for(name: string): symbol;
            readonly toStringTag: symbol;
        }
        declare var Symbol: SymbolConstructor;
        interface Symbol {
            readonly [Symbol.toStringTag]: string;
        }
        declare const console: { log(msg: any): void; };
        """.Replace("\r\n", "\n");

    internal StringBuilder currentWrite;
    internal StringWriter currentWriter;
    internal readonly StringBuilder programBaselines = new();
    internal readonly StringBuilder programIncludeBaselines = new();
    internal TracerForBaselining tracer;
    internal FSDiffer fsDiffer;
    internal bool forIncrementalCorrectness;
    internal MockWatchBackend mockWatchBackend;

    internal TestFs fs;
    internal RootedDirectoryPath defaultLibraryPath;
    internal RootedDirectoryPath cwd;
    internal Dictionary<string, string> env;
    internal bool outputIsTTY;
    internal TestClock clock;

    internal static TestSys NewTscSystem(Dictionary<string, object> files, CaseSensitivity caseSensitivity, RootedDirectoryPath cwd)
    {
        var clock = new TestClock(DateTime.UtcNow);
        return new TestSys
        {
            fs = new TestFs(VfsTestUtil.FromMapWithClock(files, caseSensitivity, clock)),
            cwd = cwd,
            outputIsTTY = true,
            clock = clock,
        };
    }

    /// <summary>Go: <c>GetFileMapWithBuild</c>: runs the command on the files, and adds what it writes.</summary>
    public static void AddFilesOfBuild(Dictionary<string, MapFile> files, string[] commandLineArgs)
    {
        var input = new TscCase();
        foreach (var (path, file) in files)
        {
            string content = Encoding.UTF8.GetString(file.Data ?? []);
            input.Files.Add((path, content, (file.Mode & Vfs.FileMode.ModeSymlink) != 0 ? content : null));
        }
        var sys = newTestSys(input, false);
        Execute.ExecuteUtil.CommandLine(Context.Background, sys, commandLineArgs, sys);
        sys.fs.writtenFiles.Range(fileName =>
        {
            var (text, ok) = sys.fsFromFileMap().ReadFile(fileName);
            if (ok) files[fileName.AsString()] = new MapFile { Data = Encoding.UTF8.GetBytes(text) };
            return true;
        });
    }

    internal static TestSys newTestSys(TscCase tscInput, bool forIncrementalCorrectness)
    {
        string cwd = tscInput.Cwd;
        if (string.IsNullOrEmpty(cwd))
        {
            cwd = "/home/src/workspaces/project";
        }
        string libPath = tscLibPath;
        if (!string.IsNullOrEmpty(tscInput.WindowsStyleRoot))
        {
            libPath = tscInput.WindowsStyleRoot + libPath[1..];
        }
        var currentWrite = new StringBuilder();
        var caseSensitivity = tscInput.IgnoreCase ? CaseSensitivity.CaseInsensitive : CaseSensitivity.CaseSensitive;
        var sys = NewTscSystem(tscInput.ToFileMap(), caseSensitivity, TsPathUtil.RootedDirectoryPathFromNormalized(cwd));
        sys.defaultLibraryPath = TsPathUtil.ToRootedDirectoryPath(libPath, sys.cwd);
        sys.currentWrite = currentWrite;
        sys.currentWriter = new StringWriter(currentWrite, CultureInfo.InvariantCulture) { NewLine = "\n" };
        if (tscInput.OutputIsTTY != null)
        {
            sys.outputIsTTY = tscInput.OutputIsTTY.Value;
        }
        sys.tracer = new TracerForBaselining(sys.cwd, caseSensitivity, currentWrite);
        sys.env = tscInput.Env ?? [];
        sys.forIncrementalCorrectness = forIncrementalCorrectness;
        sys.mockWatchBackend = MockWatchBackend.NewMockWatchBackend();
        sys.mockWatchBackend.DirectoryExists = path => sys.fs.FS.DirectoryExists(path);
        sys.mockWatchBackend.CaseSensitivity = caseSensitivity;
        sys.fsDiffer = new FSDiffer
        {
            FS = sys.fs.FS,
            DefaultLibs = () => sys.fs.defaultLibs,
            WrittenFiles = () => sys.fs.writtenFiles,
            ResetWrittenFiles = () => sys.fs.writtenFiles = new SyncSet<RootedFilePath>(),
        };

        // Ensure the default library file is present
        sys.ensureLibPathExists("lib.d.ts");
        foreach (var libFile in TsOptionsUtil.TargetToLibMap().Values)
        {
            sys.ensureLibPathExists(libFile);
        }
        foreach (var libFile in TsOptionsUtil.LibFilesSet.Keys() ?? [])
        {
            sys.ensureLibPathExists(libFile);
        }
        return sys;
    }

    public DateTime Now() => clock.Now();

    public TimeSpan SinceStart() => clock.SinceStart();

    public IFS FS() => fs;

    internal IFsWithSys fsFromFileMap() => fsDiffer.FS;

    internal MapFS mapFs() => fsDiffer.MapFs();

    internal void ensureLibPathExists(string path)
    {
        var fileName = defaultLibraryPath.ResolveFile(path);
        if (!fsFromFileMap().ReadFile(fileName).ok)
        {
            fs.defaultLibs ??= new SyncSet<RootedPath>();
            fs.defaultLibs.Add(fileName.AsPath());
            var err = fsFromFileMap().WriteFile(fileName, tscDefaultLibContent);
            if (err != null)
            {
                throw new InvalidOperationException("Failed to write default library file: " + err.Message);
            }
        }
    }

    public RootedDirectoryPath DefaultLibraryPath() => defaultLibraryPath;

    public RootedDirectoryPath GetCurrentDirectory() => cwd;

    public TextWriter Writer() => currentWriter;

    public TextWriter ErrorWriter() => currentWriter;

    public bool WriteOutputIsTTY() => outputIsTTY;

    public int GetWidthOfTerminal()
    {
        var (widthStr, _) = GetEnvironmentVariable("TS_TEST_TERMINAL_WIDTH");
        if (!string.IsNullOrEmpty(widthStr))
        {
            return int.Parse(widthStr, CultureInfo.InvariantCulture);
        }
        return 0;
    }

    public (string value, bool ok) GetEnvironmentVariable(string name) =>
        env != null && env.TryGetValue(name, out var value) ? (value, true) : ("", false);

    /// <summary>
    /// Spawn serves the fake content mappers in-process, selecting the implementation by the exec command the mapper
    /// package declares (see testutil/contentmappertest), so tests exercise the full IPC stack without spawning a
    /// subprocess.
    /// </summary>
    public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) =>
        ContentMapperTestUtil.NewSpawner().Spawn(command, dir, stderr);

    public void OnEmittedFiles(EmitResult result, SyncMap<PathKey, DateTime> mTimesCache)
    {
        if (result == null)
        {
            return;
        }
        foreach (var file in result.EmittedFiles ?? [])
        {
            string fileName = file.AsString();
            var modTime = mapFs().GetModTime(fileName);
            var serializedDiff = fsDiffer.SerializedDiff();
            if (serializedDiff != null && serializedDiff.Snap.TryGetValue(fileName, out var diff) && diff.MTime == modTime)
            {
                // Even though written, timestamp was reverted
                continue;
            }

            // Ensure that the timestamp for emitted files is in the order
            var now = Now();
            var err = fsFromFileMap().Chtimes(file.AsPath(), default, now);
            if (err != null)
            {
                throw new InvalidOperationException("Failed to change time for emitted file: " + fileName + ": " + err.Message);
            }
            // Update the mTime cache in --b mode to store the updated timestamp so tests will behave deteministically when finding newest output
            if (mTimesCache != null)
            {
                var path = FS().CaseSensitivity().PathKey(file.AsPath());
                if (mTimesCache.Load(path).ok)
                {
                    mTimesCache.Store(path, now);
                }
            }
        }
    }

    public void OnListFilesStart(TextWriter w) => w.Write(listFileStart + "\n");

    public void OnListFilesEnd(TextWriter w) => w.Write(listFileEnd + "\n");

    public void OnStatisticsStart(TextWriter w) => w.Write(statisticsStart + "\n");

    public void OnStatisticsEnd(TextWriter w) => w.Write(statisticsEnd + "\n");

    public void OnBuildStatusReportStart(TextWriter w) => w.Write(buildStatusReportStart + "\n");

    public void OnBuildStatusReportEnd(TextWriter w) => w.Write(buildStatusReportEnd + "\n");

    public void OnWatchStatusReportStart() => Writer().Write(watchStatusReportStart + "\n");

    public void OnWatchStatusReportEnd() => Writer().Write(watchStatusReportEnd + "\n");

    public Action<Message, object[]> GetTrace(TextWriter w, Locale locale) => (msg, args) =>
    {
        w.Write(traceStart + "\n");
        try
        {
            // With tsc -b building projects in parallel we cannot serialize the package.json lookup trace
            // so trace as if it wasnt cached
            string str = msg.Localize(locale, args);
            var sb = ((StringWriter)w).GetStringBuilder();
            tracer.TraceWithWriter(sb, str, w == Writer());
        }
        finally
        {
            w.Write(traceEnd + "\n");
        }
    };

    private void writeHeaderToBaseline(StringBuilder builder, IncrementalProgram program)
    {
        if (builder.Length != 0)
        {
            builder.Append('\n');
        }

        var configFilePath = program.Options().ConfigFilePath;
        if (!configFilePath.IsEmpty)
        {
            var (relativePath, ok) = FS().CaseSensitivity().RelativePathFromDirectory(cwd, configFilePath);
            if (ok)
            {
                builder.Append(relativePath.AsString());
            }
            else
            {
                builder.Append(configFilePath.AsString());
            }
            builder.Append("::\n");
        }
    }

    public WatchBackend WatchBackend() => mockWatchBackend;

    public void OnProgram(IncrementalProgram program)
    {
        writeHeaderToBaseline(programBaselines, program);

        var testingData = program.GetTestingData();
        programBaselines.Append("SemanticDiagnostics::\n");
        foreach (var file in program.GetProgram().GetSourceFiles())
        {
            var (diagnostics, ok) = testingData.SemanticDiagnosticsPerFile.Load(file.PathKey());
            if (ok)
            {
                var (oldDiagnostics, oldOk) = testingData.OldProgramSemanticDiagnosticsPerFile.Load(file.PathKey());
                if (!oldOk || oldDiagnostics != diagnostics)
                {
                    programBaselines.Append("*refresh*    ");
                    programBaselines.Append(file.FileName().AsString());
                    programBaselines.Append('\n');
                }
            }
            else
            {
                programBaselines.Append("*not cached* ");
                programBaselines.Append(file.FileName().AsString());
                programBaselines.Append('\n');
            }
        }

        // Write signature updates
        programBaselines.Append("Signatures::\n");
        foreach (var file in program.GetProgram().GetSourceFiles())
        {
            if (testingData.UpdatedSignatureKinds.TryGetValue(file.PathKey(), out var kind))
            {
                switch (kind)
                {
                    case SignatureUpdateKind.ComputedDts:
                        programBaselines.Append("(computed .d.ts) ");
                        break;
                    case SignatureUpdateKind.StoredAtEmit:
                        programBaselines.Append("(stored at emit) ");
                        break;
                    case SignatureUpdateKind.UsedVersion:
                        programBaselines.Append("(used version)   ");
                        break;
                }
                programBaselines.Append(file.FileName().AsString());
                programBaselines.Append('\n');
            }
        }

        var filesWithoutIncludeReason = new List<string>();
        var fileNotInProgramWithIncludeReason = new List<string>();
        var includeReasons = program.GetProgram().GetIncludeReasons();
        foreach (var file in program.GetProgram().GetSourceFiles())
        {
            if (!includeReasons.ContainsKey(file.PathKey()))
            {
                filesWithoutIncludeReason.Add(file.PathKey().AsString());
            }
        }
        foreach (var path in includeReasons.Keys)
        {
            if (program.GetProgram().GetSourceFileByPath(path) == null && !program.GetProgram().IsMissingPath(path))
            {
                fileNotInProgramWithIncludeReason.Add(path.AsString());
            }
        }
        if (filesWithoutIncludeReason.Count > 0 || fileNotInProgramWithIncludeReason.Count > 0)
        {
            writeHeaderToBaseline(programIncludeBaselines, program);
            programIncludeBaselines.Append("!!! Expected all files to have include reasons\nfilesWithoutIncludeReason::\n");
            foreach (var file in filesWithoutIncludeReason)
            {
                programIncludeBaselines.Append("  ").Append(file).Append('\n');
            }
            programIncludeBaselines.Append("filesNotInProgramWithIncludeReason::\n");
            foreach (var file in fileNotInProgramWithIncludeReason)
            {
                programIncludeBaselines.Append("  ").Append(file).Append('\n');
            }
        }
    }

    internal string baselinePrograms(StringBuilder baseline, string header)
    {
        baseline.Append(programBaselines);
        programBaselines.Clear();
        string result = "";
        if (programIncludeBaselines.Length > 0)
        {
            result += "\n\n" + header + "\n!!! Include reasons expectations don't match pls review!!!\n";
            result += programIncludeBaselines.ToString();
            programIncludeBaselines.Clear();
            baseline.Append(result);
        }
        return result;
    }

    internal void serializeState(StringBuilder baseline)
    {
        baselineOutput(baseline);
        baselineFSwithDiff(baseline);
    }

    internal const string fakeTimeStamp = "HH:MM:SS AM";
    internal const string fakeDuration = "d.ddds";

    internal const string buildStartingAt = "build starting at ";
    internal const string buildFinishedIn = "build finished in ";
    internal const string listFileStart = "!!! List files start";
    internal const string listFileEnd = "!!! List files end";
    internal const string statisticsStart = "!!! Statistics start";
    internal const string statisticsEnd = "!!! Statistics end";
    internal const string buildStatusReportStart = "!!! Build Status Report Start";
    internal const string buildStatusReportEnd = "!!! Build Status Report End";
    internal const string watchStatusReportStart = "!!! Watch Status Report Start";
    internal const string watchStatusReportEnd = "!!! Watch Status Report End";
    internal const string traceStart = "!!! Trace start";
    internal const string traceEnd = "!!! Trace end";

    internal void baselineOutput(StringBuilder baseline)
    {
        baseline.Append("\nOutput::\n");
        baseline.Append(getOutput(false));
    }

    internal string getOutput(bool forComparing)
    {
        currentWriter.Flush();
        var lines = currentWrite.ToString().Split('\n');
        var transformer = new OutputSanitizer
        {
            forComparing = forComparing,
            lines = lines,
            outputLines = new List<string>(lines.Length),
        };
        return transformer.transformLines();
    }

    internal void clearOutput()
    {
        currentWriter.Flush();
        currentWrite.Clear();
        tracer.Reset();
    }

    internal void baselineFSwithDiff(StringBuilder baseline) => fsDiffer.BaselineFSwithDiff(baseline);

    // Edits are replayed from the recorded file system changes (tests/fixtures/tsccases).
    internal void writeFileNoError(string path, string content) =>
        must(fsFromFileMap().WriteFile(TsPathUtil.ToRootedFilePath(path, GetCurrentDirectory()), content));

    internal void removeNoError(string path) => must(fsFromFileMap().Remove(TsPathUtil.ToRootedPath(path, GetCurrentDirectory())));

    internal string readFileNoError(string path)
    {
        var (content, ok) = fsFromFileMap().ReadFile(TsPathUtil.ToRootedFilePath(path, GetCurrentDirectory()));
        if (!ok)
        {
            throw new InvalidOperationException("File not found: " + path);
        }
        return content;
    }

    internal void applyEditOp(TscEditOp op)
    {
        switch (op.Op)
        {
            case "write":
                must(fsFromFileMap().WriteFile(TsPathUtil.RootedFilePathFromNormalized(op.Path), op.Content ?? ""));
                break;
            case "remove":
                var path = TsPathUtil.RootedPathFromNormalized(op.Path);
                if (fsFromFileMap().Stat(path) != null)
                {
                    must(fsFromFileMap().Remove(path));
                }
                break;
            case "touch":
                must(fsFromFileMap().Chtimes(TsPathUtil.RootedPathFromNormalized(op.Path), default, Now()));
                break;
            case "symlink":
                mapFs().AddSymlink(op.Path, op.Content);
                break;
            case "mkdir":
                must(mapFs().MkdirAll(op.Path.TrimStart('/'), TsSharp.Vfs.FileMode.ModeDir));
                break;
            default:
                throw new InvalidOperationException("unknown edit op " + op.Op);
        }
    }

    private static void must(Exception err)
    {
        if (err != null)
        {
            throw err;
        }
    }
}

/// <summary>Go: <c>tsctests.outputSanitizer</c>.</summary>
internal sealed class OutputSanitizer
{
    internal bool forComparing;
    internal string[] lines;
    internal int index;
    internal List<string> outputLines;

    private static readonly string englishVersion = Diagnostics.Version_0.Localize(Locale.Default, CoreUtil.Version());
    private static readonly string fakeEnglishVersion = Diagnostics.Version_0.Localize(Locale.Default, TracerForBaselining.FakeTSVersion);
    private static readonly Locale czech = LocaleUtil.Parse("cs").locale;
    private static readonly string czechVersion = Diagnostics.Version_0.Localize(czech, CoreUtil.Version());
    private static readonly string fakeCzechVersion = Diagnostics.Version_0.Localize(czech, TracerForBaselining.FakeTSVersion);

    internal void addOutputLine(string s)
    {
        s = s.Replace("'" + CoreUtil.Version() + "'", "'" + TracerForBaselining.FakeTSVersion + "'", StringComparison.Ordinal);
        s = sanitizeVersion(s, englishVersion, fakeEnglishVersion);
        s = sanitizeVersion(s, czechVersion, fakeCzechVersion);
        s = FSDiffer.SanitizeInternalSymbolName(s);
        outputLines.Add(s);
    }

    internal static string sanitizeVersion(string s, string version, string replacement)
    {
        int i = s.IndexOf(version, StringComparison.Ordinal);
        if (i >= 0)
        {
            string before = s[..i];
            string after = s[(i + version.Length)..];
            if (after.StartsWith("  ", StringComparison.Ordinal))
            {
                // Preserve the padded field width when replacing the version in the help header.
                string suffix = after.TrimStart(' ');
                int width = version.Length + after.Length - suffix.Length;
                s = before + replacement.PadRight(width) + suffix;
            }
        }
        return s.Replace(version, replacement, StringComparison.Ordinal);
    }

    internal string sanitizeBuildStatusTimeStamp()
    {
        string statusLine = lines[index];
        int hhSeparator = statusLine.IndexOf(':');
        if (hhSeparator < 2)
        {
            throw new InvalidOperationException("Expected timestamp");
        }
        return statusLine[..(hhSeparator - 2)] + TestSys.fakeTimeStamp + statusLine[(hhSeparator + TestSys.fakeTimeStamp.Length - 2)..];
    }

    internal string transformLines()
    {
        for (; index < lines.Length; index++)
        {
            string line = lines[index];
            if (line.StartsWith(TestSys.buildStartingAt, StringComparison.Ordinal))
            {
                if (!forComparing)
                {
                    addOutputLine(TestSys.buildStartingAt + TestSys.fakeTimeStamp);
                }
                continue;
            }
            if (line.StartsWith(TestSys.buildFinishedIn, StringComparison.Ordinal))
            {
                if (!forComparing)
                {
                    addOutputLine(TestSys.buildFinishedIn + TestSys.fakeDuration);
                }
                continue;
            }
            if (!addOrSkipLinesForComparing(TestSys.listFileStart, TestSys.listFileEnd, false, null) &&
                !addOrSkipLinesForComparing(TestSys.statisticsStart, TestSys.statisticsEnd, true, null) &&
                !addOrSkipLinesForComparing(TestSys.traceStart, TestSys.traceEnd, false, null) &&
                !addOrSkipLinesForComparing(TestSys.buildStatusReportStart, TestSys.buildStatusReportEnd, false, sanitizeBuildStatusTimeStamp) &&
                !addOrSkipLinesForComparing(TestSys.watchStatusReportStart, TestSys.watchStatusReportEnd, false, sanitizeBuildStatusTimeStamp))
            {
                addOutputLine(line);
            }
        }
        return string.Join("\n", outputLines);
    }

    private bool addOrSkipLinesForComparing(string lineStart, string lineEnd, bool skipEvenIfNotComparing, Func<string> sanitizeFirstLine)
    {
        if (lines[index] != lineStart)
        {
            return false;
        }
        index++;
        bool isFirstLine = true;
        for (; index < lines.Length; index++)
        {
            if (lines[index] == lineEnd)
            {
                return true;
            }
            if (!forComparing && !skipEvenIfNotComparing)
            {
                string line = lines[index];
                if (isFirstLine && sanitizeFirstLine != null)
                {
                    line = sanitizeFirstLine();
                    isFirstLine = false;
                }
                addOutputLine(line);
            }
        }
        throw new InvalidOperationException("Expected lineEnd" + lineEnd + " not found after " + lineStart);
    }
}
