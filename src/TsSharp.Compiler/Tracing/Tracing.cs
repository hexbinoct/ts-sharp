// Ported from TypeScript v7.1.2: tsc/internal/tracing/tracing.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Namespace TsSharp.EventTracing: the Tracing class would collide with a TsSharp.Tracing namespace. Go's nil-receiver
// methods (Instant, Push on a nil *Tracing) are called with ?. by the C# callers. time.Duration is nanoseconds.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.Scanning;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Decoder = TsSharp.Json.Decoder;
using Encoder = TsSharp.Json.Encoder;
using Token = TsSharp.Json.Token;

namespace TsSharp.EventTracing;

/// <summary>
/// Tracer is an interface for recording types during type checking. Each checker should have its own Tracer instance
/// to avoid sharing types between checkers.
/// </summary>
public interface Tracer
{
    /// <summary>RecordType records a type for later dumping.</summary>
    void RecordType(TracedType t);

    /// <summary>DumpTypes writes all recorded types to disk.</summary>
    Exception DumpTypes();
}

/// <summary>
/// TracedType is an interface that represents a type that can be traced. This allows the tracing package to work with
/// types from the checker package without creating a circular dependency.
/// </summary>
public interface TracedType
{
    uint Id();
    string[] FormatFlags();
    bool IsConditional();
    Symbol Symbol();
    Symbol AliasSymbol();
    TracedType[] AliasTypeArguments();

    // Type-specific data accessors
    string IntrinsicName();
    TracedType[] UnionTypes();
    TracedType[] IntersectionTypes();
    TracedType IndexType();
    TracedType IndexedAccessObjectType();
    TracedType IndexedAccessIndexType();
    TracedType ConditionalCheckType();
    TracedType ConditionalExtendsType();
    TracedType ConditionalTrueType();
    TracedType ConditionalFalseType();
    TracedType SubstitutionBaseType();
    TracedType SubstitutionConstraintType();
    TracedType ReferenceTarget();
    TracedType[] ReferenceTypeArguments();
    Node ReferenceNode();
    TracedType ReverseMappedSourceType();
    TracedType ReverseMappedMappedType();
    TracedType ReverseMappedConstraintType();
    TracedType EvolvingArrayElementType();
    TracedType EvolvingArrayFinalType();
    bool IsTuple();
    Node Pattern();
    object RecursionIdentity();

    /// <summary>Display is an optional string representation of the type</summary>
    string Display();
}

/// <summary>TraceRecord represents metadata about a single trace file</summary>
public struct TraceRecord : MarshalerTo
{
    public string ConfigFilePath; // json:"configFilePath,omitzero"
    public string TracePath; // json:"tracePath,omitzero"
    public string TypesPath; // json:"typesPath,omitzero"
    public int CheckerID; // json:"checkerId"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        if (!string.IsNullOrEmpty(ConfigFilePath))
        {
            enc.WriteToken(Token.String("configFilePath"));
            enc.WriteToken(Token.String(ConfigFilePath));
        }
        if (!string.IsNullOrEmpty(TracePath))
        {
            enc.WriteToken(Token.String("tracePath"));
            enc.WriteToken(Token.String(TracePath));
        }
        if (!string.IsNullOrEmpty(TypesPath))
        {
            enc.WriteToken(Token.String("typesPath"));
            enc.WriteToken(Token.String(TypesPath));
        }
        enc.WriteToken(Token.String("checkerId"));
        enc.WriteToken(Token.Int(CheckerID));
        enc.WriteToken(Token.EndObject);
    }
}

