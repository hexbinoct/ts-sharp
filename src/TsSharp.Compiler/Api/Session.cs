// Ported from TypeScript v7.1.2: tsc/internal/api/session.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Execute.Build;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.Projects;
using TsSharp.Semver;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Api;

/// <summary>SessionOptions configures an API session.</summary>
public sealed class SessionOptions
{
    /// <summary>
    /// UseBinaryResponses is for a protocol that carries bytes. (It only matters for "echo" here: a syntax tree writes itself
    /// as the protocol wants it.)
    /// </summary>
    public bool UseBinaryResponses { get; init; }
}

/// <summary>
/// An API session: what answers the requests of a client, for programs of its own or for those of a language server. It has
/// any number of snapshots at a time, each with its symbols, types and signatures, so that the client gets the same object
/// for the same handle.
/// <para>
/// DIVERGENCE: Go returns an error from every handler and everything that resolves a parameter. Here these throw a
/// <see cref="RequestException"/>, which becomes the returned error in <see cref="HandleRequest"/>.
/// </para>
/// <para>
/// UTF16: Go converts the positions of its UTF-8 texts to UTF-16 for the client and back. Those of our texts are what the
/// client has already.
/// </para>
/// </summary>
public sealed partial class Session : Handler, IResolutionHost
{
    public static readonly Exception ErrInvalidRequest = GoErrors.New("api: invalid request");
    public static readonly Exception ErrClientError = GoErrors.New("api: client error");

    /// <summary>
    /// Leaves room for the base64 of the trees beneath the maximum length of a string in V8, rounded down to an even decimal
    /// value.
    /// </summary>
    public const int DefaultMaxResponseBytesPerPage = 300_000_000;

    private static ulong s_sessionID;
    private static ulong s_buildOrchestratorID;

    private readonly string id = string.Create(CultureInfo.InvariantCulture, $"api-session-{Interlocked.Increment(ref s_sessionID)}");
    internal readonly SnapshotHost snapshotHost;

    /// <summary>The session of the language server, if this one is for its programs.</summary>
    private readonly Projects.Session? projectSession;
    private readonly bool useBinaryResponses;
    private Conn? conn;
    private int closed;

    /// <summary>
    /// Guards itself and the reference counts, for as long as a look or a change takes, but never while a snapshot is made
    /// or a checker asked: requests about a snapshot are answered while the next one is made.
    /// </summary>
    private readonly Dictionary<ulong, SnapshotData> snapshots = [];

    /// <summary>
    /// What this client has opened and created in the snapshots of the language server, and to be held for requests that
    /// change it.
    /// </summary>
    internal OpenState languageServerOpenState = new();
    private readonly HashSet<SyntheticProjectID> createdPrograms = [];
    private readonly Lock languageServerUpdateMu = new();

    /// <summary>Held for the whole of a build, too.</summary>
    private readonly Dictionary<ulong, Orchestrator> buildOrchestrators = [];

    internal readonly ConcurrentDictionary<ulong, SourceFileLease> sourceFileLeases = new();
    private ulong sourceFileLeaseID;

    private Session(SnapshotHost snapshotHost, Projects.Session? projectSession, SessionOptions? options)
    {
        this.snapshotHost = snapshotHost;
        this.projectSession = projectSession;
        useBinaryResponses = options is { UseBinaryResponses: true };
    }

    /// <summary>A session for the programs of a language server.</summary>
    public static Session NewLSPSession(Projects.Session projectSession, SessionOptions? options) => new(projectSession, projectSession, options);

    /// <summary>A session with a snapshot host of its own.</summary>
    public static Session NewStandaloneSession(SessionInit init, SessionOptions? options) => new(new StandaloneSnapshotHost(init), null, options);

    private sealed class StandaloneSnapshotHost(SessionInit init) : SnapshotHost(init)
    {
        public void Close() => CloseHost();
    }

    /// <summary>The unique identifier of this session.</summary>
    public string ID() => id;

    public void SetConnection(Conn connection) => conn = connection;

    public RootedDirectoryPath GetCurrentDirectory() => snapshotHost.GetCurrentDirectory();

    public IFS FS() => projectSession is not null ? projectSession.FS() : snapshotHost.hostFS;

