// TEMPORARY SHIMS for the ast/diagnostics lane. The real ports of tsc/internal/core live in the core lane and
// replace this file at merge. Only the members the ast package uses are declared here, mirroring the Go names.
using System;
using System.Collections.Generic;

namespace TsSharp.Core
{
    /// <summary>shim: core/text.go TextRange</summary>
    public readonly struct TextRange : IEquatable<TextRange>
    {
        private readonly int pos;
        private readonly int end;

        internal TextRange(int pos, int end)
        {
            this.pos = pos;
            this.end = end;
        }

        public int Pos() => pos;

        public int End() => end;

        public int Len() => end - pos;

        public bool IsValid() => pos >= 0 || end >= 0;

        public bool Contains(int pos) => pos >= this.pos && pos < end;

        public bool ContainsInclusive(int pos) => pos >= this.pos && pos <= end;

        public TextRange WithPos(int pos) => new(pos, end);

        public TextRange WithEnd(int end) => new(pos, end);

        public bool Equals(TextRange other) => pos == other.pos && end == other.end;

        public override bool Equals(object? obj) => obj is TextRange other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(pos, end);

        public static bool operator ==(TextRange left, TextRange right) => left.Equals(right);

        public static bool operator !=(TextRange left, TextRange right) => !left.Equals(right);
    }

    /// <summary>shim: core/tristate.go</summary>
    public enum Tristate : byte
    {
        TSUnknown = 0,
        TSFalse = 1,
        TSTrue = 2,
    }

    /// <summary>shim: core/languagevariant.go</summary>
    public enum LanguageVariant
    {
        Standard = 0,
        JSX = 1,
    }

    /// <summary>shim: core/scriptkind.go</summary>
    public enum ScriptKind
    {
        Unknown = 0,
        JS = 1,
        JSX = 2,
        TS = 3,
        TSX = 4,
        JSON = 6,
    }

    /// <summary>shim: core/options_generated.go ModuleKind (Go's ResolutionMode is an alias of ModuleKind)</summary>
    public enum ModuleKind
    {
        None = 0,
        CommonJS = 1,
        AMD = 2,
        UMD = 3,
        System = 4,
        ES2015 = 5,
        ES2020 = 6,
        ES2022 = 7,
        ESNext = 99,
        Node16 = 100,
        Node18 = 101,
        Node20 = 102,
        NodeNext = 199,
        Preserve = 200,
    }

    /// <summary>shim: core/options_generated.go ModuleDetectionKind</summary>
    public enum ModuleDetectionKind
    {
        None = 0,
        Auto = 1,
        Legacy = 2,
        Force = 3,
    }

    /// <summary>shim: core/options_generated.go JsxEmit</summary>
    public enum JsxEmit
    {
        None = 0,
        Preserve = 1,
        React = 2,
        ReactNative = 3,
        ReactJSX = 4,
        ReactJSXDev = 5,
    }

    /// <summary>shim: core/pattern.go Pattern</summary>
    public struct Pattern
    {
        public string Text;
        public int StarIndex; // -1 for exact match
    }

    /// <summary>shim: core/compileroptions.go CompilerOptions (only the members ast uses)</summary>
    public sealed partial class CompilerOptions
    {
        public JsxEmit Jsx;

        public ModuleKind GetEmitModuleKind() =>
            throw new NotImplementedException("port: core/compileroptions.go:GetEmitModuleKind (shim)");

        public ModuleDetectionKind GetEmitModuleDetectionKind() =>
            throw new NotImplementedException("port: core/compileroptions.go:GetEmitModuleDetectionKind (shim)");
    }

    /// <summary>shim: package-level functions/constants of tsc/internal/core</summary>
    public static partial class CoreUtil
    {
        // core/linkstore.go
        public const int LinkPageShift = 8;
        public const int LinkPageSize = 1 << LinkPageShift;

        // core/compileroptions.go: ResolutionMode = ModuleKind
        public const ModuleKind ResolutionModeNone = ModuleKind.None;
        public const ModuleKind ResolutionModeCommonJS = ModuleKind.CommonJS;
        public const ModuleKind ResolutionModeESM = ModuleKind.ESNext;

        public static TextRange NewTextRange(int pos, int end) => new(pos, end);

        public static TextRange UndefinedTextRange() => new(-1, -1);

        /// <summary>shim: core/core.go ComputeECMALineStarts (Go returns ECMALineStarts = []TextPos).</summary>
        public static int[] ComputeECMALineStarts(string text)
        {
            var result = new List<int>();
            var pos = 0;
            var lineStart = 0;
            while (pos < text.Length)
            {
                var ch = text[pos];
                pos++;
                switch (ch)
                {
                    case '\r':
                        if (pos < text.Length && text[pos] == '\n') pos++;
                        goto case '\n';
                    case '\n':
                    case '\u2028':
                    case '\u2029':
                        result.Add(lineStart);
                        lineStart = pos;
                        break;
                }
            }
            result.Add(lineStart);
            return result.ToArray();
        }
    }
}

