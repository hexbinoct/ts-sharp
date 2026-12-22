// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/hostimpl.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Concurrency maps as PORTING.md describes: sync.Mutex → Lock, sync.RWMutex → ReaderWriterLockSlim (lock and unlock
// always happen in the same function, so its thread affinity matches Go's usage), goroutines → background threads,
// atomics → Interlocked. Go's time.Duration values are long nanoseconds.
//
// UTF16: positions in mapper responses are UTF-8 byte offsets or UTF-16 code unit offsets (the mapper chooses at
// initialize). Go normalizes both to UTF-8 byte offsets, its AST coordinates; here they are normalized to UTF-16 code
// unit offsets, ours (positionNormalizer).
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.JsonRpc;
using TsSharp.Semver;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Locale = TsSharp.Localization.Locale;
using Decoder = TsSharp.Json.Decoder;
using Encoder = TsSharp.Json.Encoder;
using Message = TsSharp.JsonRpc.Message;

namespace TsSharp.ContentMapping;

/// <summary>
/// Go: <c>dialFunc</c> — establishes a running connection to a mapper. In production it spawns the mapper's process;
/// tests substitute an in-memory connection. It returns the connection and a closer that tears it down.
/// </summary>
internal delegate (Conn conn, IGoCloser closer, string positionEncoding, string diagnosticSource, Exception err) dialFunc(Context ctx, Mapper mapper, Locale diagnosticLocale);

/// <summary>
/// Spawner starts a child process, returning its stdio as an io.ReadWriteCloser (Read is the process's stdout, Write is
/// its stdin) whose Close tears the process down. This seam keeps process creation out of this package: production
/// hosts spawn a real process, tests supply an in-process pipe.
/// </summary>
public interface Spawner
{
    (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr);
}

/// <summary>Go: <c>processExitState</c>.</summary>
public interface processExitState
{
    (int code, bool exited) ExitCode();
}

/// <summary>SpawnerFunc adapts a spawn function to the Spawner interface.</summary>
public sealed class SpawnerFunc(Func<string[], string, IGoWriter, (IGoReadWriteCloser rwc, Exception err)> f) : Spawner
{
    public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) => f(command, dir, stderr);
}

/// <summary>Logger receives content mapper protocol and process output as complete log lines.</summary>
public delegate void Logger(string message);

/// <summary>HostOptions configures optional content mapper process logging.</summary>
public struct HostOptions
{
    public Logger Logger;
}

/// <summary>
/// Go: <c>host</c> — manages one child process per mapper identity. It is the production implementation of Host.
/// </summary>
internal sealed class hostImpl : Host
{
    internal Context ctx;
    internal Action cancel;
    internal Func<bool> stop;
    internal dialFunc dial;
    internal timingCollector timing;

    internal readonly ReaderWriterLockSlim lifecycleMu = new(LockRecursionPolicy.SupportsRecursion);
    internal Locale diagnosticLocale;

    internal readonly Lock mu = new();
    internal Dictionary<string, mapperConn> conns;
    internal Dictionary<string, projectEntry> projects;
    internal Dictionary<string, projectLease> projectLeases;
    internal ulong nextProjectID;

    public Timings Timings() => timing.snapshot();

    public void SetLocale(Locale diagnosticLocale)
    {
        lifecycleMu.EnterWriteLock();
        try
        {
            if (this.diagnosticLocale.ToString() == diagnosticLocale.ToString())
            {
                return;
            }
            this.diagnosticLocale = diagnosticLocale;

            var closers = new List<IGoCloser>();
            lock (mu)
            {
                foreach (mapperConn entry in conns?.Values ?? (IEnumerable<mapperConn>)[])
                {
                    if (entry.closer != null)
                    {
                        closers.Add(entry.closer);
                    }
                    entry.conn = null;
                    entry.closer = null;
                    entry.err = null;
                    entry.positionEncoding = "";
                    entry.diagnosticSource = "";
                }
                foreach (projectEntry project in projects?.Values ?? (IEnumerable<projectEntry>)[])
                {
                    project.opened = false;
                }
            }
            foreach (IGoCloser closer in closers)
            {
                _ = closer.Close();
            }
        }
        finally
        {
            lifecycleMu.ExitWriteLock();
        }
    }

    public Project Project(ProjectSpec spec)
    {
        lifecycleMu.EnterReadLock();
        try
        {
            string key = ContentMapperUtil.projectSpecKey(spec);
            lock (mu)
            {
                if (projects == null)
                {
                    return null;
                }
                if (projectLeases.TryGetValue(key, out projectLease existing) && existing != null)
                {
                    return existing.retainLocked();
                }
                Mapper[] mappers = spec.Mappers ?? [];
                var lease = new projectLease
                {
                    host = this,
                    key = key,
                    mappers = (Mapper[])mappers.Clone(),
                    entries = new Dictionary<Mapper, string>(mappers.Length, ReferenceEqualityComparer.Instance),
                };
                lease.refs = 1;
                foreach (Mapper mapper in mappers)
                {
                    string entryKey = mapper.Identity() + ":" + nextProjectID.ToString(CultureInfo.InvariantCulture);
                    nextProjectID++;
                    var entry = new projectEntry { mapper = mapper, spec = spec, projectHandle = entryKey };
                    projects[entryKey] = entry;
                    if (!conns.TryGetValue(mapper.Identity(), out mapperConn connEntry) || connEntry == null)
                    {
                        connEntry = new mapperConn();
                        conns[mapper.Identity()] = connEntry;
                    }
                    connEntry.refs++;
                    lease.entries[mapper] = entryKey;
                }
                projectLeases[key] = lease;
                return lease;
            }
        }
        finally
        {
            lifecycleMu.ExitReadLock();
        }
    }

