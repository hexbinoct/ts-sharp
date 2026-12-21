// Ported from TypeScript v7.1.2: tsc/internal/glob/glob.go
// Copyright 2023 The Go Authors. All rights reserved.
// Use of this source code is governed by a BSD-style license that can be found in the LICENSE file.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using TsSharp.Core;

namespace TsSharp.Globbing;

/// <summary>
/// Go: <c>glob.Glob</c> — an LSP-compliant glob pattern, as defined by the spec:
/// https://microsoft.github.io/language-server-protocol/specifications/lsp/3.17/specification/#documentFilter
/// </summary>
/// <remarks>
/// NOTE: this implementation is currently only intended for testing. In order
/// to make it production ready, we'd need to:
///   - verify it against the VS Code implementation
///   - add more tests
///   - microbenchmark, likely avoiding the element interface
///   - resolve the question of what is meant by "character". If it's a UTF-16
///     code (as we suspect) it'll be a bit more work.
///
/// Quoting from the spec:
/// Glob patterns can have the following syntax:
///   - `*` to match one or more characters in a path segment
///   - `?` to match on one character in a path segment
///   - `**` to match any number of path segments, including none
///   - `{}` to group sub patterns into an OR expression. (e.g. `**/*.{ts,js}`
///     matches all TypeScript and JavaScript files)
///   - `[]` to declare a range of characters to match in a path segment
///     (e.g., `example.[0-9]` to match on `example.0`, `example.1`, …)
///   - `[!...]` to negate a range of characters to match in a path segment
///     (e.g., `example.[!0-9]` to match on `example.a`, `example.b`, but
///     not `example.0`)
///
/// Expanding on this:
///   - '/' matches one or more literal slashes.
///   - any other character matches itself literally.
///
/// UTF16: Go walks the pattern and the input by UTF-8 bytes (`?` and the `*` backtracking step one byte at a time;
/// character ranges decode a rune). Here both are UTF-16 strings: `?` and `*` step one UTF-16 unit, and ranges decode
/// a code point (a surrogate pair is one code point). The two agree on ASCII text and on every test of glob_test.go.
/// </remarks>
public sealed class Glob
{
    internal readonly List<GlobElement> Elems = new(); // pattern elements

    /// <summary>Go: <c>(*Glob).parseLiteral</c>.</summary>
    internal string ParseLiteral(string pattern, bool nested)
    {
        string specialChars;
        if (nested)
        {
            specialChars = "*?{[/},";
        }
        else
        {
            specialChars = "*?{[/";
        }
        int end = pattern.AsSpan().IndexOfAny(specialChars);
        if (end == -1)
        {
            end = pattern.Length;
        }
        Elems.Add(new GlobElement.Literal(pattern[..end]));
        return pattern[end..];
    }

    /// <summary>Go: <c>(*Glob).String</c>.</summary>
    public override string ToString()
    {
        var b = new StringBuilder();
        foreach (GlobElement e in Elems)
        {
            b.Append(e.ToString());
        }
        return b.ToString();
    }

    /// <summary>Go: <c>(*Glob).Match</c> — reports whether the input string matches the glob pattern.</summary>
    public bool Match(string input) => GlobUtil.MatchElems(CollectionsMarshal.AsSpan(Elems), input);
}

/// <summary>Go: <c>glob.element</c> (a <c>fmt.Stringer</c>) and its element types.</summary>
internal abstract class GlobElement
{
    /// <summary>One or more '/' separators. Go compares <c>e == slash{}</c>; there is a single instance.</summary>
    internal sealed class Slash : GlobElement
    {
        internal static readonly Slash Instance = new();
        public override string ToString() => "/";
    }

    /// <summary>String literal, not containing /, *, ?, {}, or [].</summary>
    internal sealed class Literal(string value) : GlobElement
    {
        internal readonly string Value = value;
        public override string ToString() => Value;
    }

    /// <summary>*</summary>
    internal sealed class Star : GlobElement
    {
        internal static readonly Star Instance = new();
        public override string ToString() => "*";
    }

    /// <summary>?</summary>
    internal sealed class AnyChar : GlobElement
    {
        internal static readonly AnyChar Instance = new();
        public override string ToString() => "?";
    }

    /// <summary>**</summary>
    internal sealed class StarStar : GlobElement
    {
        internal static readonly StarStar Instance = new();
        public override string ToString() => "**";
    }

    /// <summary>{foo, bar, ...} grouping.</summary>
    internal sealed class Group(List<Glob>? globs) : GlobElement
    {
        internal readonly List<Glob>? Globs = globs;

        public override string ToString()
        {
            var parts = new List<string>();
            if (Globs is not null)
            {
                foreach (Glob g in Globs)
                {
                    parts.Add(g.ToString());
                }
            }
            return "{" + string.Join(",", parts) + "}";
        }
    }