internal struct traceEvent : MarshalerTo, UnmarshalerFrom
{
    public int PID; // json:"pid"
    public int TID; // json:"tid"
    public string PH; // json:"ph"
    public string Cat; // json:"cat"
    public double TS; // json:"ts"
    public string Name; // json:"name,omitzero"
    public string S; // json:"s,omitzero" — scope, only set for instant events ("g" = global)
    public double? Dur; // json:"dur,omitzero"
    public Dictionary<string, object> Args; // json:"args,omitzero"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("pid"));
        enc.WriteToken(Token.Int(PID));
        enc.WriteToken(Token.String("tid"));
        enc.WriteToken(Token.Int(TID));
        enc.WriteToken(Token.String("ph"));
        enc.WriteToken(Token.String(PH ?? ""));
        enc.WriteToken(Token.String("cat"));
        enc.WriteToken(Token.String(Cat ?? ""));
        enc.WriteToken(Token.String("ts"));
        enc.WriteToken(Token.Float(TS));
        if (!string.IsNullOrEmpty(Name))
        {
            enc.WriteToken(Token.String("name"));
            enc.WriteToken(Token.String(Name));
        }
        if (!string.IsNullOrEmpty(S))
        {
            enc.WriteToken(Token.String("s"));
            enc.WriteToken(Token.String(S));
        }
        if (Dur is { } dur)
        {
            enc.WriteToken(Token.String("dur"));
            enc.WriteToken(Token.Float(dur));
        }
        if (Args != null)
        {
            enc.WriteToken(Token.String("args"));
            JsonUtil.MarshalValue(enc, Args);
        }
        enc.WriteToken(Token.EndObject);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        traceEvent e = this;
        JsonUtil.ReadObject(dec, "tracing.traceEvent", name =>
        {
            switch (name)
            {
                case "pid": e.PID = JsonUtil.ReadIntField(dec, e.PID); break;
                case "tid": e.TID = JsonUtil.ReadIntField(dec, e.TID); break;
                case "ph": e.PH = JsonUtil.ReadString(dec, e.PH ?? ""); break;
                case "cat": e.Cat = JsonUtil.ReadString(dec, e.Cat ?? ""); break;
                case "ts": e.TS = JsonUtil.ReadFloat64(dec, e.TS); break;
                case "name": e.Name = JsonUtil.ReadString(dec, e.Name ?? ""); break;
                case "s": e.S = JsonUtil.ReadString(dec, e.S ?? ""); break;
                case "dur":
                    if (dec.PeekKind() == JsonKind.Null)
                    {
                        dec.ReadToken();
                        e.Dur = null;
                    }
                    else
                    {
                        e.Dur = JsonUtil.ReadFloat64(dec, 0);
                    }
                    break;
                case "args":
                    Exception err = JsonUtil.UnmarshalDecode(dec, out object args);
                    if (err != null)
                    {
                        throw err;
                    }
                    e.Args = args as Dictionary<string, object>;
                    break;
                default: dec.SkipValue(); break;
            }
        });
        this = e;
    }
}

/// <summary>Phase represents a tracing phase (Go: <c>type Phase string</c>).</summary>
public readonly record struct Phase(string Value)
{
    public static readonly Phase Parse = new("parse");
    public static readonly Phase Program = new("program");
    public static readonly Phase Bind = new("bind");
    public static readonly Phase Check = new("check");
    public static readonly Phase CheckTypes = new("checkTypes");
    public static readonly Phase Emit = new("emit");
    public static readonly Phase Session = new("session");

    public override string ToString() => Value ?? "";
}

/// <summary>Tracing manages the overall tracing session including all checkers</summary>
public sealed class Tracing
{
    // sampleInterval matches TypeScript's 10ms sampling interval. Events with separateBeginAndEnd=false are only
    // recorded if their duration crosses a 10ms sampling boundary.
    private const long sampleInterval = 10 * 1_000_000; // nanoseconds

    private const string traceFileName = "trace.json";

    private const int mainThreadID = 1;
    private const int firstSyntheticThreadID = 2;
    private const int firstFileThreadID = 1_000_000;
    private const int fileThreadIDHashRange = 1_000_000_000;

    private static readonly string[] traceThreadArgKeys = ["path", "fileName", "containingFileName", "jsFilePath", "declarationFilePath"];

    // flushThreshold is the size at which buffered trace content is flushed to disk via AppendFile. Keeps peak memory
    // bounded for long-running compilations while avoiding a syscall per event.
    private const int flushThreshold = 256 * 1024;

    internal IFS fs;
    internal RootedDirectoryPath traceDir;
    internal RootedFilePath tracePath;
    internal string configFilePath;
    internal List<TraceRecord> legend;
    internal List<typeTracer> tracers;
    internal readonly StringBuilder traceContent = new();
    private int traceStarted; // atomic.Bool
    internal Dictionary<traceThreadKey, int> threadIDs;
    internal Dictionary<int, traceThreadKey> threadKeys;
    internal double metadataTS;
    internal bool deterministic; // when true, use monotonic counter instead of real time
    internal ulong timestampCounter; // only used in deterministic mode
    internal long startTime; // Stopwatch timestamp
    internal readonly Lock mu = new();
    // flushErr holds the first error encountered while appending the trace buffer to disk. Once set, subsequent
    // flushes become no-ops and the error is surfaced from StopTracing so that transient I/O failures (disk full,
    // permission denied, etc.) don't crash the compiler.
    internal Exception flushErr;

    private bool started
    {
        get => Volatile.Read(ref traceStarted) != 0;
        set => Volatile.Write(ref traceStarted, value ? 1 : 0);
    }

    private static long now() => System.Diagnostics.Stopwatch.GetTimestamp();

    private static long nanosBetween(long start, long end) =>
        (long)((end - start) * (1_000_000_000.0 / System.Diagnostics.Stopwatch.Frequency));

