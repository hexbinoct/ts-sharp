// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmock/mock_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.TsPath;

namespace TsSharp.Vfs.VfsMock;

// Go generates this file with moq (github.com/matryer/moq); this is a hand-written equivalent with the same
// shape: one settable XxxFunc per IFS method, every call recorded, XxxCalls() returning the recorded arguments.

/// <summary>
/// FSMock is a mock implementation of <see cref="IFS"/>.
/// <code>
/// var mockedFS = new FSMock
/// {
///     FileExistsFunc = path => throw new InvalidOperationException("mock out the FileExists method"),
///     // ...
/// };
/// // use mockedFS in code that requires IFS and then make assertions.
/// </code>
/// Calling a method whose Func is null throws (Go panics).
/// </summary>
public sealed class FSMock : IFS
{
    /// <summary>AppendFileFunc mocks the AppendFile method.</summary>
    public Func<RootedFilePath, string, Exception?>? AppendFileFunc;

    /// <summary>CaseSensitivityFunc mocks the CaseSensitivity method.</summary>
    public Func<CaseSensitivity>? CaseSensitivityFunc;

    /// <summary>ChtimesFunc mocks the Chtimes method.</summary>
    public Func<RootedPath, DateTime, DateTime, Exception?>? ChtimesFunc;

    /// <summary>DirectoryExistsFunc mocks the DirectoryExists method.</summary>
    public Func<RootedDirectoryPath, bool>? DirectoryExistsFunc;

    /// <summary>FileExistsFunc mocks the FileExists method.</summary>
    public Func<RootedFilePath, bool>? FileExistsFunc;

    /// <summary>GetAccessibleEntriesFunc mocks the GetAccessibleEntries method.</summary>
    public Func<RootedDirectoryPath, Entries>? GetAccessibleEntriesFunc;

    /// <summary>ReadFileFunc mocks the ReadFile method.</summary>
    public Func<RootedFilePath, (string contents, bool ok)>? ReadFileFunc;

    /// <summary>RealpathFunc mocks the Realpath method.</summary>
    public Func<RootedPath, RootedPath>? RealpathFunc;

    /// <summary>RemoveFunc mocks the Remove method.</summary>
    public Func<RootedPath, Exception?>? RemoveFunc;

    /// <summary>StatFunc mocks the Stat method.</summary>
    public Func<RootedPath, IFileInfo?>? StatFunc;

    /// <summary>WriteFileFunc mocks the WriteFile method.</summary>
    public Func<RootedFilePath, string, Exception?>? WriteFileFunc;

    /// <summary>AppendFile holds details about calls to the AppendFile method.</summary>
    public readonly record struct AppendFileCall(RootedFilePath Path, string Data);

    /// <summary>CaseSensitivity holds details about calls to the CaseSensitivity method (Go: <c>struct{}</c>).</summary>
    public readonly record struct CaseSensitivityCall;

    /// <summary>Chtimes holds details about calls to the Chtimes method.</summary>
    public readonly record struct ChtimesCall(RootedPath Path, DateTime ATime, DateTime MTime);

    /// <summary>DirectoryExists holds details about calls to the DirectoryExists method.</summary>
    public readonly record struct DirectoryExistsCall(RootedDirectoryPath Path);

    /// <summary>FileExists holds details about calls to the FileExists method.</summary>
    public readonly record struct FileExistsCall(RootedFilePath Path);

    /// <summary>GetAccessibleEntries holds details about calls to the GetAccessibleEntries method.</summary>
    public readonly record struct GetAccessibleEntriesCall(RootedDirectoryPath Path);

    /// <summary>ReadFile holds details about calls to the ReadFile method.</summary>
    public readonly record struct ReadFileCall(RootedFilePath Path);

    /// <summary>Realpath holds details about calls to the Realpath method.</summary>
    public readonly record struct RealpathCall(RootedPath Path);

    /// <summary>Remove holds details about calls to the Remove method.</summary>
    public readonly record struct RemoveCall(RootedPath Path);

    /// <summary>Stat holds details about calls to the Stat method.</summary>
    public readonly record struct StatCall(RootedPath Path);