    internal Exception openProjectLocked(Context ctx, projectEntry entry)
    {
        if (entry.opened)
        {
            return null;
        }
        var (conn, _, diagnosticSource, err) = connForLocked(entry.mapper);
        if (err != null)
        {
            return err;
        }
        var (compilerOptions, marshalErr) = JsonUtil.Marshal(entry.spec.CompilerOptions);
        if (marshalErr != null)
        {
            return marshalErr;
        }
        mapperTimingCollector mapperTiming = timing.mapper(entry.mapper.Identity());
        long start = mapperTiming.startRequest();
        var (raw, callErr) = conn.Call(ctx, ContentMapperUtil.MethodOpenProject, new OpenProjectParams
        {
            ConfigFileName = entry.spec.ConfigFileName.AsString(),
            ProjectHandle = entry.projectHandle,
            Options = entry.mapper.Options,
            CompilerOptions = compilerOptions,
        });
        mapperTiming.finishRequest(mapperTiming.openProject, start);
        if (callErr != null)
        {
            return callErr;
        }
        var result = new OpenProjectResultBox();
        if (raw.Len() == 0 || JsonUtil.Unmarshal(raw.Text, result) != null)
        {
            return new ProjectError(ProjectErrorKind.MalformedResponse);
        }
        OpenProjectResult r = result.Value;
        string configIdentity = r.ConfigIdentity ?? "";
        if (entry.mapper.DynamicConfig && configIdentity == "")
        {
            return new ProjectError(ProjectErrorKind.MissingConfigIdentity);
        }
        if (!entry.mapper.DynamicConfig && configIdentity != "")
        {
            return new ProjectError(ProjectErrorKind.UnexpectedConfigIdentity);
        }
        if (!entry.mapper.DynamicConfig && (r.WatchedFiles?.Length ?? 0) != 0)
        {
            return new ProjectError(ProjectErrorKind.UnexpectedWatchedFiles);
        }
        entry.configIdentity = configIdentity;
        string[] watchedFiles = r.WatchedFiles ?? [];
        entry.watchedFiles = new RootedFilePath[watchedFiles.Length];
        for (int i = 0; i < watchedFiles.Length; i++)
        {
            var (typedFileName, ok) = TsPathUtil.TryRootedFilePathFromAbsolute(watchedFiles[i]);
            if (!ok)
            {
                return new ProjectError(ProjectErrorKind.NonAbsoluteWatchedFile);
            }
            entry.watchedFiles[i] = typedFileName;
        }
        OptionDiagnosticResult[] optionDiagnostics = r.OptionDiagnostics ?? [];
        entry.optionDiagnostics = new OptionDiagnostic[optionDiagnostics.Length];
        for (int i = 0; i < optionDiagnostics.Length; i++)
        {
            OptionDiagnosticResult diagnostic = optionDiagnostics[i];
            JsonValue[] rawPath = diagnostic.Path ?? [];
            var path = new OptionPathSegment[rawPath.Length];
            for (int j = 0; j < rawPath.Length; j++)
            {
                JsonValue rawSegment = rawPath[j];
                switch (rawSegment.Kind())
                {
                    case '"':
                    {
                        var dec = JsonUtil.NewDecoder(rawSegment.Text);
                        if (JsonUtil.UnmarshalDecode(dec, out string property) != null)
                        {
                            return new ProjectError(ProjectErrorKind.MalformedResponse);
                        }
                        path[j].Property = property;
                        break;
                    }
                    case '0':
                    {
                        long index;
                        try
                        {
                            index = JsonUtil.ReadInt(JsonUtil.NewDecoder(rawSegment.Text), 0, long.MinValue, long.MaxValue, "int");
                        }
                        catch (JsonError)
                        {
                            return new ProjectError(ProjectErrorKind.MalformedResponse);
                        }
                        if (index < 0 || index > int.MaxValue)
                        {
                            return new ProjectError(ProjectErrorKind.MalformedResponse);
                        }
                        path[j].Index = (int)index;
                        path[j].IsIndex = true;
                        break;
                    }
                    default:
                        return new ProjectError(ProjectErrorKind.MalformedResponse);
                }
            }
            entry.optionDiagnostics[i] = new OptionDiagnostic
            {
                Mapper = entry.mapper,
                Path = path,
                Source = diagnosticSource,
                Code = diagnostic.Code,
                MessageText = diagnostic.MessageText ?? "",
            };
        }
        entry.opened = true;
        return null;
    }

    /// <summary>An unmarshal target for OpenProjectResult (a struct, which UnmarshalerFrom cannot fill in place through an interface).</summary>
    private sealed class OpenProjectResultBox : UnmarshalerFrom
    {
        public OpenProjectResult Value;

        public void UnmarshalJSONFrom(Decoder dec) => Value.UnmarshalJSONFrom(dec);
    }

    internal Exception closeProject(Mapper mapper, Conn conn, string projectHandle)
    {
        mapperTimingCollector mapperTiming = timing.mapper(mapper.Identity());
        long start = mapperTiming.startRequest();
        var (_, err) = conn.Call(ctx, ContentMapperUtil.MethodCloseProject, new CloseProjectParams { ProjectHandle = projectHandle });
        mapperTiming.finishRequest(mapperTiming.closeProject, start);
        return err;
    }

    public Action Acquire(Mapper[] mappers)
    {
        mappers ??= [];
        var seen = new HashSet<string>(mappers.Length, StringComparer.Ordinal);
        var identities = new List<string>(mappers.Length);
        lock (mu)
        {
            if (conns != null)
            {
                foreach (Mapper mapper in mappers)
                {
                    string identity = mapper.Identity();
                    if (!seen.Add(identity))
                    {
                        continue;
                    }
                    identities.Add(identity);
                    if (!conns.TryGetValue(identity, out mapperConn entry) || entry == null)
                    {
                        entry = new mapperConn();
                        conns[identity] = entry;
                    }
                    entry.refs++;
                }
            }
        }
        string[] released = identities.ToArray();
        int once = 0;
        // Go: sync.OnceFunc
        return () =>
        {
            if (Interlocked.Exchange(ref once, 1) == 0)
            {
                release(released);
            }
        };
    }

    /// <summary>Transform sends the file's content to the mapper's process and decodes the transformed result.</summary>
    public (Result result, Exception err) Transform(Mapper mapper, Request request)
    {
        Project project = Project(new ProjectSpec
        {
            Mappers = [mapper],
            CompilerOptions = new CompilerOptions(),
        });
        try
        {
            return project.Transform(mapper, request);
        }
        finally
        {
            project.Close();
        }
    }

    internal (Result result, Exception err) transformLocked(Mapper mapper, Request request, string projectHandle)
    {
        if (projectHandle == "")
        {
            return (default, GoErrors.New("content mapper project handle is required"));
        }
        var (conn, positionEncoding, diagnosticSource, err) = connFor(mapper);
        if (err != null)
        {
            return (default, ContentMapperUtil.NewTransformError(TransformErrorKind.Initialize, err));
        }
        mapperTimingCollector mapperTiming = timing.mapper(mapper.Identity());
        long start = mapperTiming.startRequest();
        var (raw, callErr) = conn.Call(ctx, ContentMapperUtil.MethodTransform, new TransformParams
        {
            FileName = request.FileName.AsString(),
            Content = request.Content,
            ProjectHandle = projectHandle,
        });
        mapperTiming.finishRequest(mapperTiming.transform, start);
        if (callErr != null)
        {
            return (default, ContentMapperUtil.NewTransformError(TransformErrorKind.Request, callErr));
        }
        var (decoded, decodeErr) = ContentMapperUtil.decodeTransformResult(raw, request.Content, positionEncoding, diagnosticSource);
        if (decodeErr != null)
        {
            return (default, ContentMapperUtil.NewTransformError(TransformErrorKind.Response, decodeErr));
        }
        return (decoded, null);
    }

    /// <summary>
    /// Close shuts down every mapper process. It is safe to call more than once and is invoked automatically when the
    /// context passed to New is cancelled.
    /// </summary>
    public Exception Close()
    {
        cancel();
        var closers = new List<IGoCloser>();
        lifecycleMu.EnterWriteLock();
        try
        {
            stop();
            lock (mu)
            {
                foreach (mapperConn mc in conns?.Values ?? (IEnumerable<mapperConn>)[])
                {
                    if (mc.closer != null)
                    {
                        closers.Add(mc.closer);
                    }
                }
                conns = null;
                projects = null;
                projectLeases = null;
            }
            var errs = new List<Exception>();
            foreach (IGoCloser closer in closers)
            {
                Exception err = closer.Close();
                if (err != null)
                {
                    errs.Add(err);
                }
            }
            return GoErrors.Join(errs.ToArray());
        }
        finally
        {
            lifecycleMu.ExitWriteLock();
        }
    }