namespace TsSharp.Collections
{
    /// <summary>shim: collections/set.go Set[T] (Go zero value is usable; here construct with new()).</summary>
    public sealed class Set<T> where T : notnull
    {
        private readonly HashSet<T> _set = [];

        public void Add(T value) => _set.Add(value);

        public bool Has(T value) => _set.Contains(value);

        public void Delete(T value) => _set.Remove(value);

        public int Len() => _set.Count;
    }
}

namespace TsSharp.TsPath
{
    /// <summary>shim: tspath/pathkey.go PathKey (Go: type PathKey string)</summary>
    public readonly record struct PathKey(string Value)
    {
        public override string ToString() => Value ?? "";
    }

    /// <summary>shim: tspath/rooted_path.go RootedFilePath</summary>
    public readonly struct RootedFilePath : IEquatable<RootedFilePath>
    {
        private readonly string value;

        internal RootedFilePath(string value) => this.value = value;

        public string AsString() => value ?? "";

        public bool IsDeclarationFile() =>
            throw new NotImplementedException("port: tspath/rooted_path.go:IsDeclarationFile (shim)");

        public bool ExtensionIsOneOf(ReadOnlySpan<string> extensions)
        {
            foreach (var ext in extensions)
            {
                if (AsString().EndsWith(ext, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        public bool Equals(RootedFilePath other) => string.Equals(value, other.value, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is RootedFilePath other && Equals(other);

        public override int GetHashCode() => (value ?? "").GetHashCode(StringComparison.Ordinal);

        public static bool operator ==(RootedFilePath left, RootedFilePath right) => left.Equals(right);

        public static bool operator !=(RootedFilePath left, RootedFilePath right) => !left.Equals(right);
    }

    /// <summary>shim: tspath/rooted_path.go RootedDirectoryPath</summary>
    public readonly struct RootedDirectoryPath
    {
        private readonly string value;

        internal RootedDirectoryPath(string value) => this.value = value;

        public string AsString() => value ?? "";
    }

    /// <summary>shim: package-level constants/functions of tsc/internal/tspath</summary>
    public static partial class TsPathUtil
    {
        public const string ExtensionMjs = ".mjs";
        public const string ExtensionMts = ".mts";
        public const string ExtensionCjs = ".cjs";
        public const string ExtensionCts = ".cts";
    }
}

namespace TsSharp.SpanMap
{
    /// <summary>shim: spanmap/spanmap.go SpanMap (content mappers are not ported yet).</summary>
    public sealed class SpanMap
    {
    }

    /// <summary>shim: spanmap/spanmap.go AliasSegment</summary>
    public struct AliasSegment
    {
        public int VirtualStart;
        public int VirtualEnd;
        public int OriginalStart;
        public int OriginalEnd;
    }

    public static class SpanMapExtensions
    {
        /// <summary>shim: Go's (*SpanMap).AliasForVirtualSpan is nil-receiver safe (a nil map has no aliases).</summary>
        public static (AliasSegment segment, bool ok) AliasForVirtualSpan(this SpanMap? m, Core.TextRange loc)
        {
            if (m == null) return (default, false);
            throw new NotImplementedException("port: spanmap/spanmap.go:AliasForVirtualSpan (shim)");
        }
    }
}

namespace TsSharp.Core
{
    /// <summary>
    /// shim: ports of Go's slices.SortFunc / slices.SortStableFunc (PORTING.md: GoSort). This shim uses a stable
    /// merge sort for both; for SortStableFunc that is exactly Go's result (a stable sort's output is unique), for
    /// SortFunc it differs from pdqsort only in the order of elements that compare equal.
    /// </summary>
    public static class GoSort
    {
        public static void SortStableFunc<T>(System.Span<T> s, System.Comparison<T> cmp)
        {
            if (s.Length < 2) return;
            var tmp = new T[s.Length];
            MergeSort(s, tmp, cmp);
        }

        public static void SortFunc<T>(System.Span<T> s, System.Comparison<T> cmp) => SortStableFunc(s, cmp);

        private static void MergeSort<T>(System.Span<T> s, System.Span<T> tmp, System.Comparison<T> cmp)
        {
            if (s.Length < 2) return;
            var mid = s.Length / 2;
            MergeSort(s[..mid], tmp[..mid], cmp);
            MergeSort(s[mid..], tmp[mid..], cmp);
            int i = 0, j = mid, k = 0;
            while (i < mid && j < s.Length) tmp[k++] = cmp(s[j], s[i]) < 0 ? s[j++] : s[i++];
            while (i < mid) tmp[k++] = s[i++];
            while (j < s.Length) tmp[k++] = s[j++];
            tmp[..s.Length].CopyTo(s);
        }
    }
}
