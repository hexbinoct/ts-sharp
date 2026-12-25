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
/// Not thread-safe; use <see cref="ConcurrentStringInterner"/> to share across threads, directly or behind this one
/// (<see cref="Shared"/>).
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

    /// <summary>Where strings that this interner does not have yet come from, so that several interners share them.</summary>
    public ConcurrentStringInterner? Shared { get; set; }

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
        string s = Shared is { } shared ? shared.Intern(text) : text.ToString();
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
        text = Shared?.Intern(text) ?? text;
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
/// Thread-safe string interner. Lookups by span allocate nothing, and take a lock only to add a string.
///
/// <see cref="ForParsing"/> is the one that parsers share, so that all files of a program use one string for a name that
/// occurs in many of them (three of five do in TypeScript itself). Each parser asks its own <see cref="StringInterner"/>
/// first, so this is only used once per file and name.
/// </summary>
public sealed class ConcurrentStringInterner
{
    private const int ShardBits = 6;

    private sealed class Shard
    {
        internal readonly Lock Lock = new();
        internal string?[] Slots = new string?[16]; // open addressing
        internal int Count;
    }

    private static readonly WeakReference<ConcurrentStringInterner?> s_forParsing = new(null);

    private readonly Shard[] _shards = new Shard[1 << ShardBits];

    public ConcurrentStringInterner()
    {
        for (int i = 0; i < _shards.Length; i++)
        {
            _shards[i] = new Shard();
        }
    }

    /// <summary>
    /// The interner for files that are parsed now. Only the parsers at work keep it alive: a garbage collection between
    /// two files drops it with all the strings that no one uses, and then the next file starts a new one.
    /// </summary>
    public static ConcurrentStringInterner ForParsing()
    {
        if (s_forParsing.TryGetTarget(out var interner))
        {
            return interner;
        }
        lock (s_forParsing)
        {
            if (!s_forParsing.TryGetTarget(out interner))
            {
                interner = new ConcurrentStringInterner();
                s_forParsing.SetTarget(interner);
            }
            return interner;
        }
    }

    public int Count
    {
        get
        {
            int count = 0;
            foreach (var shard in _shards)
            {
                lock (shard.Lock)
                {
                    count += shard.Count;
                }
            }
            return count;
        }
    }

    /// <summary>Returns the canonical instance equal to <paramref name="text"/>, adding it on first sight.</summary>
    public string Intern(ReadOnlySpan<char> text) => Intern(text, null);

    /// <summary>Returns the canonical instance equal to <paramref name="text"/>, adding <paramref name="text"/> itself on first sight.</summary>
    public string Intern(string text) => Intern(text, text);

    private string Intern(ReadOnlySpan<char> text, string? instance)
    {
        if (text.IsEmpty)
        {
            return "";
        }
        uint hash = Hash(text);
        var shard = _shards[hash >> (32 - ShardBits)];
        if (Find(Volatile.Read(ref shard.Slots), text, hash, out _) is { } existing)
        {
            return existing;
        }
        lock (shard.Lock)
        {
            if (Find(shard.Slots, text, hash, out int free) is { } added)
            {
                return added;
            }
            string s = instance ?? text.ToString();
            shard.Count++;
            if (shard.Count * 4 > shard.Slots.Length * 3)
            {
                // Readers that still have the old slots miss new strings at worst, and then look again under the lock.
                var slots = new string?[shard.Slots.Length * 2];
                foreach (string? old in shard.Slots)
                {
                    if (old is not null)
                    {
                        Find(slots, old, Hash(old), out int slot);
                        slots[slot] = old;
                    }
                }
                Find(slots, text, hash, out free);
                slots[free] = s;
                Volatile.Write(ref shard.Slots, slots);
            }
            else
            {
                Volatile.Write(ref shard.Slots[free], s);
            }
            return s;
        }
    }

    /// <summary>The string equal to <paramref name="text"/>, or null and the free slot where it belongs.</summary>
    private static string? Find(string?[] slots, ReadOnlySpan<char> text, uint hash, out int free)
    {
        for (int i = (int)hash & (slots.Length - 1); ; i = (i + 1) & (slots.Length - 1))
        {
            string? s = Volatile.Read(ref slots[i]);
            if (s is null)
            {
                free = i;
                return null;
            }
            if (s.Length == text.Length && text.SequenceEqual(s))
            {
                free = -1;
                return s;
            }
        }
    }

    // FNV-1a, with a finalizer because both ends of the hash are used.
    private static uint Hash(ReadOnlySpan<char> text)
    {
        uint hash = 2166136261;
        foreach (char c in text)
        {
            hash = (hash ^ c) * 16777619;
        }
        hash ^= hash >> 15;
        hash *= 0x2c1b3c6d;
        return hash ^ hash >> 13;
    }
}