    /// <summary>
    /// StartTracing creates a new tracing session. When deterministic is true, timestamps use a monotonic counter instead
    /// of real wall-clock time, producing stable output for test baselines.
    /// </summary>
    public static (Tracing tracing, Exception err) StartTracing(IFS fs, RootedDirectoryPath traceDir, string configFilePath, bool deterministic)
    {
        var tr = new Tracing
        {
            fs = fs,
            traceDir = traceDir,
            tracePath = traceDir.ResolveFile(traceFileName),
            configFilePath = configFilePath,
            legend = [],
            tracers = [],
            threadIDs = new Dictionary<traceThreadKey, int>(),
            threadKeys = new Dictionary<int, traceThreadKey>(),
            deterministic = deterministic,
            startTime = now(),
        };
        tr.started = true;

        // Write the trace file header with metadata events
        tr.traceContent.Append("[\n");

        // Write metadata events (matching TypeScript's format)
        double metaTs = tr.timestamp();
        tr.metadataTS = metaTs;
        tr.writeEvent(new traceEvent { PID = 1, TID = mainThreadID, PH = "M", Cat = "__metadata", TS = metaTs, Name = "process_name", Args = new Dictionary<string, object> { ["name"] = "tsc" } });
        tr.traceContent.Append(",\n");
        tr.writeEvent(new traceEvent { PID = 1, TID = mainThreadID, PH = "M", Cat = "__metadata", TS = metaTs, Name = "thread_name", Args = new Dictionary<string, object> { ["name"] = "Main" } });
        tr.traceContent.Append(",\n");
        tr.writeEvent(new traceEvent { PID = 1, TID = mainThreadID, PH = "M", Cat = "disabled-by-default-devtools.timeline", TS = metaTs, Name = "TracingStartedInBrowser" });

        // Truncate any existing trace file with the header so subsequent AppendFile calls extend a clean file.
        Exception err = tr.fs.WriteFile(tr.tracePath, tr.traceContent.ToString());
        if (err != null)
        {
            return (null, GoErrors.Errorf("failed to write trace file header: " + err.Message, err));
        }
        tr.traceContent.Clear();

        return (tr, null);
    }

    /// <summary>
    /// timestamp returns the current timestamp in microseconds. In deterministic mode it returns a monotonically
    /// increasing counter; otherwise it returns the real elapsed wall-clock time since tracing started, matching
    /// TypeScript's 1000 * timestamp() (microseconds).
    /// </summary>
    internal double timestamp()
    {
        if (deterministic)
        {
            timestampCounter++;
            return timestampCounter;
        }
        return nanosBetween(startTime, now()) / 1000.0;
    }

    internal static void writeEventTo(StringBuilder buf, traceEvent @event)
    {
        Exception err = JsonUtil.MarshalWrite(buf, @event, JsonUtil.Deterministic(true));
        if (err != null)
        {
            throw new InvalidOperationException("failed to marshal trace event: " + err.Message);
        }
    }

    internal void writeEvent(traceEvent @event) => writeEventTo(traceContent, @event);

    /// <summary>
    /// maybeFlushLocked appends the buffered trace content to disk if it has grown past the flush threshold. Caller must
    /// hold tr.mu. If a previous flush failed, or this flush fails, the error is recorded in tr.flushErr and subsequent
    /// writes become no-ops; the error is surfaced from StopTracing.
    /// </summary>
    internal void maybeFlushLocked()
    {
        if (flushErr != null)
        {
            traceContent.Clear();
            return;
        }
        if (traceContent.Length < flushThreshold)
        {
            return;
        }
        Exception err = fs.AppendFile(tracePath, traceContent.ToString());
        if (err != null)
        {
            flushErr = GoErrors.Errorf("failed to flush trace file: " + err.Message, err);
        }
        traceContent.Clear();
    }

    /// <summary>Instant records an instant event in the trace. Safe to call on a null receiver via ?.</summary>
    public void Instant(Phase phase, string name, Dictionary<string, object> args)
    {
        if (!started)
        {
            return;
        }

        lock (mu)
        {
            // Re-check under the lock: StopTracing may have run between the load above and acquiring the lock. Once
            // stopped, further writes would land in a buffer that has already been flushed and the closing "]" written.
            if (!started)
            {
                return;
            }

            double ts = timestamp();
            int tid = threadIDLocked(args);
            traceContent.Append(",\n");
            writeEvent(new traceEvent { PID = 1, TID = tid, PH = "I", Cat = phase.Value, TS = ts, Name = name, S = "g", Args = args });
            maybeFlushLocked();
        }
    }

    private static readonly Action s_noop = static () => { };

