// Ported from TypeScript v7.1.2: tsc/internal/core/binarysearch.go, stack.go, version.go, pattern.go,
//   nodemodules.go, context.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Threading;

namespace TsSharp.Core;

public static partial class CoreUtil
{
    // ---- binarysearch.go ---------------------------------------------------------------------------------------

    /// <summary>
    /// Works like <c>slices.BinarySearchFunc</c>, but avoids extra invocations of the comparison function by assuming
    /// that only one element could match. The comparison function receives the index of the element being compared.
    /// </summary>
    public static (int index, bool found) BinarySearchUniqueFunc<E>(ReadOnlySpan<E> x, Func<int, E, int> cmp)
    {
        int n = x.Length;
        if (n == 0)
        {
            return (0, false);
        }
        int low = 0, high = n - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            int value = cmp(middle, x[middle]);
            if (value < 0)
            {
                low = middle + 1;
            }
            else if (value > 0)
            {
                high = middle - 1;
            }
            else
            {
                return (middle, true);
            }
        }
        return (low, false);
    }

    // ---- version.go --------------------------------------------------------------------------------------------

    private const string version = "7.1.2";

    private static readonly string versionMajorMinor = ComputeVersionMajorMinor();

    private static string ComputeVersionMajorMinor()
    {
        bool seenMajor = false;
        int i = -1;
        for (int k = 0; k < version.Length; k++)
        {
            if (version[k] == '.')
            {
                if (seenMajor)
                {
                    i = k;
                    break;
                }
                seenMajor = true;
            }
        }
        if (i == -1)
        {
            throw new InvalidOperationException("invalid version string: " + version);
        }
        return version[..i];
    }

    /// <summary>The TypeScript version this compiler is equivalent to.</summary>
    public static string Version() => version;

    public static string VersionMajorMinor() => versionMajorMinor;

    // ---- pattern.go --------------------------------------------------------------------------------------------

    public static Pattern TryParsePattern(string pattern)
    {
        int starIndex = pattern.IndexOf('*');
        if (starIndex == -1 || !pattern.AsSpan(starIndex + 1).Contains('*'))
        {
            return new Pattern { Text = pattern, StarIndex = starIndex };
        }
        return default;
    }

    public static T? FindBestPatternMatch<T>(ReadOnlySpan<T> values, Func<T, Pattern> getPattern, string candidate)
    {
        T? bestPattern = default;
        int longestMatchPrefixLength = -1;
        foreach (T value in values)
        {
            Pattern pattern = getPattern(value);
            if ((pattern.StarIndex == -1 || pattern.StarIndex > longestMatchPrefixLength) && pattern.Matches(candidate))
            {
                bestPattern = value;
                longestMatchPrefixLength = pattern.StarIndex;
            }
        }
        return bestPattern;
    }

    // ---- nodemodules.go ----------------------------------------------------------------------------------------

    /// <summary><c>require('module').builtinModules.filter(x =&gt; !x.match(/^(?:_|node:)/))</c></summary>
    public static readonly FrozenSet<string> UnprefixedNodeCoreModules = FrozenSet.Create(StringComparer.Ordinal,
    [
        "assert", "assert/strict", "async_hooks", "buffer", "child_process", "cluster", "console", "constants",
        "crypto", "dgram", "diagnostics_channel", "dns", "dns/promises", "domain", "events", "fs", "fs/promises",
        "http", "http2", "https", "inspector", "inspector/promises", "module", "net", "os", "path", "path/posix",
        "path/win32", "perf_hooks", "process", "punycode", "querystring", "readline", "readline/promises", "repl",
        "stream", "stream/consumers", "stream/promises", "stream/web", "string_decoder", "sys", "timers",
        "timers/promises", "tls", "trace_events", "tty", "url", "util", "util/types", "v8", "vm", "wasi",
        "worker_threads", "zlib",
    ]);

    /// <summary><c>require('module').builtinModules.filter(x =&gt; x.startsWith('node:'))</c></summary>
    public static readonly FrozenSet<string> ExclusivelyPrefixedNodeCoreModules = FrozenSet.Create(StringComparer.Ordinal,
    [
        "node:quic", "node:sea", "node:sqlite", "node:test", "node:test/reporters",
    ]);

    private static FrozenSet<string>? s_nodeCoreModules;

    /// <summary>Go: <c>NodeCoreModules()</c> (sync.OnceValue) — unprefixed, <c>node:</c>-prefixed, and exclusively prefixed names.</summary>
    public static FrozenSet<string> NodeCoreModules()
    {
        return LazyInitializer.EnsureInitialized(ref s_nodeCoreModules, static () =>
        {
            var nodeCoreModules = new HashSet<string>(UnprefixedNodeCoreModules.Count * 2 + ExclusivelyPrefixedNodeCoreModules.Count, StringComparer.Ordinal);
            foreach (string unprefixed in UnprefixedNodeCoreModules)
            {
                nodeCoreModules.Add(unprefixed);
                nodeCoreModules.Add("node:" + unprefixed);
            }
            nodeCoreModules.UnionWith(ExclusivelyPrefixedNodeCoreModules);
            return nodeCoreModules.ToFrozenSet(StringComparer.Ordinal);
        });
    }

    public static string NonRelativeModuleNameForTypingCache(string moduleName)
    {
        if (NodeCoreModules().Contains(moduleName))
        {
            return "node";
        }
        return moduleName;
    }

    // ---- context.go --------------------------------------------------------------------------------------------

    private static readonly object requestIDKey = new();
    private static readonly object checkerLifetimeKey = new();

    public static Context WithRequestID(Context ctx, string id) => Context.WithValue(ctx, requestIDKey, id);

    public static string GetRequestID(Context ctx) => ctx.Value(requestIDKey) is string id ? id : "";

    public static Context WithCheckerLifetime(Context ctx, CheckerLifetime lifetime) => Context.WithValue(ctx, checkerLifetimeKey, lifetime);

    public static CheckerLifetime GetCheckerLifetime(Context ctx) =>
        ctx.Value(checkerLifetimeKey) is CheckerLifetime lifetime ? lifetime : CheckerLifetime.Temporary;
}