    /// <summary>
    /// connFor returns the connection for a mapper's identity, spawning its process on first use. Mappers sharing an
    /// identity share a single process.
    /// </summary>
    internal (Conn conn, string positionEncoding, string diagnosticSource, Exception err) connFor(Mapper mapper)
    {
        lock (mu)
        {
            return connForLocked(mapper);
        }
    }

    internal (Conn conn, string positionEncoding, string diagnosticSource, Exception err) connForLocked(Mapper mapper)
    {
        if (conns == null)
        {
            return (null, "", "", GoErrors.New("content mapper host is closed"));
        }
        string identity = mapper.Identity();
        if (!conns.TryGetValue(identity, out mapperConn entry) || entry == null)
        {
            entry = new mapperConn();
            conns[identity] = entry;
        }
        if (entry.conn != null || entry.err != null)
        {
            return (entry.conn, entry.positionEncoding, entry.diagnosticSource, entry.err);
        }
        var (conn, closer, positionEncoding, diagnosticSource, err) = dial(ctx, mapper, diagnosticLocale);
        entry.conn = conn;
        entry.closer = closer;
        entry.err = err;
        entry.positionEncoding = positionEncoding;
        entry.diagnosticSource = diagnosticSource;
        return (conn, positionEncoding, diagnosticSource, err);
    }

    internal void release(string[] identities)
    {
        var closers = new List<IGoCloser>();
        lock (mu)
        {
            if (conns != null)
            {
                foreach (string identity in identities)
                {
                    if (!conns.TryGetValue(identity, out mapperConn entry) || entry == null)
                    {
                        continue;
                    }
                    entry.refs--;
                    if (entry.refs == 0)
                    {
                        conns.Remove(identity);
                        if (entry.closer != null)
                        {
                            closers.Add(entry.closer);
                        }
                    }
                }
            }
        }
        foreach (IGoCloser closer in closers)
        {
            _ = closer.Close();
        }
    }
}

internal sealed class projectEntry
{
    internal Mapper mapper;
    internal ProjectSpec spec;
    internal string projectHandle;
    internal bool opened;
    internal string configIdentity = "";
    internal RootedFilePath[] watchedFiles;
    internal OptionDiagnostic[] optionDiagnostics;
}

internal sealed class mapperConn
{
    internal Conn conn;
    internal IGoCloser closer;
    // err, when non-null, records that this mapper failed to start; it is cached so we do not repeatedly try (and fail)
    // to spawn a broken mapper.
    internal Exception err;
    internal string positionEncoding = "";
    internal string diagnosticSource = "";
    // refs is the number of active Acquire calls retaining this identity.
    internal int refs;
}

internal sealed class operationTiming
{
    private long count;
    private long duration;

    internal void record(long start)
    {
        Interlocked.Increment(ref count);
        Interlocked.Add(ref duration, IpcUtil.Since(start));
    }

    internal OperationTiming snapshot() => new() { Count = (ulong)Interlocked.Read(ref count), Duration = Interlocked.Read(ref duration) };
}

internal sealed class timingCollector
{
    internal readonly Lock mu = new();
    internal Dictionary<string, mapperTimingCollector> mappers;
    internal ulong activeRequests;
    internal long requestWaitStart;
    internal long requestWaitElapsed;

    internal mapperTimingCollector mapper(string identity)
    {
        lock (mu)
        {
            if (mappers.TryGetValue(identity, out mapperTimingCollector timing) && timing != null)
            {
                return timing;
            }
            timing = new mapperTimingCollector { owner = this };
            mappers[identity] = timing;
            return timing;
        }
    }

    internal Timings snapshot()
    {
        long requestWait;
        Dictionary<string, mapperTimingCollector> copy;
        lock (mu)
        {
            requestWait = requestWaitElapsed;
            if (activeRequests != 0)
            {
                requestWait += IpcUtil.Since(requestWaitStart);
            }
            copy = new Dictionary<string, mapperTimingCollector>(mappers, StringComparer.Ordinal);
        }
        var result = new Timings { Mappers = new Dictionary<string, MapperTimings>(copy.Count, StringComparer.Ordinal), RequestWait = requestWait };
        foreach (var (identity, timing) in copy)
        {
            result.Mappers[identity] = new MapperTimings
            {
                Spawn = timing.spawn.snapshot(),
                Initialize = timing.initialize.snapshot(),
                OpenProject = timing.openProject.snapshot(),
                CloseProject = timing.closeProject.snapshot(),
                Transform = timing.transform.snapshot(),
            };
        }
        return result;
    }
}

internal sealed class mapperTimingCollector
{
    internal readonly operationTiming spawn = new();
    internal readonly operationTiming initialize = new();
    internal readonly operationTiming openProject = new();
    internal readonly operationTiming closeProject = new();
    internal readonly operationTiming transform = new();
    internal timingCollector owner;

    internal long startRequest()
    {
        lock (owner.mu)
        {
            if (owner.activeRequests == 0)
            {
                owner.requestWaitStart = IpcUtil.Now();
            }
            owner.activeRequests++;
        }
        return IpcUtil.Now();
    }

    internal void finishRequest(operationTiming operation, long start)
    {
        operation.record(start);
        lock (owner.mu)
        {
            owner.activeRequests--;
            if (owner.activeRequests == 0)
            {
                owner.requestWaitElapsed += IpcUtil.Since(owner.requestWaitStart);
            }
        }
    }
}

internal sealed class loggingProtocol(Protocol protocol, string mapperName, Logger logger) : Protocol
{
    private void log(string direction, object message)
    {
        var (data, err) = JsonUtil.Marshal(message);
        if (err != null)
        {
            logger("[content mapper: " + mapperName + "] " + direction + ": <failed to serialize: " + err.Message + ">");
            return;
        }
        logger("[content mapper: " + mapperName + "] " + direction + ": " + data);
    }

    public (Message msg, Exception err) ReadMessage()
    {
        var (message, err) = protocol.ReadMessage();
        if (err == null)
        {
            log("receive", message);
        }
        return (message, err);
    }

    public Exception WriteRequest(ID id, string method, object @params)
    {
        log("send", new RequestMessage { ID = id, Method = method, Params = @params });
        return protocol.WriteRequest(id, method, @params);
    }

    public Exception WriteNotification(string method, object @params)
    {
        log("send", new RequestMessage { Method = method, Params = @params });
        return protocol.WriteNotification(method, @params);
    }

    public Exception WriteResponse(ID id, object result)
    {
        log("send", new ResponseMessage { ID = id, Result = result });
        return protocol.WriteResponse(id, result);
    }

    public Exception WriteError(ID id, ResponseError responseError)
    {
        log("send", new ResponseMessage { ID = id, Error = responseError });
        return protocol.WriteError(id, responseError);
    }
}

internal sealed class stderrLogger(string mapperName, Logger logger) : IGoWriter
{
    private readonly Lock mu = new();
    private readonly List<byte> pending = new();

