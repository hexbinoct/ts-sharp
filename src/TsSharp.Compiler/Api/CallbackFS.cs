// Ported from TypeScript v7.1.2: tsc/internal/api/callbackfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Api;

/// <summary>
/// Asks the client for what it said it would answer (the <c>--callbacks</c> flag), and the file system below for the rest.
/// The client can answer <c>useOS</c>, too. An answer that makes no sense is a panic, as in Go: none of these methods has
/// an error to return.
/// </summary>
internal sealed class CallbackFS : IFS
{
    [Flags]
    private enum Operations
    {
        None = 0,
        readFile = 1,
        fileExists = 2,
        directoryExists = 4,
        getAccessibleEntries = 8,
        realpath = 16,
        stat = 32,
        writeFile = 64,
        removeFile = 128,
    }

    private readonly IFS @base;
    private readonly CaseSensitivity caseSensitivity;
    private readonly Operations callbacks; // are asked of the client
    private readonly Operations errors; // fail
    private readonly Operations constants; // have the same answer for all paths: realpath:identity and the like
    private Context ctx = Context.Background;
    private Conn? conn;

    public CallbackFS(IFS @base, string[] callbacks, bool? caseSensitive)
    {
        this.@base = @base;
        caseSensitivity = caseSensitive switch { true => TsPath.CaseSensitivity.CaseSensitive, false => TsPath.CaseSensitivity.CaseInsensitive, null => @base.CaseSensitivity() };
        foreach (string callback in callbacks)
        {
            switch (callback)
            {
                case "realpath:identity":
                    constants |= Operations.realpath;
                    break;
                case "stat:fakeStat":
                    constants |= Operations.stat;
                    break;
                case "writeFile:noop":
                    constants |= Operations.writeFile;
                    break;
                case "removeFile:noop":
                    constants |= Operations.removeFile;
                    break;
                default:
                    if (callback.EndsWith(":error", StringComparison.Ordinal))
                    {
                        errors |= Parse(callback[..^":error".Length]);
                    }
                    else
                    {
                        this.callbacks |= Parse(callback);
                    }
                    break;
            }
        }
    }

    private static Operations Parse(string name) => name switch
    {
        "readFile" => Operations.readFile,
        "fileExists" => Operations.fileExists,
        "directoryExists" => Operations.directoryExists,
        "getAccessibleEntries" => Operations.getAccessibleEntries,
        "realpath" => Operations.realpath,
        "stat" => Operations.stat,
        "writeFile" => Operations.writeFile,
        "removeFile" => Operations.removeFile,
        _ => throw new InvalidOperationException("unknown callback name: " + name),
    };

    private static string Name(Operations operation) => operation switch
    {
        Operations.readFile => "readFile",
        Operations.fileExists => "fileExists",
        Operations.directoryExists => "directoryExists",
        Operations.getAccessibleEntries => "getAccessibleEntries",
        Operations.realpath => "realpath",
        Operations.stat => "stat",
        Operations.writeFile => "writeFile",
        _ => "removeFile",
    };

    /// <summary>
    /// SetConnection sets the RPC connection for callbacks. This must be called after the transport connection is
    /// established but before any filesystem operations that need callbacks.
    /// </summary>
    public void SetConnection(Context ctx, Conn conn)
    {
        this.ctx = ctx;
        this.conn = conn;
    }

    /// <summary>The client's answer.</summary>
    private readonly record struct Response(string Kind, ReadOnlyMemory<byte> Value);

    /// <summary>Asks the client; false if there is nothing to ask or it leaves the answer to the file system below.</summary>
    private bool TryCall(Operations operation, object argument, out Response response, out Exception? err)
    {
        response = default;
        err = null;
        if ((errors & operation) != 0)
        {
            throw new InvalidOperationException("filesystem operation configured with serverFS.error: " + Name(operation));
        }
        if ((callbacks & operation) == 0)
        {
            return false;
        }
        if (conn is null)
        {
            err = GoErrors.New($"CallbackFS: {Name(operation)} called before connection set");
            return true;
        }
        (JsonValue result, err) = conn.Call(ctx, Name(operation), argument);
        if (err is not null)
        {
            return true;
        }
        response = Decode(result.Utf8);
        if (response.Kind == "")
        {
            throw new InvalidOperationException("filesystem callback response is missing a kind");
        }
        if (response.Kind == "error")
        {
            throw new InvalidOperationException("filesystem callback returned serverFS.error: " + Name(operation));
        }
        return response.Kind != "useOS";
    }

