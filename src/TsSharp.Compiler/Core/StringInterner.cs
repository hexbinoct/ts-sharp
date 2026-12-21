// C#-only performance primitive (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;

namespace TsSharp.Core;

/// <summary>
/// Single-threaded string interner. Lookups by <see cref="ReadOnlySpan{T}"/> go through
/// <see cref="Dictionary{TKey, TValue}.GetAlternateLookup{TAlternateKey}"/>, so a hit allocates nothing; a miss
/// allocates the string once. Typical use: the scanner interns identifier text straight from the source span, so equal
/// identifiers share one string instance (and <c>string.Equals</c> hits its reference fast path).
/// Not thread-safe; use <see cref="ConcurrentStringInterner"/> to share across threads.
/// </summary>
public sealed class StringInterner
{
    private readonly Dictionary<string, string> _map;
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    public StringInterner(int capacity = 0)
    {
        _map = new Dictionary<string, string>(capacity, StringComparer.Ordinal);
        _lookup = _map.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>Number of distinct strings interned.</summary>
    public int Count => _map.Count;

    /// <summary>Returns the canonical instance equal to <paramref name="text"/>, adding it on first sight.</summary>
    public string Intern(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return "";
        }
        if (_lookup.TryGetValue(text, out string? existing))
        {
            return existing;
        }
        string s = text.ToString();
        _map.Add(s, s);
        return s;
    }

    /// <summary>Returns the canonical instance equal to <paramref name="text"/>, adding <paramref name="text"/> itself on first sight.</summary>
    public string Intern(string text)
    {
        if (text.Length == 0)
        {
            return "";
        }
        if (_map.TryGetValue(text, out string? existing))
        {
            return existing;
        }
        _map.Add(text, text);
        return text;
    }

    /// <summary>Returns the canonical instance if <paramref name="text"/> was interned before, without adding it.</summary>
    public bool TryGet(ReadOnlySpan<char> text, out string? value)
    {
        if (text.IsEmpty)
        {
            value = "";
            return true;
        }
        return _lookup.TryGetValue(text, out value);
    }

    public void Clear() => _map.Clear();
}

/// <summary>
/// Thread-safe string interner: a <see cref="Lock"/> around a span-keyed <see cref="Dictionary{TKey, TValue}"/>
/// (lookups by span still allocate nothing). Share one per program across parallel parsing; hot single-threaded
/// loops can front it with a per-thread <see cref="StringInterner"/>.
/// </summary>
public sealed class ConcurrentStringInterner
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _map;
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    public ConcurrentStringInterner(int capacity = 0)
    {
        _map = new Dictionary<string, string>(capacity, StringComparer.Ordinal);
        _lookup = _map.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _map.Count;
            }
        }
    }

    /// <summary>Returns the canonical instance equal to <paramref name="text"/>, adding it on first sight.</summary>
    public string Intern(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return "";
        }
        lock (_lock)
        {
            if (_lookup.TryGetValue(text, out string? existing))
            {
                return existing;
            }
            string s = text.ToString();
            _map.Add(s, s);
            return s;
        }
    }

    /// <summary>Returns the canonical instance equal to <paramref name="text"/>, adding <paramref name="text"/> itself on first sight.</summary>
    public string Intern(string text)
    {
        if (text.Length == 0)
        {
            return "";
        }
        lock (_lock)
        {
            if (_map.TryGetValue(text, out string? existing))
            {
                return existing;
            }
            _map.Add(text, text);
            return text;
        }
    }
}
