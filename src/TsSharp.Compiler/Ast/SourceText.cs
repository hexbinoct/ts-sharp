// C#-only (no Go counterpart: Go strings are UTF-8, one byte per ASCII character).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Text;
using System.Threading;

namespace TsSharp.Ast;

/// <summary>
/// The text of a source file. All code reads it as a string (UTF-16), but after binding hardly any file's text is read
/// again before it is emitted. <see cref="Compact"/> then replaces the string by one byte per character if all are up to U+00FF, and the next
/// <see cref="Get"/> makes the same string again.
/// </summary>
internal sealed class SourceText(string text)
{
    private const int MinLength = 256;

    private volatile string text = text;
    private byte[] bytes;

    internal static int Expansions;

    internal string Get() => text ?? expand();

    private string expand()
    {
        // Two threads may do this at the same time, and get equal strings.
        Interlocked.Increment(ref Expansions);
        return text = Encoding.Latin1.GetString(bytes);
    }

    /// <summary>Drops the string. The caller must know that no other thread is about to compact this text.</summary>
    internal void Compact()
    {
        var s = text;
        if (s == null || s.Length < MinLength)
        {
            return;
        }
        if (bytes == null)
        {
            if (s.AsSpan().ContainsAnyExceptInRange('\0', '\xff'))
            {
                return; // keeps UTF-16
            }
            bytes = Encoding.Latin1.GetBytes(s);
        }
        text = null;
    }
}