    /// <summary>
    /// Push starts a trace event block on the shared trace buffer. Safe to call from multiple threads.
    ///
    /// When separateBeginAndEnd is true, a "B" (begin) event is written immediately and the returned function writes a
    /// matching "E" (end) event. This is used for events that must always appear in the trace (e.g. checkSourceFile,
    /// createProgram, emit).
    ///
    /// When separateBeginAndEnd is false (the default in TypeScript), the event is only recorded if its duration crosses
    /// a 10ms sampling boundary, matching TypeScript's behavior of sampling short-lived events to avoid trace bloat.
    ///
    /// Returns a function that should be called (typically in a finally) to end the event. Each returned function is
    /// self-contained and does not depend on a shared stack, making it safe for concurrent use.
    /// </summary>
    public Action Push(Phase phase, string name, Dictionary<string, object> args, bool separateBeginAndEnd)
    {
        if (!started)
        {
            return s_noop;
        }

        if (separateBeginAndEnd)
        {
            int tid;
            lock (mu)
            {
                if (!started)
                {
                    return s_noop;
                }
                double ts = timestamp();
                tid = threadIDLocked(args);
                traceContent.Append(",\n");
                writeEvent(new traceEvent { PID = 1, TID = tid, PH = "B", Cat = phase.Value, TS = ts, Name = name, Args = args });
                maybeFlushLocked();
            }

            return () =>
            {
                lock (mu)
                {
                    if (!started)
                    {
                        return;
                    }
                    double endTs = timestamp();
                    traceContent.Append(",\n");
                    writeEvent(new traceEvent { PID = 1, TID = tid, PH = "E", Cat = phase.Value, TS = endTs, Name = name, Args = args });
                    maybeFlushLocked();
                }
            };
        }

        // Sampled event: only record if duration crosses a sampling boundary. In deterministic mode, sampled events are
        // skipped entirely to avoid flaky baselines, so avoid the cost of cloning args / capturing the start time.
        if (deterministic)
        {
            return s_noop;
        }
        long startTimestamp = now();
        Dictionary<string, object> clonedArgs = args == null ? null : new Dictionary<string, object>(args);
        return () =>
        {
            double dur = nanosBetween(startTimestamp, now()) / 1000.0;
            double startMicros = nanosBetween(startTime, startTimestamp) / 1000.0;
            double intervalMicros = sampleInterval / 1000.0;
            if (intervalMicros - startMicros % intervalMicros > dur)
            {
                return;
            }
            lock (mu)
            {
                if (!started)
                {
                    return;
                }
                int tid = threadIDLocked(clonedArgs);
                traceContent.Append(",\n");
                writeEvent(new traceEvent { PID = 1, TID = tid, PH = "X", Cat = phase.Value, TS = startMicros, Name = name, Dur = dur, Args = clonedArgs });
                maybeFlushLocked();
            }
        };
    }

    internal int threadIDLocked(Dictionary<string, object> args)
    {
        var (key, ok) = traceThreadKey.fromArgs(args);
        if (!ok)
        {
            return mainThreadID;
        }

        if (threadIDs.TryGetValue(key, out int existing))
        {
            return existing;
        }

        int tid = key.defaultThreadID();
        while (true)
        {
            if (!threadKeys.TryGetValue(tid, out traceThreadKey existingKey) || existingKey == key)
            {
                break;
            }
            tid++;
        }
        threadIDs[key] = tid;
        threadKeys[tid] = key;
        writeThreadNameEventLocked(tid, key.displayName());
        return tid;
    }

    internal void writeThreadNameEventLocked(int tid, string name)
    {
        traceContent.Append(",\n");
        writeEvent(new traceEvent { PID = 1, TID = tid, PH = "M", Cat = "__metadata", TS = metadataTS, Name = "thread_name", Args = new Dictionary<string, object> { ["name"] = name } });
    }

    internal const string traceThreadKindChecker = "checker";
    internal const string traceThreadKindFile = "file";

    internal readonly record struct traceThreadKey(string kind, string text, int index, bool hasIndex)
    {
        internal static (traceThreadKey key, bool ok) fromArgs(Dictionary<string, object> args)
        {
            if (args == null || args.Count == 0)
            {
                return (default, false);
            }

            if (args.TryGetValue("checkerId", out object checker) && checker is int checkerID)
            {
                return (new traceThreadKey(traceThreadKindChecker, "", checkerID, true), true);
            }

            foreach (string key in traceThreadArgKeys)
            {
                string path = "";
                args.TryGetValue(key, out object value);
                switch (value)
                {
                    case string s:
                        path = s;
                        break;
                    case RootedFilePath p:
                        path = p.AsString();
                        break;
                }
                if (path != "")
                {
                    return (new traceThreadKey(traceThreadKindFile, path, 0, false), true);
                }
            }

            return (default, false);
        }

        internal int defaultThreadID()
        {
            if (kind == traceThreadKindChecker && hasIndex && index >= 0)
            {
                return firstSyntheticThreadID + index;
            }
            return stableTraceThreadID(this);
        }

        internal string displayName()
        {
            if (hasIndex)
            {
                return kind + ":" + index.ToString(CultureInfo.InvariantCulture);
            }
            return kind + ":" + text;
        }
    }