    /// <summary>WriteFile holds details about calls to the WriteFile method.</summary>
    public readonly record struct WriteFileCall(RootedFilePath Path, string Data);

    // calls tracks calls to the methods.
    private readonly List<AppendFileCall> _appendFileCalls = [];
    private readonly List<CaseSensitivityCall> _caseSensitivityCalls = [];
    private readonly List<ChtimesCall> _chtimesCalls = [];
    private readonly List<DirectoryExistsCall> _directoryExistsCalls = [];
    private readonly List<FileExistsCall> _fileExistsCalls = [];
    private readonly List<GetAccessibleEntriesCall> _getAccessibleEntriesCalls = [];
    private readonly List<ReadFileCall> _readFileCalls = [];
    private readonly List<RealpathCall> _realpathCalls = [];
    private readonly List<RemoveCall> _removeCalls = [];
    private readonly List<StatCall> _statCalls = [];
    private readonly List<WriteFileCall> _writeFileCalls = [];

    // Go: one sync.RWMutex per method.
    private readonly Lock _lockAppendFile = new();
    private readonly Lock _lockCaseSensitivity = new();
    private readonly Lock _lockChtimes = new();
    private readonly Lock _lockDirectoryExists = new();
    private readonly Lock _lockFileExists = new();
    private readonly Lock _lockGetAccessibleEntries = new();
    private readonly Lock _lockReadFile = new();
    private readonly Lock _lockRealpath = new();
    private readonly Lock _lockRemove = new();
    private readonly Lock _lockStat = new();
    private readonly Lock _lockWriteFile = new();

    private static InvalidOperationException NilFunc(string method) =>
        new($"FSMock.{method}Func: method is nil but FS.{method} was just called");

    private static T[] Snapshot<T>(Lock l, List<T> calls)
    {
        lock (l)
        {
            return calls.ToArray();
        }
    }

    private static void Record<T>(Lock l, List<T> calls, T callInfo)
    {
        lock (l)
        {
            calls.Add(callInfo);
        }
    }

    /// <summary>AppendFile calls AppendFileFunc.</summary>
    public Exception? AppendFile(RootedFilePath path, string data)
    {
        Func<RootedFilePath, string, Exception?> f = AppendFileFunc ?? throw NilFunc("AppendFile");
        Record(_lockAppendFile, _appendFileCalls, new AppendFileCall(path, data));
        return f(path, data);
    }

    /// <summary>AppendFileCalls gets all the calls that were made to AppendFile.</summary>
    public AppendFileCall[] AppendFileCalls() => Snapshot(_lockAppendFile, _appendFileCalls);

    /// <summary>CaseSensitivity calls CaseSensitivityFunc.</summary>
    public CaseSensitivity CaseSensitivity()
    {
        Func<CaseSensitivity> f = CaseSensitivityFunc ?? throw NilFunc("CaseSensitivity");
        Record(_lockCaseSensitivity, _caseSensitivityCalls, default(CaseSensitivityCall));
        return f();
    }

    /// <summary>CaseSensitivityCalls gets all the calls that were made to CaseSensitivity.</summary>
    public CaseSensitivityCall[] CaseSensitivityCalls() => Snapshot(_lockCaseSensitivity, _caseSensitivityCalls);