    public (int n, Exception err) Write(ReadOnlySpan<byte> data)
    {
        lock (mu)
        {
            pending.AddRange(data);
            while (true)
            {
                int index = pending.IndexOf((byte)'\n');
                if (index < 0)
                {
                    break;
                }
                log(trimCR(Encoding.UTF8.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pending)[..index])));
                pending.RemoveRange(0, index + 1);
            }
            return (data.Length, null);
        }
    }

    internal void flush()
    {
        lock (mu)
        {
            if (pending.Count != 0)
            {
                log(trimCR(Encoding.UTF8.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pending))));
                pending.Clear();
            }
        }
    }

    private static string trimCR(string s) => s.EndsWith('\r') ? s[..^1] : s;

    private void log(string message) => logger("[content mapper: " + mapperName + "] stderr: " + message);
}

internal sealed class loggedProcess(IGoReadWriteCloser inner, stderrLogger stderr) : IGoReadWriteCloser
{
    public (int n, Exception err) Read(Span<byte> p) => inner.Read(p);

    public (int n, Exception err) Write(ReadOnlySpan<byte> p) => inner.Write(p);

    public Exception Close()
    {
        Exception err = inner.Close();
        stderr.flush();
        return err;
    }
}

internal sealed class closeOnceReadWriteCloser(IGoReadWriteCloser inner) : IGoReadWriteCloser, processExitState
{
    private readonly Lock onceMu = new();
    private bool done;
    private Exception err;

    public (int n, Exception err) Read(Span<byte> p) => inner.Read(p);

    public (int n, Exception err) Write(ReadOnlySpan<byte> p) => inner.Write(p);

    public Exception Close()
    {
        lock (onceMu)
        {
            if (!done)
            {
                done = true;
                err = inner.Close();
            }
            return err;
        }
    }

    public (int code, bool exited) ExitCode()
    {
        if (inner is processExitState state)
        {
            return state.ExitCode();
        }
        return (0, false);
    }
}

internal sealed class projectLease : Project
{
    internal hostImpl host;
    internal string key;
    internal Mapper[] mappers;
    internal Dictionary<Mapper, string> entries;
    internal int refs;
    private int once;

    internal Project retainLocked()
    {
        refs++;
        return new retainedProject(this);
    }

    public Exception Refresh()
    {
        host.lifecycleMu.EnterReadLock();
        try
        {
            lock (host.mu)
            {
                if (host.projects == null)
                {
                    return null;
                }
                Exception result = null;
                foreach (string key in entries.Values)
                {
                    if (!host.projects.TryGetValue(key, out projectEntry entry) || entry == null || !entry.opened)
                    {
                        continue;
                    }
                    if (host.conns.TryGetValue(entry.mapper.Identity(), out mapperConn connEntry) && connEntry != null && connEntry.conn != null)
                    {
                        result = GoErrors.Join(result, host.closeProject(entry.mapper, connEntry.conn, entry.projectHandle));
                    }
                    entry.opened = false;
                }
                return result;
            }
        }
        finally
        {
            host.lifecycleMu.ExitReadLock();
        }
    }

    public (string[] identities, Exception err) Identities()
    {
        host.lifecycleMu.EnterReadLock();
        try
        {
            lock (host.mu)
            {
                if (host.projects == null)
                {
                    return (null, null);
                }
                var identities = new List<string>(entries.Count);
                foreach (Mapper mapper in mappers)
                {
                    string key = entries[mapper];
                    if (!host.projects.TryGetValue(key, out projectEntry entry) || entry == null)
                    {
                        continue;
                    }
                    if (mapper.DynamicConfig)
                    {
                        Exception err = host.openProjectLocked(host.ctx, entry);
                        if (err != null)
                        {
                            return (null, err);
                        }
                        identities.Add(ContentMapperUtil.combinedIdentity(mapper, entry.configIdentity, entry.spec.CompilerOptions));
                    }
                    else
                    {
                        Uint128 hash = mapper.TransformIdentity(entry.spec.CompilerOptions);
                        identities.Add(mapper.Identity() + ":" + ContentMapperUtil.hexOf(hash));
                    }
                }
                return (identities.ToArray(), null);
            }
        }
        finally
        {
            host.lifecycleMu.ExitReadLock();
        }
    }

    public (string identity, Exception err) Identity(Mapper mapper)
    {
        host.lifecycleMu.EnterReadLock();
        try
        {
            lock (host.mu)
            {
                if (host.projects == null)
                {
                    return ("", null);
                }
                if (mapper == null || !entries.TryGetValue(mapper, out string key))
                {
                    return ("", null);
                }
                if (!host.projects.TryGetValue(key, out projectEntry entry) || entry == null)
                {
                    return ("", null);
                }
                if (mapper.DynamicConfig)
                {
                    Exception err = host.openProjectLocked(host.ctx, entry);
                    if (err != null)
                    {
                        return ("", err);
                    }
                    return (ContentMapperUtil.combinedIdentity(mapper, entry.configIdentity, entry.spec.CompilerOptions), null);
                }
                Uint128 hash = mapper.TransformIdentity(entry.spec.CompilerOptions);
                return (mapper.Identity() + ":" + ContentMapperUtil.hexOf(hash), null);
            }
        }
        finally
        {
            host.lifecycleMu.ExitReadLock();
        }
    }