/// <summary>Go: <c>core.Pattern</c> — a pattern with at most one <c>*</c> wildcard.</summary>
public struct Pattern
{
    public string Text;

    /// <summary>-1 for an exact match.</summary>
    public int StarIndex;

    public readonly bool IsValid() => StarIndex == -1 || StarIndex < (Text?.Length ?? 0);

    public readonly bool Matches(string candidate)
    {
        string text = Text ?? "";
        if (StarIndex == -1)
        {
            return text == candidate;
        }
        return candidate.Length >= text.Length - 1 &&
            candidate.AsSpan().StartsWith(text.AsSpan(0, StarIndex), StringComparison.Ordinal) &&
            candidate.AsSpan().EndsWith(text.AsSpan(StarIndex + 1), StringComparison.Ordinal);
    }

    public readonly string MatchedText(string candidate)
    {
        if (!Matches(candidate))
        {
            throw new InvalidOperationException("candidate does not match pattern");
        }
        if (StarIndex == -1)
        {
            return "";
        }
        return candidate[StarIndex..(candidate.Length - Text.Length + StarIndex + 1)];
    }
}

/// <summary>Go: <c>core.Stack[T]</c>.</summary>
public sealed class Stack<T>
{
    private readonly List<T> _data = [];

    public void Push(T item) => _data.Add(item);

    public T Pop()
    {
        int l = _data.Count;
        if (l == 0)
        {
            throw new InvalidOperationException("stack is empty");
        }
        T item = _data[l - 1];
        _data.RemoveAt(l - 1);
        return item;
    }

    public T Peek()
    {
        int l = _data.Count;
        if (l == 0)
        {
            throw new InvalidOperationException("stack is empty");
        }
        return _data[l - 1];
    }

    public int Len() => _data.Count;
}

/// <summary>Go: <c>core.CheckerLifetime</c>.</summary>
public enum CheckerLifetime
{
    Temporary = 0,
    Diagnostics = 1,
    API = 2,
}

/// <summary>
/// Minimal stand-in for Go's <c>context.Context</c>: an immutable chain of key/value pairs plus a cancellation token.
/// </summary>
public sealed class Context
{
    public static readonly Context Background = new(null, null, null, CancellationToken.None);

    private readonly Context? _parent;
    private readonly object? _key;
    private readonly object? _value;

    /// <summary>Go: <c>ctx.Done()</c>.</summary>
    public CancellationToken CancellationToken { get; }

    private Context(Context? parent, object? key, object? value, CancellationToken token)
    {
        _parent = parent;
        _key = key;
        _value = value;
        CancellationToken = token;
    }

    /// <summary>Go: <c>context.WithValue</c>.</summary>
    public static Context WithValue(Context parent, object key, object? value) => new(parent, key, value, parent.CancellationToken);

    /// <summary>Returns a child context that is cancelled with <paramref name="token"/>.</summary>
    public static Context WithCancellation(Context parent, CancellationToken token) => new(parent, null, null, token);

    /// <summary>Go: <c>ctx.Value(key)</c>.</summary>
    public object? Value(object key)
    {
        for (Context? c = this; c is not null; c = c._parent)
        {
            if (c._key is not null && ReferenceEquals(c._key, key))
            {
                return c._value;
            }
        }
        return null;
    }

    /// <summary>Go: <c>ctx.Err()</c> — non-null once cancelled.</summary>
    public Exception? Err() => CancellationToken.IsCancellationRequested ? new OperationCanceledException(CancellationToken) : null;
}