    /// <summary>[a-z] character range.</summary>
    internal sealed class CharRange(bool negate, int low, int high) : GlobElement
    {
        internal readonly bool Negate = negate;
        internal readonly int Low = low, High = high;

        public override string ToString()
        {
            string prefix = "[";
            if (Negate)
            {
                prefix += "!";
            }
            return prefix + CharUtil.FromCodePoint(Low) + "-" + CharUtil.FromCodePoint(High) + "]";
        }
    }
}

/// <summary>A Go <c>error</c> value of glob (<c>errors.New</c>).</summary>
public sealed class GlobError(string message) : Exception(message);

public static class GlobUtil
{
    private static readonly GlobError ErrBadRange = new("'[' patterns must be of the form [x-y]");
    private static readonly GlobError ErrInvalidUTF8 = new("invalid UTF-8 encoding");

    /// <summary>
    /// Go: <c>glob.Parse</c> — builds a Glob for the given pattern, returning an error if the pattern is invalid.
    /// </summary>
    public static (Glob? glob, Exception? err) Parse(string pattern)
    {
        (Glob? g, _, Exception? err) = ParseInternal(pattern, false);
        return (g, err);
    }

    /// <summary>Go: <c>glob.parse</c>.</summary>
    internal static (Glob? glob, string rest, Exception? err) ParseInternal(string pattern, bool nested)
    {
        var g = new Glob();
        while (pattern.Length > 0)
        {
            switch (pattern[0])
            {
                case '/':
                    pattern = pattern[1..];
                    g.Elems.Add(GlobElement.Slash.Instance);
                    break;

                case '*':
                    if (pattern.Length > 1 && pattern[1] == '*')
                    {
                        if ((g.Elems.Count > 0 && g.Elems[^1] != GlobElement.Slash.Instance) || (pattern.Length > 2 && pattern[2] != '/'))
                        {
                            return (null, "", new GlobError("** may only be adjacent to '/'"));
                        }
                        pattern = pattern[2..];
                        g.Elems.Add(GlobElement.StarStar.Instance);
                        break;
                    }
                    pattern = pattern[1..];
                    g.Elems.Add(GlobElement.Star.Instance);
                    break;

                case '?':
                    pattern = pattern[1..];
                    g.Elems.Add(GlobElement.AnyChar.Instance);
                    break;

                case '{':
                {
                    List<Glob>? gs = null;
                    while (pattern[0] != '}')
                    {
                        pattern = pattern[1..];
                        (Glob? groupG, string pat, Exception? err) = ParseInternal(pattern, true);
                        if (err is not null)
                        {
                            return (null, "", err);
                        }
                        if (pat.Length == 0)
                        {
                            return (null, "", new GlobError("unmatched '{'"));
                        }
                        pattern = pat;
                        gs ??= new List<Glob>();
                        gs.Add(groupG!);
                    }
                    pattern = pattern[1..];
                    g.Elems.Add(new GlobElement.Group(gs));
                    break;
                }

                case '}':
                case ',':
                    if (nested)
                    {
                        return (g, pattern, null);
                    }
                    pattern = g.ParseLiteral(pattern, false);
                    break;

                case '[':
                {
                    pattern = pattern[1..];
                    if (pattern.Length == 0)
                    {
                        return (null, "", ErrBadRange);
                    }
                    bool negate = false;
                    if (pattern[0] == '!')
                    {
                        pattern = pattern[1..];
                        negate = true;
                    }
                    (int low, int sz, Exception? err) = ReadRangeRune(pattern);
                    if (err is not null)
                    {
                        return (null, "", err);
                    }
                    pattern = pattern[sz..];
                    if (pattern.Length == 0 || pattern[0] != '-')
                    {
                        return (null, "", ErrBadRange);
                    }
                    pattern = pattern[1..];
                    (int high, sz, err) = ReadRangeRune(pattern);
                    if (err is not null)
                    {
                        return (null, "", err);
                    }
                    pattern = pattern[sz..];
                    if (pattern.Length == 0 || pattern[0] != ']')
                    {
                        return (null, "", ErrBadRange);
                    }
                    pattern = pattern[1..];
                    g.Elems.Add(new GlobElement.CharRange(negate, low, high));
                    break;
                }

                default:
                    pattern = g.ParseLiteral(pattern, nested);
                    break;
            }
        }
        return (g, "", null);
    }