    public RootedDirectoryPath DefaultLibraryPath() => snapshotHost.DefaultLibraryPath();

    private CaseSensitivity caseSensitivity => snapshotHost.hostFS.CaseSensitivity();

    private PathKey PathKey(RootedFilePath fileName) => caseSensitivity.PathKey(fileName.AsPath());

    private RootedFilePath ToFileName(DocumentIdentifier document) => document.ToFileName(GetCurrentDirectory());

    private DocumentUri ToURI(DocumentIdentifier document) => document.ToURI(GetCurrentDirectory());

    public Exception? HandleNotification(Context ctx, string method, JsonValue @params) => null;

    public (object? result, Exception? err) HandleRequest(Context ctx, string method, JsonValue @params)
    {
        if (projectSession is not null)
        {
            ctx = projectSession.WithCurrentLocale(ctx);
        }
        try
        {
            return (Answer(ctx, method, @params), null);
        }
        catch (RequestException e)
        {
            return (null, e.Error);
        }
    }

    /// <summary>What the parts of <see cref="Answer"/> give for a method that they do not have.</summary>
    private static readonly object s_unknown = new();

    private object? Answer(Context ctx, string method, JsonValue @params)
    {
        switch (method)
        {
            case "echo":
                return useBinaryResponses ? new RawBinary(@params.Utf8) : @params;
            case "ping":
                return "pong";
            case "batchRequests":
                return BatchRequests(ctx, Read<BatchRequestsParams>(@params));
            case "initialize":
                return new InitializeResponse { CaseSensitivity = caseSensitivity, CurrentDirectory = GetCurrentDirectory() };
            case "getDefaultFormatCodeSettings":
                return new FormatCodeSettingsResponse(LsUtilities.GetDefaultFormatCodeSettings());

            // DIVERGENCE: Go writes pprof files, which this runtime has nothing to make from.
            case "startCPUProfile":
                throw NoProfile("start CPU", Read<ProfileParams>(@params));
            case "saveHeapProfile":
                throw NoProfile("save heap", Read<ProfileParams>(@params));
            case "stopCPUProfile":
                throw RequestException.Client("failed to stop CPU profile: CPU profiling not in progress");
            default:
                object? result = AnswerSnapshotRequest(ctx, method, @params);
                result = result == s_unknown ? AnswerProgramRequest(ctx, method, @params) : result;
                result = result == s_unknown ? AnswerCheckerRequest(ctx, method, @params) : result;
                return result != s_unknown ? result : throw RequestException.Invalid($"unknown API method {SemverUtil.GoQuote(method)}");
        }
    }

    private static T Read<T>(JsonValue json) where T : ILspReadable<T>
    {
        (T value, Exception? err) = LspJson.Unmarshal<T>(json.Utf8.Span);
        return err is null ? value ?? throw new InvalidOperationException("null parameters") : throw new RequestException(GoErrors.Errorf(
            $"api: invalid request: failed to unmarshal *api.{typeof(T).Name}: {err.Message}", ErrInvalidRequest, err));
    }

    private static RequestException NoProfile(string what, ProfileParams @params) =>
        RequestException.Client(@params.Dir == "" ? "dir is required" : $"failed to {what} profile: profiles are not supported");

    private static RequestException ContextError(Context ctx) => new(ctx.Err()!);

    /// <summary>
    /// What the responses to a batch are cut into. Each response is encoded once, and the pages are slices of the same bytes.
    /// </summary>
    /// <param name="Responses">With commas between them.</param>
    /// <param name="Ends">Where each ends in them.</param>
    private readonly record struct BatchPages(ReadOnlyMemory<byte> Responses, int[] Ends, int Next);

    private readonly ConcurrentDictionary<string, BatchPages> batchPages = new();
    private ulong batchPageID;