    public (RootedFilePath[] files, Exception err) WatchedFiles()
    {
        host.lifecycleMu.EnterReadLock();
        try
        {
            lock (host.mu)
            {
                if (host.projects == null)
                {
                    return (null, null);
                }
                List<RootedFilePath> files = null;
                foreach (string key in entries.Values)
                {
                    if (!host.projects.TryGetValue(key, out projectEntry entry) || entry == null)
                    {
                        continue;
                    }
                    if (entry.mapper.DynamicConfig)
                    {
                        Exception err = host.openProjectLocked(host.ctx, entry);
                        if (err != null)
                        {
                            return (null, err);
                        }
                    }
                    files ??= [];
                    files.AddRange(entry.watchedFiles ?? []);
                }
                if (files == null)
                {
                    return (null, null);
                }
                RootedFilePath[] sorted = files.ToArray();
                GoSort.SortFunc<RootedFilePath>(sorted, static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
                // Go: slices.Compact
                int n = 0;
                for (int i = 0; i < sorted.Length; i++)
                {
                    if (n == 0 || sorted[i] != sorted[n - 1])
                    {
                        sorted[n++] = sorted[i];
                    }
                }
                return (sorted[..n], null);
            }
        }
        finally
        {
            host.lifecycleMu.ExitReadLock();
        }
    }

    public OptionDiagnostic[] Diagnostics()
    {
        host.lifecycleMu.EnterReadLock();
        try
        {
            lock (host.mu)
            {
                if (host.projects == null)
                {
                    return null;
                }
                List<OptionDiagnostic> diagnostics = null;
                foreach (Mapper mapper in mappers)
                {
                    if (!entries.TryGetValue(mapper, out string key) || !host.projects.TryGetValue(key, out projectEntry entry) || entry == null)
                    {
                        continue;
                    }
                    if (!entry.opened)
                    {
                        continue;
                    }
                    diagnostics ??= [];
                    diagnostics.AddRange(entry.optionDiagnostics ?? []);
                }
                return diagnostics?.ToArray();
            }
        }
        finally
        {
            host.lifecycleMu.ExitReadLock();
        }
    }

    public (Result result, Exception err) Transform(Mapper mapper, Request request)
    {
        host.lifecycleMu.EnterReadLock();
        try
        {
            string handle;
            host.mu.Enter();
            try
            {
                projectEntry entry = null;
                if (host.projects != null && mapper != null && entries.TryGetValue(mapper, out string key))
                {
                    host.projects.TryGetValue(key, out entry);
                }
                if (entry == null)
                {
                    return (default, GoErrors.New("content mapper project is closed"));
                }
                Exception err = host.openProjectLocked(host.ctx, entry);
                if (err != null)
                {
                    if (GoErrors.AsType<InitializeError>(err).ok)
                    {
                        return (default, ContentMapperUtil.NewTransformError(TransformErrorKind.Initialize, err));
                    }
                    return (default, ContentMapperUtil.NewTransformError(TransformErrorKind.Project, err));
                }
                handle = entry.projectHandle;
            }
            finally
            {
                host.mu.Exit();
            }
            return host.transformLocked(mapper, request, handle);
        }
        finally
        {
            host.lifecycleMu.ExitReadLock();
        }
    }

    public Exception Close()
    {
        Exception result = null;
        if (Interlocked.Exchange(ref once, 1) == 0)
        {
            result = release();
        }
        return result;
    }

    internal Exception release()
    {
        Exception result = null;
        host.lifecycleMu.EnterReadLock();
        try
        {
            var releasedIdentities = new List<string>();
            host.mu.Enter();
            refs--;
            if (refs < 0)
            {
                host.mu.Exit();
                throw new InvalidOperationException("content mapper project reference count below zero");
            }
            if (refs != 0)
            {
                host.mu.Exit();
                return null;
            }
            if (host.projectLeases != null && host.projectLeases.TryGetValue(key, out projectLease current) && ReferenceEquals(current, this))
            {
                host.projectLeases.Remove(key);
            }
            foreach (string key in entries.Values)
            {
                if (host.projects == null || !host.projects.TryGetValue(key, out projectEntry entry) || entry == null)
                {
                    continue;
                }
                if (entry.opened)
                {
                    if (host.conns != null && host.conns.TryGetValue(entry.mapper.Identity(), out mapperConn connEntry) && connEntry != null && connEntry.conn != null)
                    {
                        result = GoErrors.Join(result, host.closeProject(entry.mapper, connEntry.conn, entry.projectHandle));
                    }
                }
                host.projects.Remove(key);
                releasedIdentities.Add(entry.mapper.Identity());
            }
            host.mu.Exit();
            host.release(releasedIdentities.ToArray());
        }
        finally
        {
            host.lifecycleMu.ExitReadLock();
        }
        return result;
    }
}

internal sealed class retainedProject(projectLease lease) : Project
{
    private int once;

    public Exception Refresh() => lease.Refresh();

    public (string[] identities, Exception err) Identities() => lease.Identities();

    public (string identity, Exception err) Identity(Mapper mapper) => lease.Identity(mapper);

    public (RootedFilePath[] files, Exception err) WatchedFiles() => lease.WatchedFiles();

    public OptionDiagnostic[] Diagnostics() => lease.Diagnostics();

    public (Result result, Exception err) Transform(Mapper mapper, Request request) => lease.Transform(mapper, request);

    public Exception Close()
    {
        Exception err = null;
        if (Interlocked.Exchange(ref once, 1) == 0)
        {
            err = lease.release();
        }
        return err;
    }
}

internal sealed class positionNormalizer
{
    private string text;
    private string encoding;
    private byte[] utf8;
    private Ast.PositionMap positionMap;
    private int length;

    internal static (positionNormalizer normalizer, Exception err) newPositionNormalizer(string text, string encoding)
    {
        var normalizer = new positionNormalizer { text = text ?? "", encoding = encoding };
        switch (encoding)
        {
            case ContentMapperUtil.PositionEncodingUTF8:
                // UTF16: Go's text is UTF-8, so a UTF-8 position is a byte offset into it; ours needs the (WTF-)UTF-8 bytes
                // to validate code point boundaries and the position map to convert to UTF-16.
                normalizer.utf8 = toWtf8(normalizer.text);
                normalizer.positionMap = Ast.AstUtil.ComputePositionMap(normalizer.text);
                normalizer.length = normalizer.utf8.Length;
                break;
            case ContentMapperUtil.PositionEncodingUTF16:
                // UTF16: Go maps UTF-16 positions to its UTF-8 offsets; ours are UTF-16 already.
                normalizer.length = normalizer.text.Length;
                break;
            default:
                return (null, GoErrors.Errorf("unsupported position encoding " + SemverUtil.GoQuote(encoding)));
        }
        return (normalizer, null);
    }

    /// <summary>The (WTF-)UTF-8 encoding of text: what Go's string holds (lone surrogates take 3 bytes).</summary>
    private static byte[] toWtf8(string text)
    {
        var bytes = new List<byte>(text.Length);
        Span<byte> buf = stackalloc byte[4];
        for (int i = 0; i < text.Length; i++)
        {
            int r = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                r = char.ConvertToUtf32(text[i], text[i + 1]);
                i++;
            }
            int n = StringUtil.EncodeWtf8(r, buf);
            bytes.AddRange(buf[..n]);
        }
        return bytes.ToArray();
    }

    internal (int position, Exception err) normalizeTextPos(int position) => normalize(position);

    internal (int position, Exception err) normalize(long position)
    {
        if (position < 0)
        {
            return (0, GoErrors.Errorf("position " + position.ToString(CultureInfo.InvariantCulture) + " is negative"));
        }
        if (position > length)
        {
            return (0, GoErrors.Errorf("position " + position.ToString(CultureInfo.InvariantCulture) + " exceeds " + encoding + " length " + length.ToString(CultureInfo.InvariantCulture)));
        }
        int p = (int)position;
        switch (encoding)
        {
            case ContentMapperUtil.PositionEncodingUTF8:
                // Go: utf8.RuneStart(text[bytePosition])
                if (p < utf8.Length && (utf8[p] & 0xC0) == 0x80)
                {
                    return (0, GoErrors.Errorf("position " + position.ToString(CultureInfo.InvariantCulture) + " splits a Unicode code point"));
                }
                return (positionMap.UTF8ToUTF16(p), null);
            default:
                // Go converts to UTF-8 and checks utf8.RuneStart: only the middle of a surrogate pair splits a code point.
                if (p > 0 && p < text.Length && char.IsLowSurrogate(text[p]) && char.IsHighSurrogate(text[p - 1]))
                {
                    return (0, GoErrors.Errorf("position " + position.ToString(CultureInfo.InvariantCulture) + " splits a Unicode code point"));
                }
                return (p, null);
        }
    }
}

/// <summary>
/// rejectHandler rejects any request initiated by the mapper. The content mapper protocol is currently parent-driven
/// only; a request from the child is a protocol violation.
/// </summary>
internal sealed class rejectHandler : Handler
{
    public (object result, Exception err) HandleRequest(Context ctx, string method, JsonValue @params) =>
        (null, GoErrors.Errorf("content mapper sent an unexpected request: " + method));