    /// <summary><see cref="TryCall(Operations, object, out Response, out Exception?)"/> for what has no error to return.</summary>
    private bool TryCall(Operations operation, string path, out Response response)
    {
        bool isAnswered = TryCall(operation, path, out response, out Exception? err);
        return err is null ? isAnswered : throw new InvalidOperationException(err.Message, err);
    }

    private static Exception Invalid(Operations operation, Response response) =>
        new InvalidOperationException($"invalid {Name(operation)} callback response kind: {response.Kind}");

    private static ReadOnlySpan<byte> ResponseFields => "\u0001\u0000\u0000\u0004kind\u0000\u0005value"u8;

    private static Response Decode(ReadOnlyMemory<byte> json)
    {
        var r = new LspReader(json.Span);
        string kind = "";
        ReadOnlyMemory<byte> value = default;
        if (!r.TryNull())
        {
            LspObject o = r.BeginObject(ResponseFields, "api.callbackResponse");
            for (int field; (field = r.NextField(ResponseFields, ref o)) >= 0;)
            {
                if (field == 0)
                {
                    kind = r.ReadString();
                }
                else
                {
                    value = json[r.ReadRange()];
                }
            }
        }
        r.ReadEnd();
        return new Response(kind, value);
    }

    // ---- reading -----------------------------------------------------------------------------------------------------

    public CaseSensitivity CaseSensitivity() => caseSensitivity;

    public (string contents, bool ok) ReadFile(RootedFilePath path)
    {
        if (!TryCall(Operations.readFile, path.AsString(), out Response response))
        {
            return @base.ReadFile(path);
        }
        return response.Kind switch
        {
            "value" => (ReadString(response), true),
            "missing" => ("", false),
            _ => throw Invalid(Operations.readFile, response),
        };
    }

    private static string ReadString(Response response)
    {
        var r = new LspReader(response.Value.Span);
        return r.ReadString();
    }

    private static bool ReadBool(Operations operation, Response response)
    {
        if (response.Kind != "value")
        {
            throw Invalid(operation, response);
        }
        var r = new LspReader(response.Value.Span);
        return r.ReadBool();
    }

    public bool FileExists(RootedFilePath path) =>
        TryCall(Operations.fileExists, path.AsString(), out Response response) ? ReadBool(Operations.fileExists, response) : @base.FileExists(path);

    public bool DirectoryExists(RootedDirectoryPath path) =>
        TryCall(Operations.directoryExists, path.AsString(), out Response response) ? ReadBool(Operations.directoryExists, response) : @base.DirectoryExists(path);

    private static ReadOnlySpan<byte> EntriesFields => "\u0001\u0000\u0000\u0005files\u0000\u000bdirectories\u0000\u0008symlinks"u8;

    public Entries GetAccessibleEntries(RootedDirectoryPath path)
    {
        if (!TryCall(Operations.getAccessibleEntries, path.AsString(), out Response response))
        {
            return @base.GetAccessibleEntries(path);
        }
        if (response.Kind != "value")
        {
            throw Invalid(Operations.getAccessibleEntries, response);
        }
        var entries = new Entries([], []);
        var r = new LspReader(response.Value.Span);
        LspObject o = r.BeginObject(EntriesFields, "struct");
        for (int field; (field = r.NextField(EntriesFields, ref o)) >= 0;)
        {
            switch (field)
            {
                case 0:
                    entries.Files = r.ReadStrings();
                    break;
                case 1:
                    entries.Directories = r.ReadStrings();
                    break;
                default:
                    entries.Symlinks = r.TryNull() ? null : [.. r.ReadStrings()];
                    break;
            }
        }
        return entries;
    }

    public RootedPath Realpath(RootedPath path)
    {
        if (!TryCall(Operations.realpath, path.AsString(), out Response response))
        {
            return IsConstant(Operations.realpath) ? path : @base.Realpath(path);
        }
        return response.Kind switch
        {
            "value" => TsPathUtil.ToRootedPath(ReadString(response), path.Directory()),
            "identity" => path,
            _ => throw Invalid(Operations.realpath, response),
        };
    }

    /// <summary>
    /// Whether <c>operation:…</c> was asked for. It counts if there is no callback: a client that has one and answers
    /// <c>useOS</c> means the file system below.
    /// </summary>
    private bool IsConstant(Operations operation) => (constants & ~callbacks & operation) != 0;