    /// <summary>Go: <c>glob.readRangeRune</c> — helper for decoding a rune in range elements, e.g. [a-z].</summary>
    internal static (int rune, int size, Exception? err) ReadRangeRune(string input)
    {
        int r = CharUtil.CodePointAt(input, 0, out int sz);
        Exception? err = null;
        if (sz == 0)
        {
            // Go: DecodeRuneInString returns (RuneError, 0) for empty input.
            err = ErrBadRange;
        }
        else if (r is >= 0xD800 and <= 0xDFFF)
        {
            // UTF16: Go reports an invalid UTF-8 byte (RuneError, 1); the UTF-16 analogue is a lone surrogate.
            r = CharUtil.RuneError;
            err = ErrInvalidUTF8;
        }
        return (r, sz, err);
    }

    /// <summary>Go: <c>glob.match</c>.</summary>
    internal static bool MatchElems(ReadOnlySpan<GlobElement> elems, string input)
    {
        while (elems.Length > 0)
        {
            GlobElement elem = elems[0];
            elems = elems[1..];
            switch (elem)
            {
                case GlobElement.Slash:
                    if (input.Length == 0 || input[0] != '/')
                    {
                        return false;
                    }
                    while (input.Length > 0 && input[0] == '/')
                    {
                        input = input[1..];
                    }
                    break;

                case GlobElement.StarStar:
                    // Special cases:
                    //  - **/a matches "a"
                    //  - **/ matches everything
                    //
                    // Note that if ** is followed by anything, it must be '/' (this is
                    // enforced by Parse).
                    if (elems.Length > 0)
                    {
                        elems = elems[1..];
                    }

                    // A trailing ** matches anything.
                    if (elems.Length == 0)
                    {
                        return true;
                    }

                    // Backtracking: advance pattern segments until the remaining pattern
                    // elements match.
                    while (input.Length != 0)
                    {
                        if (MatchElems(elems, input))
                        {
                            return true;
                        }
                        (_, input) = Split(input);
                    }
                    return false;

                case GlobElement.Literal literal:
                    if (!input.StartsWith(literal.Value, StringComparison.Ordinal))
                    {
                        return false;
                    }
                    input = input[literal.Value.Length..];
                    break;

                case GlobElement.Star:
                {
                    int cut = input.IndexOf('/');
                    string segInput = cut < 0 ? input : input[..cut];
                    input = input[segInput.Length..];

                    int elemEnd = elems.Length;
                    for (int i = 0; i < elems.Length; i++)
                    {
                        if (elems[i] == GlobElement.Slash.Instance)
                        {
                            elemEnd = i;
                            break;
                        }
                    }
                    ReadOnlySpan<GlobElement> segElems = elems[..elemEnd];
                    elems = elems[elemEnd..];

                    // A trailing * matches the entire segment.
                    if (segElems.Length == 0)
                    {
                        break;
                    }

                    // Backtracking: advance characters until remaining subpattern elements
                    // match.
                    bool matched = false;
                    for (int i = 0; i < segInput.Length; i++)
                    {
                        if (MatchElems(segElems, segInput[i..]))
                        {
                            matched = true;
                            break;
                        }
                    }
                    if (!matched)
                    {
                        return false;
                    }
                    break;
                }

                case GlobElement.AnyChar:
                    if (input.Length == 0 || input[0] == '/')
                    {
                        return false;
                    }
                    input = input[1..];
                    break;

                case GlobElement.Group group:
                {
                    // Append remaining pattern elements to each group member looking for a
                    // match.
                    var branch = new List<GlobElement>();
                    if (group.Globs is not null)
                    {
                        foreach (Glob m in group.Globs)
                        {
                            branch.Clear();
                            branch.AddRange(m.Elems);
                            foreach (GlobElement e in elems)
                            {
                                branch.Add(e);
                            }
                            if (MatchElems(CollectionsMarshal.AsSpan(branch), input))
                            {
                                return true;
                            }
                        }
                    }
                    return false;
                }

                case GlobElement.CharRange range:
                {
                    if (input.Length == 0 || input[0] == '/')
                    {
                        return false;
                    }
                    int c = CharUtil.CodePointAt(input, 0, out int sz);
                    if ((c >= range.Low && c <= range.High) == range.Negate)
                    {
                        return false;
                    }
                    input = input[sz..];
                    break;
                }

                default:
                    throw new InvalidOperationException($"segment type {elem.GetType().Name} not implemented");
            }
        }

        return input.Length == 0;
    }

    /// <summary>
    /// Go: <c>glob.split</c> — returns the portion before and after the first slash
    /// (or sequence of consecutive slashes). If there is no slash it returns (input, "").
    /// </summary>
    internal static (string first, string rest) Split(string input)
    {
        int i = input.IndexOf('/');
        if (i < 0)
        {
            return (input, "");
        }
        string first = input[..i];
        for (int j = i; j < input.Length; j++)
        {
            if (input[j] != '/')
            {
                return (first, input[j..]);
            }
        }
        return (first, "");
    }
}