    public Exception HandleNotification(Context ctx, string method, JsonValue @params) => null;
}

public static partial class ContentMapperUtil
{
    internal const int initializeTimeoutSeconds = 5;

    internal static readonly TimeSpan initializeTimeout = TimeSpan.FromSeconds(initializeTimeoutSeconds);

    /// <summary>
    /// NewHost creates a Host that spawns each mapper's process via the given spawner and drives it over a JSON-RPC
    /// connection. The host's lifetime is bound to ctx: cancelling it (e.g. the CLI's signal context on SIGINT, or a
    /// build/watch session ending) tears every mapper process down, so owners of a session context need not close the
    /// host explicitly. Close does the same synchronously.
    /// </summary>
    public static Host NewHost(Context ctx, Spawner spawner, Locale diagnosticLocale) =>
        NewHostWithOptions(ctx, spawner, diagnosticLocale, new HostOptions());

    /// <summary>NewHostWithOptions creates a Host with optional protocol and process logging.</summary>
    public static Host NewHostWithOptions(Context ctx, Spawner spawner, Locale diagnosticLocale, HostOptions options)
    {
        Logger logger = options.Logger;
        var timing = new timingCollector { mappers = new Dictionary<string, mapperTimingCollector>(StringComparer.Ordinal) };
        return newWithDial(ctx, diagnosticLocale, timing, (ctx, mapper, diagnosticLocale) =>
        {
            if (mapper.Exec is not { Length: > 0 })
            {
                return (null, null, "", "", GoErrors.Errorf("content mapper " + SemverUtil.GoQuote(mapper.Package) + " declares no command to run"));
            }
            mapperTimingCollector mapperTiming = timing.mapper(mapper.Identity());
            string diagnosticName = mapper.DiagnosticName();
            long spawnStart = IpcUtil.Now();
            IGoWriter stderr = GoIo.Discard;
            stderrLogger stderrLog = null;
            if (logger != null)
            {
                stderrLog = new stderrLogger(diagnosticName, logger);
                stderr = stderrLog;
            }
            var (rwc, err) = spawner.Spawn(mapper.Exec, mapper.PackageDirectory.AsString(), stderr);
            mapperTiming.spawn.record(spawnStart);
            if (err != null)
            {
                return (null, null, "", "", new InitializeError { Kind = InitializeErrorKind.ProcessStart, MapperName = diagnosticName, Command = mapper.Exec[0], Detail = err.Message });
            }
            if (stderrLog != null)
            {
                rwc = new loggedProcess(rwc, stderrLog);
            }
            rwc = new closeOnceReadWriteCloser(rwc);
            Protocol protocol = IpcUtil.NewJSONRPCProtocol(rwc);
            if (logger != null)
            {
                protocol = new loggingProtocol(protocol, diagnosticName, logger);
            }
            AsyncConn conn = IpcUtil.NewAsyncConnWithProtocol(rwc, protocol, new rejectHandler());
            IGoReadWriteCloser running = rwc;
            GoRoutine.Go(() =>
            {
                _ = conn.Run(ctx);
                _ = running.Close();
            });
            var (initializeCtx, cancel) = Context.WithTimeout(ctx, initializeTimeout);
            long initializeStart = mapperTiming.startRequest();
            var (positionEncoding, diagnosticSource, handshakeErr) = handshake(initializeCtx, conn, diagnosticLocale);
            mapperTiming.finishRequest(mapperTiming.initialize, initializeStart);
            Exception initializeCtxErr = initializeCtx.Err();
            cancel();
            if (handshakeErr != null)
            {
                int exitCode = 0;
                bool exited = false;
                if (rwc is processExitState exitState)
                {
                    (exitCode, exited) = exitState.ExitCode();
                }
                _ = rwc.Close();
                var (initializeError, ok) = GoErrors.AsType<InitializeError>(handshakeErr);
                if (ok)
                {
                    initializeError.MapperName = diagnosticName;
                    return (null, null, "", "", initializeError);
                }
                if (exited)
                {
                    return (null, null, "", "", new InitializeError { Kind = InitializeErrorKind.ProcessExit, MapperName = diagnosticName, ExitCode = exitCode });
                }
                if (initializeCtxErr != null || GoErrors.Is(handshakeErr, Context.Canceled) || GoErrors.Is(handshakeErr, Context.DeadlineExceeded))
                {
                    return (null, null, "", "", new InitializeError { Kind = InitializeErrorKind.NoResponse, MapperName = diagnosticName, TimeoutSeconds = initializeTimeoutSeconds });
                }
                return (null, null, "", "", new InitializeError { Kind = InitializeErrorKind.Request, MapperName = diagnosticName, Detail = handshakeErr.Message });
            }
            return (conn, rwc, positionEncoding, diagnosticSource, null);
        });
    }

    internal static hostImpl newWithDial(Context ctx, Locale diagnosticLocale, timingCollector timing, dialFunc dial)
    {
        var (hostCtx, cancel) = Context.WithCancel(ctx);
        var h = new hostImpl
        {
            ctx = hostCtx,
            cancel = cancel,
            dial = dial,
            timing = timing,
            diagnosticLocale = diagnosticLocale,
            conns = new Dictionary<string, mapperConn>(StringComparer.Ordinal),
            projects = new Dictionary<string, projectEntry>(StringComparer.Ordinal),
            projectLeases = new Dictionary<string, projectLease>(StringComparer.Ordinal),
        };
        h.stop = Context.AfterFunc(ctx, () => _ = h.Close());
        return h;
    }

    /// <summary>Go: <c>%p</c> of a pointer — a unique, stable token per object for the lifetime of the object.</summary>
    private static readonly ConditionalWeakTable<object, object> s_pointerIDs = new();
    private static long s_nextPointerID;

    private static string pointerKey(object o)
    {
        if (o == null)
        {
            return "0x0";
        }
        object id = s_pointerIDs.GetValue(o, static _ => Interlocked.Increment(ref s_nextPointerID));
        return "0x" + ((long)id).ToString("x", CultureInfo.InvariantCulture);
    }

    internal static string projectSpecKey(ProjectSpec spec)
    {
        var key = new StringBuilder();
        key.Append(spec.ConfigFileName.AsString()).Append('\0').Append(pointerKey(spec.CompilerOptions));
        foreach (Mapper mapper in spec.Mappers ?? [])
        {
            key.Append('\0').Append(pointerKey(mapper));
        }
        return key.ToString();
    }

    /// <summary>Go: <c>hex.EncodeToString(hash.Bytes())</c> (big-endian Hi then Lo).</summary>
    internal static string hexOf(Uint128 hash) =>
        hash.Hi.ToString("x16", CultureInfo.InvariantCulture) + hash.Lo.ToString("x16", CultureInfo.InvariantCulture);

