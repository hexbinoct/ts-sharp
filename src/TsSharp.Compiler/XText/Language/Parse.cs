// Ported from golang.org/x/text v0.44.0: internal/language/parse.go
// Copyright 2013 The Go Authors. All rights reserved. Use of this source code is governed by a BSD-style
// license that can be found in the LICENSE file of golang.org/x/text (https://go.dev/LICENSE).
//
// Go works on the UTF-8 bytes of the input; so does this port (the input string is UTF-8 encoded first).
// Go slices into the scanner buffer (scan.token, extension parts) are kept as offsets: every place that reads
// one does so before the buffer bytes it covers can change, so reading the live buffer gives the same bytes.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Core;

namespace TsSharp.XTextLanguage;

internal static partial class LanguageUtil
{
    // Go: func isAlpha(b byte) bool — b must be an ASCII letter or digit.
    internal static bool IsAlpha(byte b) => b > '9';

    // Go: func isAlphaNum(s []byte) bool
    private static bool IsAlphaNum(ReadOnlySpan<byte> s)
    {
        foreach (byte c in s)
        {
            if (!(c is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'))
            {
                return false;
            }
        }
        return true;
    }

    // Go: max99thPercentileSize — the scanner's inline buffer.
    private const int Max99thPercentileSize = 32;

    /// <summary>Go: <c>type scanner struct</c> — scans BCP 47 tokens, which are separated by _ or -.</summary>
    private sealed class Scanner
    {
        // Go: b []byte. buf.Length is cap(b), Len is len(b).
        private byte[] _buf;
        internal int Len;
        internal int TokenStart; // token = b[TokenStart:TokenStart+TokenLen]; Go's nil token has length 0
        internal int TokenLen;
        internal int Start; // start position of the current token
        internal int End; // end position of the current token
        internal int Next; // next point for scan
        internal Exception? Err;
        internal bool Done;

        private Scanner(byte[] buf, int len)
        {
            _buf = buf;
            Len = len;
        }

        internal Span<byte> B => _buf.AsSpan(0, Len);
        internal Span<byte> Token => _buf.AsSpan(TokenStart, TokenLen);
        internal byte this[int i] => B[i];

        // Go: func makeScannerString(s string) scanner
        internal static Scanner FromBytes(byte[] s)
        {
            byte[] buf = s.Length <= Max99thPercentileSize ? new byte[Max99thPercentileSize] : new byte[s.Length];
            s.CopyTo(buf, 0);
            var scan = new Scanner(buf, s.Length);
            scan.Init();
            return scan;
        }

        // Go: func (s *scanner) init()
        private void Init()
        {
            Span<byte> b = B;
            for (int i = 0; i < b.Length; i++)
            {
                if (b[i] == '_')
                {
                    b[i] = (byte)'-';
                }
            }
            Scan();
        }

        // Go: func (s *scanner) toLower(start, end int) — restToLower converts the string between start and end to lower case.
        internal void ToLower(int start, int end)
        {
            Span<byte> b = B;
            for (int i = start; i < end; i++)
            {
                byte c = b[i];
                if ('A' <= c && c <= 'Z')
                {
                    b[i] = (byte)(c + ('a' - 'A'));
                }
            }
        }

        // Go: func (s *scanner) setError(e error)
        internal void SetError(Exception e)
        {
            if (Err is null || (ReferenceEquals(e, ErrSyntax) && !ReferenceEquals(Err, ErrSyntax)))
            {
                Err = e;
            }
        }

        // Go: s.b = s.b[:n] (n <= cap).
        internal void Truncate(int n)
        {
            if (n > _buf.Length)
            {
                throw new IndexOutOfRangeException("slice bounds out of range");
            }
            Len = n;
        }

        // Go: s.b = append(s.b, data...)
        internal void Append(ReadOnlySpan<byte> data)
        {
            int n = Len + data.Length;
            if (n > _buf.Length)
            {
                byte[] b = new byte[Math.Max(n, 2 * _buf.Length)];
                _buf.AsSpan(0, Len).CopyTo(b);
                _buf = b;
            }
            data.CopyTo(_buf.AsSpan(Len));
            Len = n;
        }

        // Go: func (s *scanner) resizeRange(oldStart, oldEnd, newSize int) — shrinks or grows the array at position
        // oldStart such that a new string of size newSize can fit between oldStart and oldEnd. Sets the scan point
        // to after the resized range.
        internal void ResizeRange(int oldStart, int oldEnd, int newSize)
        {
            Start = oldStart;
            int end = oldStart + newSize;
            if (end != oldEnd)
            {
                int diff = end - oldEnd;
                byte[] b;
                int n = Len + diff;
                if (n > _buf.Length)
                {
                    b = new byte[n];
                    _buf.AsSpan(0, oldStart).CopyTo(b);
                }
                else
                {
                    b = _buf;
                }
                // copy(b[end:], s.b[oldEnd:]) — memmove semantics when b is the same array.
                _buf.AsSpan(oldEnd, Len - oldEnd).CopyTo(b.AsSpan(end));
                _buf = b;
                Len = n;
                Next = end + (Next - End);
                End = end;
            }
        }

        // Go: func (s *scanner) replace(repl string) — replaces the current token with repl.
        internal void Replace(string repl)
        {
            ResizeRange(Start, End, repl.Length);
            Encoding.ASCII.GetBytes(repl, B[Start..]);
        }

        // Go: func (s *scanner) gobble(e error) — removes the current token from the input. Caller must call scan
        // after calling gobble.
        internal void Gobble(Exception e)
        {
            SetError(e);
            if (Start == 0)
            {
                // s.b = s.b[:+copy(s.b, s.b[s.next:])]
                int n = Len - Next;
                _buf.AsSpan(Next, n).CopyTo(_buf);
                Len = n;
                End = 0;
            }
            else
            {
                // s.b = s.b[:s.start-1+copy(s.b[s.start-1:], s.b[s.end:])]
                int n = Len - End;
                _buf.AsSpan(End, n).CopyTo(_buf.AsSpan(Start - 1));
                Len = Start - 1 + n;
                End = Start - 1;
            }
            Next = Start;
        }

        // Go: func (s *scanner) deleteRange(start, end int) — removes the given range from s.b before the current token.
        internal void DeleteRange(int start, int end)
        {
            int n = Len - end;
            _buf.AsSpan(end, n).CopyTo(_buf.AsSpan(start));
            Len = start + n;
            int diff = end - start;
            Next -= diff;
            Start -= diff;
            End -= diff;
        }

        // Go: func (s *scanner) scan() (end int) — parses the next token of a BCP 47 string. Tokens that are larger
        // than 8 characters or include non-alphanumeric characters result in an error and are gobbled and removed
        // from the output. It returns the end position of the last token consumed.
        internal int Scan()
        {
            int end = End;
            TokenStart = 0;
            TokenLen = 0;
            for (Start = Next; Next < Len;)
            {
                int i = B[Next..].IndexOf((byte)'-');
                if (i == -1)
                {
                    End = Len;
                    Next = Len;
                    i = End - Start;
                }
                else
                {
                    End = Next + i;
                    Next = End + 1;
                }
                Span<byte> token = B[Start..End];
                if (i < 1 || i > 8 || !IsAlphaNum(token))
                {
                    Gobble(ErrSyntax);
                    continue;
                }
                TokenStart = Start;
                TokenLen = End - Start;
                return end;
            }
            int n = Len;
            if (n > 0 && B[n - 1] == '-')
            {
                SetError(ErrSyntax);
                Len--;
            }
            Done = true;
            return end;
        }

        // Go: func (s *scanner) acceptMinSize(min int) (end int) — parses multiple tokens of the given size or
        // greater. It returns the end position of the last token consumed.
        internal int AcceptMinSize(int min)
        {
            int end = End;
            Scan();
            for (; TokenLen >= min; Scan())
            {
                end = End;
            }
            return end;
        }
    }

    /// <summary>
    /// Go: <c>func Parse(s string) (t Tag, err error)</c> — parses the given BCP 47 string and returns a valid Tag.
    /// If parsing failed it returns an error and any part of the tag that could be parsed. If parsing succeeded but
    /// an unknown value was found, it returns a ValueError; the Tag returned in this case is just stripped of the
    /// unknown value.
    /// </summary>
    internal static (LanguageTag tag, Exception? err) Parse(string str)
    {
        if (str.Length == 0)
        {
            return (LanguageTag.Und, ErrSyntax);
        }
        try
        {
            byte[] s = Encoding.UTF8.GetBytes(str);
            if (s.Length <= MaxAltTaglen)
            {
                // for i, c := range s — over runes, with i the byte offset; byte(c) truncates the rune.
                Span<byte> b = stackalloc byte[MaxAltTaglen];
                b.Clear();
                int i = 0;
                foreach (Rune r in str.EnumerateRunes())
                {
                    int c = r.Value;
                    // Generating invalid UTF-8 is okay as it won't match.
                    if ('A' <= c && c <= 'Z')
                    {
                        c += 'a' - 'A';
                    }
                    else if (c == '_')
                    {
                        c = '-';
                    }
                    b[i] = (byte)c;
                    i += r.Utf8SequenceLength;
                }
                (LanguageTag gt, bool ok) = Grandfathered(b);
                if (ok)
                {
                    return (gt, null);
                }
            }
            Scanner scan = Scanner.FromBytes(s);
            return ParseScanned(scan, s);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
        {
            // Go: defer func() { if recover() != nil { t = Und; err = ErrSyntax } }()
            return (LanguageTag.Und, ErrSyntax);
        }
    }

    // Go: func parse(scan *scanner, s string) (t Tag, err error)
    private static (LanguageTag tag, Exception? err) ParseScanned(Scanner scan, byte[] s)
    {
        LanguageTag t = LanguageTag.Und;
        int end;
        int n = scan.TokenLen;
        if (n <= 1)
        {
            scan.ToLower(0, scan.Len);
            if (n == 0 || scan.Token[0] != 'x')
            {
                return (t, ErrSyntax);
            }
            end = ParseExtensions(scan);
        }
        else if (n >= 4)
        {
            return (LanguageTag.Und, ErrSyntax);
        }
        else
        {
            // the usual case
            (t, end) = ParseTag(scan, true);
            if (scan.TokenLen == 1)
            {
                t.PExt = (ushort)end;
                end = ParseExtensions(scan);
            }
            else if (end < scan.Len)
            {
                scan.SetError(ErrSyntax);
                scan.Truncate(end);
            }
        }
        if (t.PVariant < scan.Len)
        {
            ReadOnlySpan<byte> ss = s;
            if (end < ss.Length)
            {
                ss = ss[..end];
            }
            if (ss.Length > 0 && TagIndex.Cmp(ss, scan.B) == 0)
            {
                t.Str = Encoding.Latin1.GetString(ss);
            }
            else
            {
                t.Str = Encoding.Latin1.GetString(scan.B);
            }
        }
        else
        {
            t.PVariant = 0;
            t.PExt = 0;
        }
        return (t, scan.Err);
    }

    // Go: func parseTag(scan *scanner, doNorm bool) (t Tag, end int) — parses language, script, region and
    // variants. If doNorm is true, then <lang>-<extlang> will be normalized to <extlang>.
    private static (LanguageTag tag, int end) ParseTag(Scanner scan, bool doNorm)
    {
        LanguageTag t = default;
        Exception? e;
        (t.LangID, e) = GetLangID(scan.Token);
        if (e is not null)
        {
            scan.SetError(e);
        }
        scan.Replace(LanguageString(t.LangID));
        int langStart = scan.Start;
        int end = scan.Scan();
        while (scan.TokenLen == 3 && IsAlpha(scan.Token[0]))
        {
            // From http://tools.ietf.org/html/bcp47, <lang>-<extlang> tags are equivalent to a tag of the form
            // <extlang>.
            if (doNorm)
            {
                (ushort lang, Exception? le) = GetLangID(scan.Token);
                if (lang != 0)
                {
                    t.LangID = lang;
                    string langStr = LanguageString(lang);
                    Encoding.ASCII.GetBytes(langStr, scan.B[langStart..]);
                    scan.B[langStart + langStr.Length] = (byte)'-';
                    scan.Start = langStart + langStr.Length + 1;
                }
                GobbleNullable(scan, le);
            }
            end = scan.Scan();
        }
        if (scan.TokenLen == 4 && IsAlpha(scan.Token[0]))
        {
            (t.ScriptID, e) = GetScriptID(LangTables.Script, scan.Token);
            if (t.ScriptID == 0)
            {
                GobbleNullable(scan, e);
            }
            end = scan.Scan();
        }
        int n = scan.TokenLen;
        if (n >= 2 && n <= 3)
        {
            (t.RegionID, e) = GetRegionID(scan.Token);
            if (t.RegionID == 0)
            {
                GobbleNullable(scan, e);
            }
            else
            {
                scan.Replace(RegionString(t.RegionID));
            }
            end = scan.Scan();
        }
        scan.ToLower(scan.Start, scan.Len);
        t.PVariant = (byte)end;
        end = ParseVariants(scan, end, t);
        t.PExt = (ushort)end;
        return (t, end);
    }

    // scan.gobble(e) with a possibly nil e: Go's setError(nil) stores nil only when there is no error yet, which
    // leaves the error unchanged.
    private static void GobbleNullable(Scanner scan, Exception? e)
    {
        if (e is null)
        {
            GobbleKeepError(scan);
        }
        else
        {
            scan.Gobble(e);
        }
    }

    private static void GobbleKeepError(Scanner scan)
    {
        Exception? saved = scan.Err;
        scan.Gobble(ErrSyntax);
        scan.Err = saved;
    }

    // Go: func parseVariants(scan *scanner, end int, t Tag) int — scans tokens as long as each token is a valid
    // variant string. Duplicate variants are removed.
    private static int ParseVariants(Scanner scan, int end, LanguageTag t)
    {
        _ = t;
        int start = scan.Start;
        var varID = new List<byte>(4);
        var variant = new List<byte[]>(4);
        int last = -1;
        bool needSort = false;
        for (; scan.TokenLen >= 4; scan.Scan())
        {
            // TODO: measure the impact of needing this conversion and redesign the data structure if there is an issue.
            if (!LangTables.VariantIndex.TryGetValue(Encoding.ASCII.GetString(scan.Token), out byte v))
            {
                // unknown variant
                // TODO: allow user-defined variants?
                scan.Gobble(NewValueError(scan.Token));
                continue;
            }
            varID.Add(v);
            variant.Add(scan.Token.ToArray());
            if (!needSort)
            {
                if (last < v)
                {
                    last = v;
                }
                else
                {
                    needSort = true;
                    // There is no legal combinations of more than 7 variants (and this is by no means a useful
                    // sequence).
                    const int maxVariants = 8;
                    if (varID.Count > maxVariants)
                    {
                        break;
                    }
                }
            }
            end = scan.End;
        }
        if (needSort)
        {
            // sort.Sort(variantsSort{varID, variant}) — by variant index; equal indexes are equal variants.
            var order = new int[varID.Count];
            for (int i = 0; i < order.Length; i++)
            {
                order[i] = i;
            }
            GoSort.SortFunc<int>(order, (a, b) => varID[a].CompareTo(varID[b]));
            var sortedID = new List<byte>(order.Length);
            var sortedVariant = new List<byte[]>(order.Length);
            foreach (int i in order)
            {
                sortedID.Add(varID[i]);
                sortedVariant.Add(variant[i]);
            }
            int k = 0, l = -1;
            for (int i = 0; i < sortedID.Count; i++)
            {
                int w = sortedID[i];
                if (l == w)
                {
                    // Remove duplicates.
                    continue;
                }
                sortedID[k] = sortedID[i];
                sortedVariant[k] = sortedVariant[i];
                k++;
                l = w;
            }
            byte[] str = Join(sortedVariant.GetRange(0, k));
            if (str.Length == 0)
            {
                end = start - 1;
            }
            else
            {
                scan.ResizeRange(start, end, str.Length);
                str.CopyTo(scan.B[scan.Start..]);
                end = scan.End;
            }
        }
        return end;
    }

    // Go: bytes.Join(s, separator) with separator "-".
    private static byte[] Join(List<byte[]> parts)
    {
        if (parts.Count == 0)
        {
            return [];
        }
        int n = parts.Count - 1;
        foreach (byte[] p in parts)
        {
            n += p.Length;
        }
        byte[] result = new byte[n];
        int pos = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                result[pos++] = (byte)'-';
            }
            parts[i].CopyTo(result, pos);
            pos += parts[i].Length;
        }
        return result;
    }

    // Go: bytesSort{b, n}.Less — compares the first n bytes.
    private static int CompareFirst(byte[] a, byte[] b, int n)
    {
        for (int k = 0; k < n; k++)
        {
            if (a[k] == b[k])
            {
                continue;
            }
            return a[k] < b[k] ? -1 : 1;
        }
        return 0;
    }

    // Go: func parseExtensions(scan *scanner) int — parses and normalizes the extensions in the buffer. It returns
    // the last position of scan.b that is part of any extension. It also trims scan.b to remove excess parts.
    private static int ParseExtensions(Scanner scan)
    {
        int start = scan.Start;
        var exts = new List<byte[]>();
        byte[] priv = [];
        int end = scan.End;
        while (scan.TokenLen == 1)
        {
            int extStart = scan.Start;
            byte ext = scan.Token[0];
            end = ParseExtension(scan);
            byte[] extension = scan.B[extStart..end].ToArray();
            if (extension.Length < 3 || (ext != 'x' && extension.Length < 4))
            {
                scan.SetError(ErrSyntax);
                end = extStart;
                continue;
            }
            else if (start == extStart && (ext == 'x' || scan.Start == scan.Len))
            {
                scan.Truncate(end);
                return end;
            }
            else if (ext == 'x')
            {
                priv = extension;
                break;
            }
            exts.Add(extension);
        }
        // sort.Sort(bytesSort{exts, 1})
        GoSort.SortFunc(exts, static (a, b) => CompareFirst(a, b, 1));
        if (priv.Length > 0)
        {
            exts.Add(priv);
        }
        scan.Truncate(start);
        if (exts.Count > 0)
        {
            scan.Append(Join(exts));
        }
        else if (start > 0)
        {
            // Strip trailing '-'.
            scan.Truncate(start - 1);
        }
        return end;
    }

    // Go: func parseExtension(scan *scanner) int — parses a single extension and returns the position of the
    // extension end.
    private static int ParseExtension(Scanner scan)
    {
        int start = scan.Start, end = scan.End;
        switch (scan.Token[0])
        {
            case (byte)'u': // https://www.ietf.org/rfc/rfc6067.txt
            {
                int attrStart = end;
                scan.Scan();
                for (byte[] last = []; scan.TokenLen > 2; scan.Scan())
                {
                    if (TagCompareSign(scan.Token, last) != -1)
                    {
                        // Attributes are unsorted. Start over from scratch.
                        int p = attrStart + 1;
                        scan.Next = p;
                        var attrs = new List<byte[]>();
                        for (scan.Scan(); scan.TokenLen > 2; scan.Scan())
                        {
                            attrs.Add(scan.Token.ToArray());
                            end = scan.End;
                        }
                        GoSort.SortFunc(attrs, static (a, b) => CompareFirst(a, b, 3));
                        Join(attrs).CopyTo(scan.B[p..]);
                        break;
                    }
                    last = scan.Token.ToArray();
                    end = scan.End;
                }
                // Scan key-type sequences. A key is of length 2 and may be followed by 0 or more "type" subtags
                // from 3 to the maximum of 8 letters.
                byte[]? lastKey = null;
                byte[] key;
                for (int attrEnd = end; scan.TokenLen == 2; lastKey = key)
                {
                    key = scan.Token.ToArray();
                    end = scan.End;
                    for (scan.Scan(); end < scan.End && scan.TokenLen > 2; scan.Scan())
                    {
                        end = scan.End;
                    }
                    // TODO: check key value validity
                    if (TagCompareSign(key, lastKey ?? []) != 1 || scan.Err is not null)
                    {
                        // We have an invalid key or the keys are not sorted. Start scanning keys from scratch and
                        // reorder.
                        int p = attrEnd + 1;
                        scan.Next = p;
                        var keys = new List<byte[]>();
                        for (scan.Scan(); scan.TokenLen == 2;)
                        {
                            int keyStart = scan.Start;
                            end = scan.End;
                            for (scan.Scan(); end < scan.End && scan.TokenLen > 2; scan.Scan())
                            {
                                end = scan.End;
                            }
                            keys.Add(scan.B[keyStart..end].ToArray());
                        }
                        // sort.Stable(bytesSort{keys, 2})
                        GoSort.SortStableFunc(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(keys), static (a, b) => CompareFirst(a, b, 2));
                        int n = keys.Count;
                        if (n > 0)
                        {
                            int k = 0;
                            for (int i = 1; i < n; i++)
                            {
                                if (!keys[k].AsSpan(0, 2).SequenceEqual(keys[i].AsSpan(0, 2)))
                                {
                                    k++;
                                    keys[k] = keys[i];
                                }
                                else if (!keys[k].AsSpan().SequenceEqual(keys[i]))
                                {
                                    scan.SetError(ErrDuplicateKey);
                                }
                            }
                            keys.RemoveRange(k + 1, n - (k + 1));
                        }
                        byte[] reordered = Join(keys);
                        int e = p + reordered.Length;
                        if (e < end)
                        {
                            scan.DeleteRange(e, end);
                            end = e;
                        }
                        reordered.CopyTo(scan.B[p..]);
                        break;
                    }
                }
                break;
            }
            case (byte)'t': // https://www.ietf.org/rfc/rfc6497.txt
            {
                scan.Scan();
                int n = scan.TokenLen;
                if (n >= 2 && n <= 3 && IsAlpha(scan.Token[1]))
                {
                    (_, end) = ParseTag(scan, false);
                    scan.ToLower(start, end);
                }
                while (scan.TokenLen == 2 && !IsAlpha(scan.Token[1]))
                {
                    end = scan.AcceptMinSize(3);
                }
                break;
            }
            case (byte)'x':
                end = scan.AcceptMinSize(1);
                break;
            default:
                end = scan.AcceptMinSize(2);
                break;
        }
        return end;
    }

    // The error of `scan := makeScanner(b); parseExtensions(&scan)` (SetTypeForKey's validity check).
    internal static Exception? ParseExtensionsError(string s)
    {
        Scanner scan = Scanner.FromBytes(Encoding.ASCII.GetBytes(s));
        ParseExtensions(scan);
        return scan.Err;
    }

    // Go: func getExtension(s string, p int) (end int, ext string) — the name, body and end position of the extension.
    internal static (int end, string ext) GetExtension(string s, int p)
    {
        if (s[p] == '-')
        {
            p++;
        }
        if (s[p] == 'x')
        {
            return (s.Length, s[p..]);
        }
        int end = NextExtension(s, p);
        return (end, s[p..end]);
    }

    // Go: func nextExtension(s string, p int) int — finds the next extension within the string, searching for the
    // -<char>- pattern from position p.
    internal static int NextExtension(string s, int p)
    {
        for (int n = s.Length - 3; p < n;)
        {
            if (s[p] == '-')
            {
                if (s[p + 2] == '-')
                {
                    return p;
                }
                p += 3;
            }
            else
            {
                p++;
            }
        }
        return s.Length;
    }

    // Go: bytes.Compare(a, b) — -1, 0 or +1.
    private static int TagCompareSign(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => Math.Sign(a.SequenceCompareTo(b));
}