    internal static int stableTraceThreadID(traceThreadKey key)
    {
        // Go: an xxh3 hasher over kind, ":", and the index or text; Sum64 equals xxh3.Hash of the concatenation.
        string data = key.kind + ":" + (key.hasIndex ? key.index.ToString(CultureInfo.InvariantCulture) : key.text);
        ulong hash = Xxh3.Hash64(Encoding.UTF8.GetBytes(data));
        return firstFileThreadID + (int)(hash % fileThreadIDHashRange);
    }

    /// <summary>
    /// NewTypeTracer creates a new tracer for a specific checker. The checkerIndex is used to create unique filenames for
    /// each checker's output.
    /// </summary>
    public Tracer NewTypeTracer(int checkerIndex)
    {
        lock (mu)
        {
            RootedFilePath typesPath = traceDir.ResolveFile("types_" + checkerIndex.ToString(CultureInfo.InvariantCulture) + ".json");
            var tracer = new typeTracer
            {
                fs = fs,
                checkerIndex = checkerIndex,
                typesPath = typesPath,
                types = [],
            };
            tracers.Add(tracer);
            legend.Add(new TraceRecord
            {
                ConfigFilePath = configFilePath,
                TracePath = tracePath.AsString(),
                TypesPath = typesPath.AsString(),
                CheckerID = checkerIndex,
            });
            return tracer;
        }
    }

    /// <summary>StopTracing finalizes the tracing session and writes all output files</summary>
    public Exception StopTracing()
    {
        // Dump types from all tracers BEFORE acquiring the lock, because DumpTypes → buildTypeDescriptor → Display() →
        // TypeToString can re-enter the checker which calls Push/Pop (which need tr.mu).
        foreach (typeTracer tracer in tracers)
        {
            Exception err = tracer.DumpTypes();
            if (err != null)
            {
                return GoErrors.Errorf("failed to dump types for checker " + tracer.checkerIndex.ToString(CultureInfo.InvariantCulture) + ": " + err.Message, err);
            }
        }

        lock (mu)
        {
            // Close the trace file(s)
            if (started)
            {
                // Surface any buffered flush failure before attempting the final write.
                if (flushErr != null)
                {
                    traceContent.Clear();
                    started = false;
                    return flushErr;
                }
                // Flush any remaining buffered content and close the JSON array.
                Exception err = fs.AppendFile(tracePath, traceContent.ToString() + "\n]\n");
                if (err != null)
                {
                    return GoErrors.Errorf("failed to write trace file: " + err.Message, err);
                }
                traceContent.Clear();
                started = false;
            }

            // Sort legend entries by typesPath for deterministic output
            TraceRecord[] sorted = legend.ToArray();
            GoSort.SortFunc<TraceRecord>(sorted, static (a, b) => StringUtil.CompareCodePoints(a.TypesPath ?? "", b.TypesPath ?? ""));
            legend = [.. sorted];

            // Write the legend file
            RootedFilePath legendPath = traceDir.ResolveFile("legend.json");
            var (legendData, marshalErr) = JsonUtil.MarshalIndent(sorted, "", "  ");
            if (marshalErr != null)
            {
                return GoErrors.Errorf("failed to marshal legend file: " + marshalErr.Message, marshalErr);
            }
            Exception writeErr = fs.WriteFile(legendPath, legendData);
            if (writeErr != null)
            {
                return GoErrors.Errorf("failed to write legend file: " + writeErr.Message, writeErr);
            }

            return null;
        }
    }
}

/// <summary>typeTracer is the per-checker tracer implementation</summary>
internal sealed class typeTracer : Tracer
{
    internal IFS fs;
    internal int checkerIndex;
    internal RootedFilePath typesPath;
    internal List<TracedType> types;
    private readonly Lock mu = new();

    public void RecordType(TracedType typ)
    {
        lock (mu)
        {
            types.Add(typ);
        }
    }