    private sealed class CallbackFileInfo(string name, long size, FileMode mode, DateTime modTime) : IFileInfo
    {
        public string Name => name;
        public long Size => size;
        public FileMode Mode => mode;
        public DateTime ModTime => modTime;
        public bool IsDir => mode.IsDir();
        public object? Sys => null;
    }

    private static ReadOnlySpan<byte> StatFields => "\u0001\u0000\u0000\u0004mode\u0000\u0004size\u0000\u0005mtime"u8;

    public IFileInfo? Stat(RootedPath path)
    {
        if (!TryCall(Operations.stat, path.AsString(), out Response response))
        {
            return IsConstant(Operations.stat) ? FakeStat(path) : @base.Stat(path);
        }
        switch (response.Kind)
        {
            case "value":
                uint mode = 0;
                long size = 0;
                string mtime = "";
                var r = new LspReader(response.Value.Span);
                if (!r.TryNull())
                {
                    LspObject o = r.BeginObject(StatFields, "struct");
                    for (int field; (field = r.NextField(StatFields, ref o)) >= 0;)
                    {
                        switch (field)
                        {
                            case 0:
                                mode = r.ReadUInt32();
                                break;
                            case 1:
                                size = r.ReadInt64();
                                break;
                            default:
                                mtime = r.ReadString();
                                break;
                        }
                    }
                }
                if (!DateTime.TryParse(mtime, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime modTime))
                {
                    throw new InvalidOperationException($"parsing time \"{mtime}\" as \"2006-01-02T15:04:05.999999999Z07:00\"");
                }
                return new CallbackFileInfo(path.BaseName(), size, NodeFileModeToGoFileMode(mode), modTime);
            case "missing":
                return null;
            case "fakeStat":
                return FakeStat(path);
            default:
                throw Invalid(Operations.stat, response);
        }
    }

    private CallbackFileInfo? FakeStat(RootedPath path) =>
        DirectoryExists(TsPathUtil.RootedDirectoryPathFromNormalized(path.AsString())) ? new CallbackFileInfo(path.BaseName(), 0, FileMode.ModeDir | (FileMode)0b101_101_101, default)
        : FileExists(TsPathUtil.RootedFilePathFromNormalized(path.AsString())) ? new CallbackFileInfo(path.BaseName(), 0, (FileMode)0b100_100_100, default)
        : null;

    /// <summary>The mode bits of Unix, which Node has on all systems, as Go's.</summary>
    internal static FileMode NodeFileModeToGoFileMode(uint mode)
    {
        FileMode result = (FileMode)(mode & 0x1FF);
        result |= (mode & 0x800) != 0 ? FileMode.ModeSetuid : 0;
        result |= (mode & 0x400) != 0 ? FileMode.ModeSetgid : 0;
        result |= (mode & 0x200) != 0 ? FileMode.ModeSticky : 0;
        return result | ((mode >> 12) & 0xF) switch
        {
            1 => FileMode.ModeNamedPipe,
            2 => FileMode.ModeDevice | FileMode.ModeCharDevice,
            4 => FileMode.ModeDir,
            6 => FileMode.ModeDevice,
            8 => 0, // a regular file
            10 => FileMode.ModeSymlink,
            12 => FileMode.ModeSocket,
            _ => FileMode.ModeIrregular,
        };
    }

    // ---- writing -----------------------------------------------------------------------------------------------------

    private sealed class WriteFileParams(string path, string data) : ILspWritable
    {
        public void Write(LspWriter w)
        {
            w.BeginObject();
            w.Name("\"path\":"u8);
            w.String(path);
            w.Name("\"data\":"u8);
            w.String(data);
            w.EndObject();
        }
    }

    public Exception? WriteFile(RootedFilePath path, string data) =>
        Write(Operations.writeFile, new WriteFileParams(path.AsString(), data)) is (true, var err) ? err : @base.WriteFile(path, data);

    public Exception? Remove(RootedPath path) => Write(Operations.removeFile, path.AsString()) is (true, var err) ? err : @base.Remove(path);

    private (bool done, Exception? err) Write(Operations operation, object argument)
    {
        if (!TryCall(operation, argument, out Response response, out Exception? err))
        {
            return (IsConstant(operation), null);
        }
        return err is not null || response.Kind is "value" or "noop" ? (true, err) : throw Invalid(operation, response);
    }

    public Exception? AppendFile(RootedFilePath path, string data) => @base.AppendFile(path, data);

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => @base.Chtimes(path, aTime, mTime);
}