    /// <summary>Chtimes calls ChtimesFunc.</summary>
    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime)
    {
        Func<RootedPath, DateTime, DateTime, Exception?> f = ChtimesFunc ?? throw NilFunc("Chtimes");
        Record(_lockChtimes, _chtimesCalls, new ChtimesCall(path, aTime, mTime));
        return f(path, aTime, mTime);
    }

    /// <summary>ChtimesCalls gets all the calls that were made to Chtimes.</summary>
    public ChtimesCall[] ChtimesCalls() => Snapshot(_lockChtimes, _chtimesCalls);

    /// <summary>DirectoryExists calls DirectoryExistsFunc.</summary>
    public bool DirectoryExists(RootedDirectoryPath path)
    {
        Func<RootedDirectoryPath, bool> f = DirectoryExistsFunc ?? throw NilFunc("DirectoryExists");
        Record(_lockDirectoryExists, _directoryExistsCalls, new DirectoryExistsCall(path));
        return f(path);
    }

    /// <summary>DirectoryExistsCalls gets all the calls that were made to DirectoryExists.</summary>
    public DirectoryExistsCall[] DirectoryExistsCalls() => Snapshot(_lockDirectoryExists, _directoryExistsCalls);

    /// <summary>FileExists calls FileExistsFunc.</summary>
    public bool FileExists(RootedFilePath path)
    {
        Func<RootedFilePath, bool> f = FileExistsFunc ?? throw NilFunc("FileExists");
        Record(_lockFileExists, _fileExistsCalls, new FileExistsCall(path));
        return f(path);
    }

    /// <summary>FileExistsCalls gets all the calls that were made to FileExists.</summary>
    public FileExistsCall[] FileExistsCalls() => Snapshot(_lockFileExists, _fileExistsCalls);

    /// <summary>GetAccessibleEntries calls GetAccessibleEntriesFunc.</summary>
    public Entries GetAccessibleEntries(RootedDirectoryPath path)
    {
        Func<RootedDirectoryPath, Entries> f = GetAccessibleEntriesFunc ?? throw NilFunc("GetAccessibleEntries");
        Record(_lockGetAccessibleEntries, _getAccessibleEntriesCalls, new GetAccessibleEntriesCall(path));
        return f(path);
    }

    /// <summary>GetAccessibleEntriesCalls gets all the calls that were made to GetAccessibleEntries.</summary>
    public GetAccessibleEntriesCall[] GetAccessibleEntriesCalls() => Snapshot(_lockGetAccessibleEntries, _getAccessibleEntriesCalls);

    /// <summary>ReadFile calls ReadFileFunc.</summary>
    public (string contents, bool ok) ReadFile(RootedFilePath path)
    {
        Func<RootedFilePath, (string contents, bool ok)> f = ReadFileFunc ?? throw NilFunc("ReadFile");
        Record(_lockReadFile, _readFileCalls, new ReadFileCall(path));
        return f(path);
    }

    /// <summary>ReadFileCalls gets all the calls that were made to ReadFile.</summary>
    public ReadFileCall[] ReadFileCalls() => Snapshot(_lockReadFile, _readFileCalls);

    /// <summary>Realpath calls RealpathFunc.</summary>
    public RootedPath Realpath(RootedPath path)
    {
        Func<RootedPath, RootedPath> f = RealpathFunc ?? throw NilFunc("Realpath");
        Record(_lockRealpath, _realpathCalls, new RealpathCall(path));
        return f(path);
    }

    /// <summary>RealpathCalls gets all the calls that were made to Realpath.</summary>
    public RealpathCall[] RealpathCalls() => Snapshot(_lockRealpath, _realpathCalls);

    /// <summary>Remove calls RemoveFunc.</summary>
    public Exception? Remove(RootedPath path)
    {
        Func<RootedPath, Exception?> f = RemoveFunc ?? throw NilFunc("Remove");
        Record(_lockRemove, _removeCalls, new RemoveCall(path));
        return f(path);
    }

    /// <summary>RemoveCalls gets all the calls that were made to Remove.</summary>
    public RemoveCall[] RemoveCalls() => Snapshot(_lockRemove, _removeCalls);

    /// <summary>Stat calls StatFunc.</summary>
    public IFileInfo? Stat(RootedPath path)
    {
        Func<RootedPath, IFileInfo?> f = StatFunc ?? throw NilFunc("Stat");
        Record(_lockStat, _statCalls, new StatCall(path));
        return f(path);
    }

    /// <summary>StatCalls gets all the calls that were made to Stat.</summary>
    public StatCall[] StatCalls() => Snapshot(_lockStat, _statCalls);

    /// <summary>WriteFile calls WriteFileFunc.</summary>
    public Exception? WriteFile(RootedFilePath path, string data)
    {
        Func<RootedFilePath, string, Exception?> f = WriteFileFunc ?? throw NilFunc("WriteFile");
        Record(_lockWriteFile, _writeFileCalls, new WriteFileCall(path, data));
        return f(path, data);
    }

    /// <summary>WriteFileCalls gets all the calls that were made to WriteFile.</summary>
    public WriteFileCall[] WriteFileCalls() => Snapshot(_lockWriteFile, _writeFileCalls);
}