    public Exception DumpTypes()
    {
        // Copy the types slice under lock, then release so Display() calls during buildTypeDescriptor don't deadlock when
        // they create new types
        TracedType[] copy;
        lock (mu)
        {
            copy = types.ToArray();
        }

        if (copy.Length == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        // Write opening bracket (no newline so type ID matches line number)
        sb.Append('[');

        var recursionIdentityMap = new Dictionary<object, int>();

        for (int i = 0; i < copy.Length; i++)
        {
            TracedType typ = copy[i];
            TypeDescriptor descriptor = buildTypeDescriptor(typ, recursionIdentityMap);

            Exception err = JsonUtil.MarshalWrite(sb, descriptor);
            if (err != null)
            {
                return GoErrors.Errorf("failed to marshal type " + typ.Id().ToString(CultureInfo.InvariantCulture) + ": " + err.Message, err);
            }

            if (i < copy.Length - 1)
            {
                sb.Append(",\n");
            }
        }

        sb.Append("]\n");

        return fs.WriteFile(typesPath, sb.ToString());
    }

    internal TypeDescriptor buildTypeDescriptor(TracedType typ, Dictionary<object, int> recursionIdentityMap)
    {
        Symbol symbol = typ.Symbol();
        Symbol aliasSymbol = typ.AliasSymbol();

        var desc = new TypeDescriptor
        {
            ID = typ.Id(),
            Flags = typ.FormatFlags(),
        };

        // Assign a unique integer token per recursion identity, matching TypeScript's behavior. This lets trace analysis
        // tools detect which types share the same recursion identity.
        object identity = typ.RecursionIdentity();
        if (identity != null)
        {
            if (!recursionIdentityMap.TryGetValue(identity, out int token))
            {
                token = recursionIdentityMap.Count;
                recursionIdentityMap[identity] = token;
            }
            desc.RecursionID = token;
        }

        // Intrinsic name
        string intrinsicName = typ.IntrinsicName();
        if (!string.IsNullOrEmpty(intrinsicName))
        {
            desc.IntrinsicName = intrinsicName;
        }

        // Symbol name - escape the internal symbol name prefix for valid JSON
        if (aliasSymbol != null)
        {
            desc.SymbolName = AstUtil.EscapeAllInternalSymbolNames(aliasSymbol.Name());
        }
        else if (symbol != null)
        {
            desc.SymbolName = AstUtil.EscapeAllInternalSymbolNames(symbol.Name());
        }

        // Tuple flag
        if (typ.IsTuple())
        {
            desc.IsTuple = true;
        }

        // Union types
        TracedType[] unionTypes = typ.UnionTypes();
        if (unionTypes is { Length: > 0 })
        {
            desc.UnionTypes = mapTypeIds(unionTypes);
        }

        // Intersection types
        TracedType[] intersectionTypes = typ.IntersectionTypes();
        if (intersectionTypes is { Length: > 0 })
        {
            desc.IntersectionTypes = mapTypeIds(intersectionTypes);
        }

        // Alias type arguments
        TracedType[] aliasTypeArguments = typ.AliasTypeArguments();
        if (aliasTypeArguments is { Length: > 0 })
        {
            desc.AliasTypeArguments = mapTypeIds(aliasTypeArguments);
        }

        // Index type (keyof)
        if (typ.IndexType() is { } indexType)
        {
            desc.KeyofType = indexType.Id();
        }

        // Indexed access type
        if (typ.IndexedAccessObjectType() is { } objType)
        {
            desc.IndexedAccessObjectType = objType.Id();
        }
        if (typ.IndexedAccessIndexType() is { } idxType)
        {
            desc.IndexedAccessIndexType = idxType.Id();
        }

        // Conditional type
        if (typ.IsConditional())
        {
            if (typ.ConditionalCheckType() is { } checkType)
            {
                desc.ConditionalCheckType = checkType.Id();
            }
            if (typ.ConditionalExtendsType() is { } extendsType)
            {
                desc.ConditionalExtendsType = extendsType.Id();
            }
            desc.ConditionalTrueType = typ.ConditionalTrueType() is { } trueType ? (int)trueType.Id() : -1;
            desc.ConditionalFalseType = typ.ConditionalFalseType() is { } falseType ? (int)falseType.Id() : -1;
        }

        // Substitution type
        if (typ.SubstitutionBaseType() is { } baseType)
        {
            desc.SubstitutionBaseType = baseType.Id();
        }
        if (typ.SubstitutionConstraintType() is { } constraint)
        {
            desc.ConstraintType = constraint.Id();
        }

        // Reference type
        if (typ.ReferenceTarget() is { } target)
        {
            desc.InstantiatedType = target.Id();
        }
        TracedType[] typeArguments = typ.ReferenceTypeArguments();
        if (typeArguments is { Length: > 0 })
        {
            desc.TypeArguments = mapTypeIds(typeArguments);
        }
        if (typ.ReferenceNode() is { } node)
        {
            desc.ReferenceLocation = getLocation(node);
        }

        // Reverse mapped type
        if (typ.ReverseMappedSourceType() is { } sourceType)
        {
            desc.ReverseMappedSourceType = sourceType.Id();
        }
        if (typ.ReverseMappedMappedType() is { } mappedType)
        {
            desc.ReverseMappedMappedType = mappedType.Id();
        }
        if (typ.ReverseMappedConstraintType() is { } constraintType)
        {
            desc.ReverseMappedConstraintType = constraintType.Id();
        }

        // Evolving array type
        if (typ.EvolvingArrayElementType() is { } elemType)
        {
            desc.EvolvingArrayElementType = elemType.Id();
        }
        if (typ.EvolvingArrayFinalType() is { } finalType)
        {
            desc.EvolvingArrayFinalType = finalType.Id();
        }

        // Pattern (destructuring)
        if (typ.Pattern() is { } pattern)
        {
            desc.DestructuringPattern = getLocation(pattern);
        }

        // First declaration - prefer aliasSymbol, matching TypeScript's `aliasSymbol ?? symbol`
        Symbol firstDeclSymbol = aliasSymbol ?? symbol;
        if (firstDeclSymbol != null && firstDeclSymbol.Declarations() is { Length: > 0 } declarations)
        {
            desc.FirstDeclaration = getLocation(declarations[0]);
        }

        // Display text
        string display = typ.Display();
        if (!string.IsNullOrEmpty(display))
        {
            desc.Display = display;
        }

        return desc;
    }

    internal static uint[] mapTypeIds(TracedType[] types)
    {
        if (types == null || types.Length == 0)
        {
            return null;
        }
        var ids = new uint[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            if (types[i] != null)
            {
                ids[i] = types[i].Id();
            }
        }
        return ids;
    }

    internal static Location getLocation(Node node)
    {
        if (node == null)
        {
            return null;
        }
        SourceFile file = AstUtil.GetSourceFileOfNode(node);
        if (file == null)
        {
            return null;
        }

        int startPos = ScannerUtil.GetTokenPosOfNode(node, file, false);
        var (startLine, startChar) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(file, startPos);
        var (endLine, endChar) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(file, node.End());

        return new Location
        {
            Path = TsPathUtil.CaseInsensitive.PathKey(file.FileName().AsPath()).AsString(),
            Start = new LineAndChar { Line = startLine + 1, Character = startChar + 1 },
            End = new LineAndChar { Line = endLine + 1, Character = endChar + 1 },
        };
    }
}

/// <summary>TypeDescriptor represents a type in the output JSON</summary>
public sealed class TypeDescriptor : MarshalerTo
{
    public uint ID; // json:"id"
    public string IntrinsicName; // json:"intrinsicName,omitzero"
    public string SymbolName; // json:"symbolName,omitzero"
    public int? RecursionID; // json:"recursionId,omitzero"
    public bool IsTuple; // json:"isTuple,omitzero"
    public uint[] UnionTypes; // json:"unionTypes,omitzero"
    public uint[] IntersectionTypes; // json:"intersectionTypes,omitzero"
    public uint[] AliasTypeArguments; // json:"aliasTypeArguments,omitzero"
    public uint? KeyofType; // json:"keyofType,omitzero"
    public uint? IndexedAccessObjectType; // json:"indexedAccessObjectType,omitzero"
    public uint? IndexedAccessIndexType; // json:"indexedAccessIndexType,omitzero"
    public uint? ConditionalCheckType; // json:"conditionalCheckType,omitzero"
    public uint? ConditionalExtendsType; // json:"conditionalExtendsType,omitzero"
    // ConditionalTrueType and ConditionalFalseType are int? (not uint?) because unresolved conditional branches are
    // serialized as -1, matching TypeScript's behavior.
    public int? ConditionalTrueType; // json:"conditionalTrueType,omitzero"
    public int? ConditionalFalseType; // json:"conditionalFalseType,omitzero"
    public uint? SubstitutionBaseType; // json:"substitutionBaseType,omitzero"
    public uint? ConstraintType; // json:"constraintType,omitzero"
    public uint? InstantiatedType; // json:"instantiatedType,omitzero"
    public uint[] TypeArguments; // json:"typeArguments,omitzero"
    public Location ReferenceLocation; // json:"referenceLocation,omitzero"
    public uint? ReverseMappedSourceType; // json:"reverseMappedSourceType,omitzero"
    public uint? ReverseMappedMappedType; // json:"reverseMappedMappedType,omitzero"
    public uint? ReverseMappedConstraintType; // json:"reverseMappedConstraintType,omitzero"
    public uint? EvolvingArrayElementType; // json:"evolvingArrayElementType,omitzero"
    public uint? EvolvingArrayFinalType; // json:"evolvingArrayFinalType,omitzero"
    public Location DestructuringPattern; // json:"destructuringPattern,omitzero"
    public Location FirstDeclaration; // json:"firstDeclaration,omitzero"
    public string[] Flags; // json:"flags"
    public string Display; // json:"display,omitzero"

