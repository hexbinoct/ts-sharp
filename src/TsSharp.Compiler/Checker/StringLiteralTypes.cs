// C#-only: how getTemplateLiteralType and getStringLiteralType find types by a span of characters.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Core;

namespace TsSharp.Checking;

/// <summary>
/// The texts of a template literal type while it is put together: all characters in one buffer, and where each text ends.
/// </summary>
internal ref struct templateTexts
{
    private ValueListBuilder<char> chars;
    private ValueListBuilder<int> ends;

    internal templateTexts(Span<char> chars, Span<int> ends)
    {
        this.chars = new ValueListBuilder<char>(chars);
        this.ends = new ValueListBuilder<int>(ends);
    }

    /// <summary>Adds to the last text.</summary>
    internal void append(ReadOnlySpan<char> text) => chars.Append(text);

    /// <summary>Ends the last text and starts a new one.</summary>
    internal void endText() => ends.Append(chars.Length);

    internal readonly int TotalLength => chars.Length;

    /// <summary>The number of texts that have ended.</summary>
    internal readonly int Count => ends.Length;

    internal readonly ReadOnlySpan<char> this[int index]
    {
        get
        {
            var ends = this.ends.AsSpan();
            return chars.AsSpan()[(index == 0 ? 0 : ends[index - 1])..ends[index]];
        }
    }

    internal readonly string[] ToArray()
    {
        var result = new string[Count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = this[i].ToString();
        }
        return result;
    }

    internal void Dispose()
    {
        chars.Dispose();
        ends.Dispose();
    }
}

/// <summary>
/// The string literal types by their value (Go: <c>map[string]*Type</c>). The key is not stored: it is the value of the type.
/// An entry has 32 bits of the hash beside the type, so a lookup reads a string only if it is the right one.
/// </summary>
internal sealed class stringLiteralTypeTable
{
    private struct Entry
    {
        internal uint hash;
        internal Type type; // null marks a free entry
    }

    private Entry[] entries = new Entry[256];
    private int count;

    internal int Count => count;

    internal Type get(ReadOnlySpan<char> value)
    {
        var h = hash(value);
        var mask = entries.Length - 1;
        for (var i = (int)(h >> 32); ; i++)
        {
            ref var e = ref entries[i & mask];
            if (e.type == null || e.hash == (uint)h && value.SequenceEqual((string)e.type.AsLiteralType().value))
            {
                return e.type;
            }
        }
    }

    /// <summary>Adds a type whose value is not in the table.</summary>
    internal void add(Type t)
    {
        if ((count + 1) * 4 > entries.Length * 3)
        {
            var old = entries;
            entries = new Entry[old.Length * 2];
            foreach (ref var e in old.AsSpan())
            {
                if (e.type != null)
                {
                    insert(e.type);
                }
            }
        }
        insert(t);
        count++;
    }

    private void insert(Type t)
    {
        var h = hash((string)t.AsLiteralType().value);
        var mask = entries.Length - 1;
        var i = (int)(h >> 32);
        while (entries[i & mask].type != null)
        {
            i++;
        }
        entries[i & mask] = new Entry { hash = (uint)h, type = t };
    }

    private static ulong hash(ReadOnlySpan<char> value)
    {
        var b = new keyBuilder();
        b.writeString(value);
        var key = b.hash();
        return key.Hi ^ key.Lo;
    }
}
