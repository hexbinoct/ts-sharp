// Ported from github.com/peter-evans/patience v0.3.0 (patience.go, lcs.go, unified.go, format.go), used by
// TypeScript v7.1.2 tsc/internal/testutil/baseline/baseline.go (DiffText).
// Copyright (c) 2022 Peter Evans. Licensed under the MIT License.
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Core;

namespace TsSharp.Baselines.TsBaseline;

/// <summary>The Patience Diff algorithm, as the Go baselines use it.</summary>
public static class Patience
{
    public enum DiffType : sbyte
    {
        Delete = -1,
        Equal = 0,
        Insert = 1,
    }

    public readonly record struct DiffLine(string Text, DiffType Type);

    private static List<DiffLine> ToDiffLines(ReadOnlySpan<string> a, DiffType t)
    {
        var diffs = new List<DiffLine>(a.Length);
        foreach (string l in a) diffs.Add(new DiffLine(l, t));
        return diffs;
    }

    private static (List<string> elements, List<int> indices) UniqueElements(ReadOnlySpan<string> a)
    {
        var m = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string e in a) m[e] = m.GetValueOrDefault(e) + 1;
        var elements = new List<string>();
        var indices = new List<int>();
        for (int i = 0; i < a.Length; i++)
        {
            if (m[a[i]] == 1)
            {
                elements.Add(a[i]);
                indices.Add(i);
            }
        }
        return (elements, indices);
    }

    /// <summary>patience.go: Diff.</summary>
    public static List<DiffLine> Diff(ReadOnlySpan<string> a, ReadOnlySpan<string> b)
    {
        if (a.Length == 0 && b.Length == 0) return [];
        if (a.Length == 0) return ToDiffLines(b, DiffType.Insert);
        if (b.Length == 0) return ToDiffLines(a, DiffType.Delete);

        // Find equal elements at the head of slices a and b.
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        if (i > 0)
        {
            var head = ToDiffLines(a[..i], DiffType.Equal);
            head.AddRange(Diff(a[i..], b[i..]));
            return head;
        }

        // Find equal elements at the tail of slices a and b.
        int j = 0;
        while (j < a.Length && j < b.Length && a[a.Length - 1 - j] == b[b.Length - 1 - j]) j++;
        if (j > 0)
        {
            var body = Diff(a[..(a.Length - j)], b[..(b.Length - j)]);
            body.AddRange(ToDiffLines(a[(a.Length - j)..], DiffType.Equal));
            return body;
        }

        // Find the longest common subsequence of unique elements in a and b.
        var (ua, idxa) = UniqueElements(a);
        var (ub, idxb) = UniqueElements(b);
        var lcs = LCS(ua, ub);

        // If the LCS is empty, the diff is all deletions and insertions.
        if (lcs.Count == 0)
        {
            var all = ToDiffLines(a, DiffType.Delete);
            all.AddRange(ToDiffLines(b, DiffType.Insert));
            return all;
        }

        // Lookup the original indices of slices a and b.
        for (int k = 0; k < lcs.Count; k++) lcs[k] = (idxa[lcs[k].A], idxb[lcs[k].B]);

        var diffs = new List<DiffLine>();
        int ga = 0, gb = 0;
        foreach (var (ia, ib) in lcs)
        {
            // Diff the gaps between the lcs elements.
            diffs.AddRange(Diff(a[ga..ia], b[gb..ib]));
            // Append the LCS elements to the diff.
            diffs.Add(new DiffLine(a[ia], DiffType.Equal));
            ga = ia + 1;
            gb = ib + 1;
        }
        // Diff the remaining elements of a and b after the final LCS element.
        diffs.AddRange(Diff(a[ga..], b[gb..]));
        return diffs;
    }

    /// <summary>lcs.go: LCS.</summary>
    private static List<(int A, int B)> LCS(List<string> a, List<string> b)
    {
        var lcs = new int[a.Count + 1, b.Count + 1];
        for (int i = 1; i <= a.Count; i++)
        {
            for (int j = 1; j <= b.Count; j++)
            {
                lcs[i, j] = a[i - 1] == b[j - 1] ? lcs[i - 1, j - 1] + 1 : Math.Max(lcs[i - 1, j], lcs[i, j - 1]);
            }
        }
        int x = a.Count, y = b.Count;
        var s = new List<(int, int)>(lcs[x, y]);
        while (x > 0 && y > 0)
        {
            if (a[x - 1] == b[y - 1])
            {
                s.Add((x - 1, y - 1));
                x--;
                y--;
            }
            else if (lcs[x - 1, y] > lcs[x, y - 1])
            {
                x--;
            }
            else
            {
                y--;
            }
        }
        s.Reverse();
        return s;
    }

    private sealed class Hunk
    {
        public List<DiffLine> Diffs = [];
        public int SrcStart;
        public int SrcLines;
        public int DstStart;
        public int DstLines;
    }

    /// <summary>unified.go: makeHunks.</summary>
    private static List<Hunk>? MakeHunks(List<DiffLine> diffs, int precontext, int postcontext)
    {
        if (diffs.Count == 0) return null;
        var hunks = new List<Hunk>();

        void UpdateHunks(Hunk block, bool lastBlock)
        {
            int curHunk = hunks.Count - 1;
            if (block.Diffs[0].Type == DiffType.Equal)
            {
                // Unmodified block.
                if (hunks.Count == 0)
                {
                    // Start a new hunk with the tail of the block.
                    int ctxLen = Math.Min(precontext, block.Diffs.Count);
                    hunks.Add(new Hunk
                    {
                        Diffs = block.Diffs.GetRange(block.Diffs.Count - ctxLen, ctxLen),
                        SrcStart = block.Diffs.Count - ctxLen + block.SrcStart,
                        SrcLines = ctxLen,
                        DstStart = block.Diffs.Count - ctxLen + block.DstStart,
                        DstLines = ctxLen,
                    });
                }
                else
                {
                    // Update the current hunk.
                    int maxNonContext = lastBlock ? postcontext : precontext + postcontext;
                    if (block.Diffs.Count <= maxNonContext)
                    {
                        // Block is small enough to be appended to the current hunk.
                        hunks[curHunk].Diffs.AddRange(block.Diffs);
                        hunks[curHunk].SrcLines += block.Diffs.Count;
                        hunks[curHunk].DstLines += block.Diffs.Count;
                    }
                    else
                    {
                        // Append the head of the block to the current hunk.
                        hunks[curHunk].Diffs.AddRange(block.Diffs.GetRange(0, postcontext));
                        hunks[curHunk].SrcLines += postcontext;
                        hunks[curHunk].DstLines += postcontext;
                        if (!lastBlock)
                        {
                            // Start a new hunk with the tail of the block.
                            hunks.Add(new Hunk
                            {
                                Diffs = block.Diffs.GetRange(block.Diffs.Count - precontext, precontext),
                                SrcStart = block.Diffs.Count - precontext + block.SrcStart,
                                SrcLines = precontext,
                                DstStart = block.Diffs.Count - precontext + block.DstStart,
                                DstLines = precontext,
                            });
                        }
                    }
                    // Update starting line numbers if the current hunk had no source or destination diff.
                    if (hunks[curHunk].SrcStart == 0) hunks[curHunk].SrcStart = block.SrcStart;
                    if (hunks[curHunk].DstStart == 0) hunks[curHunk].DstStart = block.DstStart;
                }
            }
            else
            {
                // Modified block.
                if (hunks.Count > 0)
                {
                    hunks[curHunk].Diffs.AddRange(block.Diffs);
                    hunks[curHunk].SrcLines += block.SrcLines;
                    hunks[curHunk].DstLines += block.DstLines;
                }
                else
                {
                    hunks.Add(new Hunk
                    {
                        Diffs = [.. block.Diffs],
                        SrcStart = block.SrcStart,
                        SrcLines = block.SrcLines,
                        DstStart = block.DstStart,
                        DstLines = block.DstLines,
                    });
                }
            }
        }

        // Aggregate blocks of modified and unmodified diff lines, creating or updating hunks after each block.
        var block = new Hunk();
        int modifiedLines = 0;
        int srcLineNum = 0, dstLineNum = 0;
        foreach (DiffLine l in diffs)
        {
            if (block.Diffs.Count == 0 ||
                block.Diffs[0].Type == l.Type ||
                (block.Diffs[0].Type != l.Type && block.Diffs[0].Type != DiffType.Equal && l.Type != DiffType.Equal))
            {
                block.Diffs.Add(l);
            }
            else
            {
                UpdateHunks(block, false);
                block = new Hunk { Diffs = [l] };
            }
            switch (l.Type)
            {
                case DiffType.Delete:
                    srcLineNum++;
                    block.SrcLines++;
                    modifiedLines++;
                    break;
                case DiffType.Insert:
                    dstLineNum++;
                    block.DstLines++;
                    modifiedLines++;
                    break;
                case DiffType.Equal:
                    srcLineNum++;
                    dstLineNum++;
                    block.SrcLines++;
                    block.DstLines++;
                    break;
            }
            if (block.SrcStart == 0 && (l.Type == DiffType.Equal || l.Type == DiffType.Delete)) block.SrcStart = srcLineNum;
            if (block.DstStart == 0 && (l.Type == DiffType.Equal || l.Type == DiffType.Insert)) block.DstStart = dstLineNum;
        }
        UpdateHunks(block, true);

        // Return no hunks if the diffs contain only equal lines.
        return modifiedLines == 0 ? null : hunks;
    }

    private static string TypeSymbol(DiffType t) => t switch
    {
        DiffType.Equal => " ",
        DiffType.Insert => "+",
        DiffType.Delete => "-",
        _ => throw new InvalidOperationException("unknown DiffType"),
    };

    /// <summary>format.go: UnifiedDiffTextWithOptions.</summary>
    public static string UnifiedDiffTextWithOptions(List<DiffLine> diffs, int precontext, int postcontext, string srcHeader, string dstHeader)
    {
        var hunks = MakeHunks(diffs, precontext, postcontext);
        var s = new List<string>();
        if (srcHeader.Length > 0) s.Add("--- " + srcHeader);
        if (dstHeader.Length > 0) s.Add("+++ " + dstHeader);
        foreach (Hunk h in hunks ?? [])
        {
            s.Add(string.Create(CultureInfo.InvariantCulture, $"@@ -{h.SrcStart},{h.SrcLines} +{h.DstStart},{h.DstLines} @@"));
            foreach (DiffLine l in h.Diffs)
            {
                s.Add(l.Type == DiffType.Equal && l.Text.Length == 0 ? "" : TypeSymbol(l.Type) + l.Text);
            }
        }
        return string.Join("\n", s);
    }

    /// <summary>baseline.go: DiffText.</summary>
    public static string DiffText(string oldName, string newName, string expected, string actual)
    {
        var lines = Diff(StringUtil.SplitLines(expected), StringUtil.SplitLines(actual));
        return UnifiedDiffTextWithOptions(lines, 3, 3, oldName, newName);
    }
}