    internal static string combinedIdentity(Mapper mapper, string configIdentity, CompilerOptions compilerOptions)
    {
        Uint128 transformIdentity = mapper.TransformIdentity(compilerOptions);
        var buf = new List<byte>();
        buf.AddRange(Encoding.UTF8.GetBytes(mapper.Identity()));
        buf.Add(0);
        buf.AddRange(Encoding.UTF8.GetBytes(mapper.Options ?? ""));
        buf.Add(0);
        buf.AddRange(Encoding.UTF8.GetBytes(configIdentity ?? ""));
        buf.Add(0);
        Span<byte> bytes = stackalloc byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(bytes, transformIdentity.Hi);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], transformIdentity.Lo);
        buf.AddRange(bytes);
        Uint128 hash = Xxh3.Hash128(buf.ToArray());
        return mapper.Identity() + ":" + hexOf(hash);
    }

    internal static (string positionEncoding, string diagnosticSource, Exception err) handshake(Context ctx, Conn conn, Locale diagnosticLocale)
    {
        var (raw, err) = conn.Call(ctx, MethodInitialize, new InitializeParams
        {
            Locale = diagnosticLocale.ToString(),
            PositionEncodings = [PositionEncodingUTF8, PositionEncodingUTF16],
        });
        if (err != null)
        {
            return ("", "", err);
        }
        var res = new initializeResultBox();
        Exception unmarshalErr = raw.Len() == 0 ? GoErrors.New("unexpected end of JSON input") : JsonUtil.Unmarshal(raw.Text, res);
        if (unmarshalErr != null)
        {
            return ("", "", new InitializeError { Kind = InitializeErrorKind.InvalidResponse, Detail = unmarshalErr.Message });
        }
        string positionEncoding = res.Value.PositionEncoding ?? "";
        string diagnosticSource = res.Value.DiagnosticSource ?? "";
        if (positionEncoding != PositionEncodingUTF8 && positionEncoding != PositionEncodingUTF16)
        {
            return ("", "", new InitializeError { Kind = InitializeErrorKind.PositionEncoding, PositionEncoding = positionEncoding });
        }
        if (diagnosticSource.Trim() == "")
        {
            return ("", "", new InitializeError { Kind = InitializeErrorKind.EmptyDiagnosticSource });
        }
        if (StringUtil.EqualFold(diagnosticSource, "typescript") || StringUtil.EqualFold(diagnosticSource, "tsc"))
        {
            return ("", "", new InitializeError { Kind = InitializeErrorKind.ReservedDiagnosticSource, DiagnosticSource = diagnosticSource });
        }
        List<string> nativeExtensions = CoreUtil.Flatten<string>(TsPathUtil.AllSupportedExtensionsWithJson) ?? [];
        foreach (string extension in nativeExtensions)
        {
            if (StringUtil.EqualFold(diagnosticSource, extension.StartsWith('.') ? extension[1..] : extension))
            {
                return ("", "", new InitializeError { Kind = InitializeErrorKind.ReservedDiagnosticSource, DiagnosticSource = diagnosticSource });
            }
        }
        return (positionEncoding, diagnosticSource, null);
    }

    private sealed class initializeResultBox : UnmarshalerFrom
    {
        public InitializeResult Value;

        public void UnmarshalJSONFrom(Decoder dec) => Value.UnmarshalJSONFrom(dec);
    }

    private sealed class transformResultBox : UnmarshalerFrom
    {
        public TransformResult Value;

        public void UnmarshalJSONFrom(Decoder dec) => Value.UnmarshalJSONFrom(dec);
    }

    internal static (Result result, Exception err) decodeTransformResult(JsonValue raw, string originalText, string positionEncoding, string diagnosticSource)
    {
        var box = new transformResultBox();
        Exception err = raw.Len() == 0 ? GoErrors.New("unexpected end of JSON input") : JsonUtil.Unmarshal(raw.Text, box);
        if (err != null)
        {
            return (default, err);
        }
        TransformResult res = box.Value;
        var (mapped, originalPositions, mappedErr) = decodeMappedOutput(res.MappedOutput, originalText, positionEncoding, diagnosticSource);
        if (mappedErr != null)
        {
            return (default, mappedErr);
        }
        var result = new Result
        {
            Text = mapped.Text,
            VirtualExtension = mapped.VirtualExtension,
            Mappings = mapped.Mappings,
            DiagnosticDirectives = mapped.DiagnosticDirectives,
        };
        SupplementalOutput[] supplementalOutputs = res.Supplemental ?? [];
        List<MappedResult> supplementalResults = null;
        for (int supplementalIndex = 0; supplementalIndex < supplementalOutputs.Length; supplementalIndex++)
        {
            var (supplementalMapped, _, supplementalErr) = decodeMappedOutput(supplementalOutputs[supplementalIndex].MappedOutput, originalText, positionEncoding, diagnosticSource);
            if (supplementalErr != null)
            {
                var (directiveError, ok) = GoErrors.AsType<DiagnosticDirectiveError>(supplementalErr);
                if (ok)
                {
                    directiveError.SupplementalIndex = supplementalIndex;
                }
                return (default, supplementalErr);
            }
            supplementalResults ??= [];
            supplementalResults.Add(supplementalMapped);
        }
        result.Supplemental = supplementalResults?.ToArray();
        List<Ast.Diagnostic> diagnostics = null;
        foreach (ProtocolDiagnostic d in res.Diagnostics ?? [])
        {
            if (d.Start < 0 || d.Length < 0 || d.Start > long.MaxValue - d.Length)
            {
                return (default, GoErrors.Errorf("invalid content mapper diagnostic range [" + d.Start.ToString(CultureInfo.InvariantCulture) + ", " + unchecked(d.Start + d.Length).ToString(CultureInfo.InvariantCulture) + ")"));
            }
            var (start, startErr) = originalPositions.normalize(d.Start);
            if (startErr != null)
            {
                return (default, GoErrors.Errorf("invalid content mapper diagnostic start: " + startErr.Message, startErr));
            }
            var (end, endErr) = originalPositions.normalize(d.Start + d.Length);
            if (endErr != null)
            {
                return (default, GoErrors.Errorf("invalid content mapper diagnostic end: " + endErr.Message, endErr));
            }
            diagnostics ??= [];
            diagnostics.Add(Ast.AstUtil.NewExternalDiagnostic(
                null,
                CoreUtil.NewTextRange(start, end),
                diagnosticSource,
                Category.Error,
                d.Code,
                d.MessageText ?? ""));
        }
        result.Diagnostics = diagnostics?.ToArray();
        return (result, null);
    }

    internal static (MappedResult result, positionNormalizer originalPositions, Exception err) decodeMappedOutput(MappedOutput output, string originalText, string positionEncoding, string diagnosticSource)
    {
        string extension = output.Extension ?? "";
        if (!IsSupportedVirtualExtension(extension))
        {
            return (default, null, new InvalidVirtualExtensionError(extension));
        }
        var result = new MappedResult
        {
            Text = output.Text ?? "",
            VirtualExtension = extension,
        };
        var (virtualPositions, err) = positionNormalizer.newPositionNormalizer(result.Text, positionEncoding);
        if (err != null)
        {
            return (default, null, err);
        }
        var (originalPositions, originalErr) = positionNormalizer.newPositionNormalizer(originalText, positionEncoding);
        if (originalErr != null)
        {
            return (default, null, originalErr);
        }
        // A successful transform always carries a span map. Absent or empty mappings describe fully
        // synthesized output (no segment corresponds to the original), so decode to an empty map rather than
        // null, which would mean "not content-mapped".
        if (output.Mappings is { Length: > 0 })
        {
            var (mappings, unmarshalErr) = SpanMapUtil.FromTuples(output.Mappings);
            if (unmarshalErr != null)
            {
                return (default, null, unmarshalErr);
            }
            var (normalized, normalizeErr) = normalizeMappings(mappings, virtualPositions, originalPositions);
            if (normalizeErr != null)
            {
                return (default, null, normalizeErr);
            }
            result.Mappings = normalized;
        }
        else
        {
            result.Mappings = SpanMapUtil.New(null);
        }
        var (directives, directivesErr) = normalizeDiagnosticDirectives(output.DiagnosticDirectives, virtualPositions, originalPositions, diagnosticSource);
        if (directivesErr != null)
        {
            return (default, null, directivesErr);
        }
        result.DiagnosticDirectives = directives;
        return (result, originalPositions, null);
    }

    internal static (Ast.MappedDiagnosticDirective[] directives, Exception err) normalizeDiagnosticDirectives(DiagnosticDirectives diagnosticDirectives, positionNormalizer virtualPositions, positionNormalizer originalPositions, string diagnosticSource)
    {
        if (diagnosticDirectives == null)
        {
            return (null, null);
        }
        MappedDiagnosticDirective[] directives = diagnosticDirectives.Directives ?? [];
        UnusedExpectDirectiveDiagnostic[] unusedDiagnostics = diagnosticDirectives.UnusedExpectDirectiveDiagnostics ?? [];
        var result = new Ast.MappedDiagnosticDirective[directives.Length];
        for (int i = 0; i < directives.Length; i++)
        {
            MappedDiagnosticDirective directive = directives[i];
            int index = i;
            DiagnosticDirectiveError directiveError(DiagnosticDirectiveErrorKind kind) => new(kind, index, -1);
            var normalized = new Ast.MappedDiagnosticDirective { Source = diagnosticSource };
            switch (directive.Policy)
            {
                case DiagnosticDirectivePolicy.Ignore:
                    normalized.Policy = Ast.MappedDiagnosticDirectivePolicy.Ignore;
                    break;
                case DiagnosticDirectivePolicy.Expect:
                    long unusedDiagnosticIndex = 0;
                    if (directive.UnusedExpectDirectiveIndex is { } explicitIndex)
                    {
                        unusedDiagnosticIndex = explicitIndex;
                    }
                    else if (unusedDiagnostics.Length != 1)
                    {
                        return (null, directiveError(DiagnosticDirectiveErrorKind.ExpectMissingUnusedDiagnostic));
                    }
                    if (unusedDiagnosticIndex < 0 || unusedDiagnosticIndex >= unusedDiagnostics.Length)
                    {
                        return (null, directiveError(DiagnosticDirectiveErrorKind.InvalidUnusedDiagnosticIndex));
                    }
                    UnusedExpectDirectiveDiagnostic unusedDiagnostic = unusedDiagnostics[unusedDiagnosticIndex];
                    normalized.Policy = Ast.MappedDiagnosticDirectivePolicy.Expect;
                    normalized.UnusedCode = unusedDiagnostic.Code;
                    normalized.UnusedMessageText = unusedDiagnostic.MessageText ?? "";
                    break;
                default:
                    DiagnosticDirectiveError validationError = directiveError(DiagnosticDirectiveErrorKind.InvalidPolicy);
                    validationError.Policy = directive.Policy;
                    return (null, validationError);
            }
            if (directive.VirtualStart < 0 || directive.VirtualEnd < directive.VirtualStart)
            {
                return (null, directiveError(DiagnosticDirectiveErrorKind.InvalidRange));
            }
            var (virtualStart, startErr) = virtualPositions.normalize(directive.VirtualStart);
            if (startErr != null)
            {
                return (null, directiveError(DiagnosticDirectiveErrorKind.InvalidRange));
            }
            var (virtualEnd, endErr) = virtualPositions.normalize(directive.VirtualEnd);
            if (endErr != null)
            {
                return (null, directiveError(DiagnosticDirectiveErrorKind.InvalidRange));
            }
            normalized.VirtualRange = CoreUtil.NewTextRange(virtualStart, virtualEnd);
            bool validOriginalRange = directive.OriginalStart >= 0 && directive.OriginalLength >= 0 && directive.OriginalStart <= long.MaxValue - directive.OriginalLength;
            if (validOriginalRange)
            {
                var (originalStart, originalStartErr) = originalPositions.normalize(directive.OriginalStart);
                var (originalEnd, originalEndErr) = originalPositions.normalize(directive.OriginalStart + directive.OriginalLength);
                if (originalStartErr == null && originalEndErr == null)
                {
                    normalized.OriginalRange = CoreUtil.NewTextRange(originalStart, originalEnd);
                }
                else
                {
                    validOriginalRange = false;
                }
            }
            if (normalized.Policy == Ast.MappedDiagnosticDirectivePolicy.Expect && !validOriginalRange)
            {
                return (null, directiveError(DiagnosticDirectiveErrorKind.InvalidRange));
            }
            result[i] = normalized;
        }
        var sorted = new (Ast.MappedDiagnosticDirective directive, int index)[result.Length];
        for (int i = 0; i < result.Length; i++)
        {
            sorted[i] = (result[i], i);
        }
        GoSort.SortFunc<(Ast.MappedDiagnosticDirective directive, int index)>(sorted, static (a, b) => a.directive.VirtualRange.Pos.CompareTo(b.directive.VirtualRange.Pos));
        for (int i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].directive.VirtualRange.Pos < sorted[i - 1].directive.VirtualRange.End)
            {
                return (null, new DiagnosticDirectiveError(DiagnosticDirectiveErrorKind.Overlap, sorted[i].index, -1));
            }
        }
        return (result, null);
    }

    internal static (SpanMap mappings, Exception err) normalizeMappings(SpanMap mappings, positionNormalizer virtualPositions, positionNormalizer originalPositions)
    {
        Segment[] segments = mappings.Segments();
        for (int i = 0; i < segments.Length; i++)
        {
            ref Segment segment = ref segments[i];
            string index = i.ToString(CultureInfo.InvariantCulture);
            Exception err;
            (segment.VirtualStart, err) = virtualPositions.normalizeTextPos(segment.VirtualStart);
            if (err != null)
            {
                return (null, GoErrors.Errorf("invalid content mapper mapping " + index + " virtual start: " + err.Message, err));
            }
            (segment.VirtualEnd, err) = virtualPositions.normalizeTextPos(segment.VirtualEnd);
            if (err != null)
            {
                return (null, GoErrors.Errorf("invalid content mapper mapping " + index + " virtual end: " + err.Message, err));
            }
            (segment.OriginalStart, err) = originalPositions.normalizeTextPos(segment.OriginalStart);
            if (err != null)
            {
                return (null, GoErrors.Errorf("invalid content mapper mapping " + index + " original start: " + err.Message, err));
            }
            (segment.OriginalEnd, err) = originalPositions.normalizeTextPos(segment.OriginalEnd);
            if (err != null)
            {
                return (null, GoErrors.Errorf("invalid content mapper mapping " + index + " original end: " + err.Message, err));
            }
        }
        return (SpanMapUtil.New(segments), null);
    }
}