    private static void writeIds(Encoder enc, string name, uint[] ids)
    {
        if (ids == null)
        {
            return;
        }
        enc.WriteToken(Token.String(name));
        enc.WriteToken(Token.BeginArray);
        foreach (uint id in ids)
        {
            enc.WriteToken(Token.Uint(id));
        }
        enc.WriteToken(Token.EndArray);
    }

    private static void writeId(Encoder enc, string name, uint? id)
    {
        if (id is { } value)
        {
            enc.WriteToken(Token.String(name));
            enc.WriteToken(Token.Uint(value));
        }
    }

    private static void writeInt(Encoder enc, string name, int? value)
    {
        if (value is { } v)
        {
            enc.WriteToken(Token.String(name));
            enc.WriteToken(Token.Int(v));
        }
    }

    private static void writeLocation(Encoder enc, string name, Location location)
    {
        if (location != null)
        {
            enc.WriteToken(Token.String(name));
            location.MarshalJSONTo(enc);
        }
    }

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("id"));
        enc.WriteToken(Token.Uint(ID));
        if (!string.IsNullOrEmpty(IntrinsicName))
        {
            enc.WriteToken(Token.String("intrinsicName"));
            enc.WriteToken(Token.String(IntrinsicName));
        }
        if (!string.IsNullOrEmpty(SymbolName))
        {
            enc.WriteToken(Token.String("symbolName"));
            enc.WriteToken(Token.String(SymbolName));
        }
        writeInt(enc, "recursionId", RecursionID);
        if (IsTuple)
        {
            enc.WriteToken(Token.String("isTuple"));
            enc.WriteToken(Token.True);
        }
        writeIds(enc, "unionTypes", UnionTypes);
        writeIds(enc, "intersectionTypes", IntersectionTypes);
        writeIds(enc, "aliasTypeArguments", AliasTypeArguments);
        writeId(enc, "keyofType", KeyofType);
        writeId(enc, "indexedAccessObjectType", IndexedAccessObjectType);
        writeId(enc, "indexedAccessIndexType", IndexedAccessIndexType);
        writeId(enc, "conditionalCheckType", ConditionalCheckType);
        writeId(enc, "conditionalExtendsType", ConditionalExtendsType);
        writeInt(enc, "conditionalTrueType", ConditionalTrueType);
        writeInt(enc, "conditionalFalseType", ConditionalFalseType);
        writeId(enc, "substitutionBaseType", SubstitutionBaseType);
        writeId(enc, "constraintType", ConstraintType);
        writeId(enc, "instantiatedType", InstantiatedType);
        writeIds(enc, "typeArguments", TypeArguments);
        writeLocation(enc, "referenceLocation", ReferenceLocation);
        writeId(enc, "reverseMappedSourceType", ReverseMappedSourceType);
        writeId(enc, "reverseMappedMappedType", ReverseMappedMappedType);
        writeId(enc, "reverseMappedConstraintType", ReverseMappedConstraintType);
        writeId(enc, "evolvingArrayElementType", EvolvingArrayElementType);
        writeId(enc, "evolvingArrayFinalType", EvolvingArrayFinalType);
        writeLocation(enc, "destructuringPattern", DestructuringPattern);
        writeLocation(enc, "firstDeclaration", FirstDeclaration);
        enc.WriteToken(Token.String("flags"));
        enc.WriteToken(Token.BeginArray);
        foreach (string flag in Flags ?? [])
        {
            enc.WriteToken(Token.String(flag));
        }
        enc.WriteToken(Token.EndArray);
        if (!string.IsNullOrEmpty(Display))
        {
            enc.WriteToken(Token.String("display"));
            enc.WriteToken(Token.String(Display));
        }
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>Location represents a source code location</summary>
public sealed class Location : MarshalerTo
{
    public string Path; // json:"path"
    public LineAndChar Start; // json:"start,omitzero"
    public LineAndChar End; // json:"end,omitzero"

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("path"));
        enc.WriteToken(Token.String(Path ?? ""));
        if (Start != null)
        {
            enc.WriteToken(Token.String("start"));
            Start.MarshalJSONTo(enc);
        }
        if (End != null)
        {
            enc.WriteToken(Token.String("end"));
            End.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>LineAndChar represents a line and character position (1-indexed)</summary>
public sealed class LineAndChar : MarshalerTo
{
    public int Line; // json:"line"
    public int Character; // json:"character"

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("line"));
        enc.WriteToken(Token.Int(Line));
        enc.WriteToken(Token.String("character"));
        enc.WriteToken(Token.Int(Character));
        enc.WriteToken(Token.EndObject);
    }
}