    private BatchRequestsResponse BatchRequests(Context ctx, BatchRequestsParams @params)
    {
        if (@params.ContinuationToken != "")
        {
            return batchPages.TryRemove(@params.ContinuationToken, out BatchPages rest)
                ? NextPage(rest, @params.MaxResponseBytesPerPage)
                : throw RequestException.Client("invalid batch continuation token");
        }
        // Each result is written before the next request is answered, so that no more than one of them is there as objects.
        var writer = new LspWriter(4096);
        var ends = new int[@params.Requests.Length];
        for (int i = 0; i < ends.Length; i++)
        {
            if (i != 0)
            {
                writer.Raw(","u8);
            }
            WriteBatchResponse(writer, ctx, @params.Requests[i]);
            ends[i] = writer.Length;
        }
        return NextPage(new BatchPages(writer.WrittenMemory, ends, 0), @params.MaxResponseBytesPerPage);
    }

    private void WriteBatchResponse(LspWriter writer, Context ctx, BatchRequest request)
    {
        int start = writer.Length;
        object? result = null;
        string error = "";
        try
        {
            if (request.Method == "batchRequests")
            {
                error = ErrInvalidRequest.Message + ": batchRequests cannot be nested";
            }
            else
            {
                (result, Exception? err) = HandleRequest(ctx, request.Method, request.Params);
                error = err?.Message ?? "";
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            error = $"panic: {e.Message}\n{e.StackTrace}";
        }
        using (result as IDisposable)
        {
            try
            {
                new BatchResponse { Method = request.Method, Result = result, Error = error }.Write(writer);
            }
            catch (Exception e) when (e is JsonError or LspJsonError)
            {
                writer.Truncate(start);
                throw new RequestException(e);
            }
        }
    }

    private BatchRequestsResponse NextPage(BatchPages pages, int maxResponseBytesPerPage)
    {
        if (maxResponseBytesPerPage <= 0)
        {
            maxResponseBytesPerPage = DefaultMaxResponseBytesPerPage;
        }
        int[] ends = pages.Ends;
        int start = pages.Next == 0 ? 0 : ends[pages.Next - 1] + 1;
        int next = PageEnd(pages, start, maxResponseBytesPerPage - """{"responses":[]}""".Length);
        if (next == ends.Length)
        {
            return new BatchRequestsResponse(pages.Responses[start..]);
        }
        string token = string.Create(CultureInfo.InvariantCulture, $"{id}-{Interlocked.Increment(ref batchPageID)}");
        next = PageEnd(pages, start, maxResponseBytesPerPage - """{"responses":[],"continuationToken":""}""".Length - token.Length);
        batchPages[token] = pages with { Next = next };
        return new BatchRequestsResponse(pages.Responses[start..ends[next - 1]], token);
    }

    /// <summary>After the last response that fits, but at least one.</summary>
    private static int PageEnd(BatchPages pages, int start, int available)
    {
        int next = pages.Next;
        while (next < pages.Ends.Length && (next == pages.Next || pages.Ends[next] - start <= available))
        {
            next++;
        }
        return next;
    }

    internal SnapshotData GetSnapshot(ulong handle, bool retain = false)
    {
        lock (snapshots)
        {
            if (!snapshots.TryGetValue(handle, out SnapshotData? data))
            {
                throw RequestException.Client($"snapshot {handle} not found");
            }
            data.RefCount += retain ? 1 : 0;
            return data;
        }
    }

    private void ReleaseSnapshot(ulong handle)
    {
        SnapshotData? data;
        lock (snapshots)
        {
            if (!snapshots.TryGetValue(handle, out data))
            {
                throw RequestException.Client($"snapshot {handle} not found");
            }
            if (--data.RefCount > 0)
            {
                return;
            }
            snapshots.Remove(handle);
        }
        data.Snapshot.Deref();
    }

    private Program GetProgram(IProjectParams @params) => GetSnapshot(@params.Snapshot).GetProgram(@params.Project);

    /// <summary>Releases all snapshots, however many references the client has to them.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0)
        {
            return;
        }
        ReleaseLanguageServerRefs();
        foreach (ulong lease in sourceFileLeases.Keys)
        {
            if (sourceFileLeases.TryRemove(lease, out SourceFileLease? file))
            {
                file.Dispose();
            }
        }
        SnapshotData[] released;
        lock (snapshots)
        {
            released = [.. snapshots.Values];
            snapshots.Clear();
        }
        foreach (SnapshotData data in released)
        {
            data.Snapshot.Deref();
        }
        (snapshotHost as StandaloneSnapshotHost)?.Close();
        batchPages.Clear();
    }
}
