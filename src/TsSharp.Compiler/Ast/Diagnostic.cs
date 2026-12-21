// Ported from TypeScript v7.1.2: tsc/internal/ast/diagnostic.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.SpanMapping;
using TsSharp.TsPath;

namespace TsSharp.Ast;

// Inside `namespace TsSharp.Ast`, the simple name `Locale` would bind to the namespace TsSharp.Localization before any
// compilation-unit alias, so the alias is declared inside the namespace.
using Locale = TsSharp.Localization.Locale;

/// <summary>RepopulateDiagnosticKind indicates the kind of repopulation for a diagnostic chain entry.</summary>
public enum RepopulateDiagnosticKind
{
    RepopulateModeMismatch = 1,
    RepopulateModuleNotFound = 2,
}

/// <summary>
/// RepopulateDiagnosticInfo stores information needed to recompute a diagnostic chain entry during incremental builds
/// when the program state may have changed.
/// </summary>
public sealed class RepopulateDiagnosticInfo
{
    public RepopulateDiagnosticKind Kind;
    public string ModuleReference;
    public ModuleKind Mode; // Go: core.ResolutionMode
    public string PackageName;
}

// Diagnostic

public sealed class Diagnostic
{
    internal SourceFile file;
    internal TextRange loc;
    internal int code;
    internal Category category;
    // source, when non-empty, is a custom prefix (e.g. a content mapper's name) shown instead of "TS"
    // before the code. It marks the diagnostic as coming from an external source whose ranges point
    // into the file's original, untransformed text.
    internal string source = "";
    // Original message; may be null.
    internal Message message;
    // messageText is an already-localized message used when message is null, e.g. a diagnostic
    // deserialized from an external process that owns its own localization.
    internal string messageText = "";
    internal string messageKey = "";
    internal string[] messageArgs;
    internal List<Diagnostic> messageChain;
    internal List<Diagnostic> relatedInformation;
    internal bool reportsUnnecessary;
    internal bool reportsDeprecated;
    internal bool skippedOnNoEmit;
    internal RepopulateDiagnosticInfo repopulateInfo;

    public SourceFile File() => file;

    public int Pos() => loc.Pos;

    public int End() => loc.End;

    public int Len() => loc.Len;

    public TextRange Loc() => loc;

    public int Code() => code;

    public Category Category() => category;

    public string Source() => source;

    public string MessageText() => messageText;

    public string MessageKey() => messageKey;

    public string[] MessageArgs() => messageArgs;

    public List<Diagnostic> MessageChain() => messageChain;

    public List<Diagnostic> RelatedInformation() => relatedInformation;

    public bool ReportsUnnecessary() => reportsUnnecessary;

    public bool ReportsDeprecated() => reportsDeprecated;

    public bool SkippedOnNoEmit() => skippedOnNoEmit;

    public RepopulateDiagnosticInfo RepopulateInfo() => repopulateInfo;

    public void SetFile(SourceFile file) => this.file = file;

    public void SetLocation(TextRange loc) => this.loc = loc;

    public void SetCategory(Category category) => this.category = category;

    public void SetSkippedOnNoEmit() => skippedOnNoEmit = true;

    public void SetRepopulateInfo(RepopulateDiagnosticInfo info) => repopulateInfo = info;

    public Diagnostic SetExternalData(string source, string messageText)
    {
        this.source = source;
        this.messageText = messageText;
        return this;
    }

    public Diagnostic SetMessageChain(List<Diagnostic> messageChain)
    {
        this.messageChain = messageChain;
        return this;
    }

    public Diagnostic AddMessageChain(Diagnostic messageChain)
    {
        if (messageChain != null)
        {
            // Go: append (copy-on-grow semantics are irrelevant here since chains are not shared while being built)
            this.messageChain ??= [];
            this.messageChain.Add(messageChain);
        }
        return this;
    }

    public Diagnostic SetRelatedInfo(List<Diagnostic> relatedInformation)
    {
        this.relatedInformation = relatedInformation;
        return this;
    }

    public Diagnostic AddRelatedInfo(Diagnostic relatedInformation)
    {
        if (relatedInformation != null)
        {
            this.relatedInformation ??= [];
            this.relatedInformation.Add(relatedInformation);
        }
        return this;
    }

    /// <summary>Go: a shallow struct copy (slices are shared, as in Go).</summary>
    public Diagnostic Clone() => (Diagnostic)MemberwiseClone();

    public string Localize(Locale locale)
    {
        if (message == null && messageText != "")
        {
            return messageText;
        }
        return DiagnosticsUtil.Localize(locale, message, messageKey, displayMessageArgs());
    }

    /// <summary>For debugging only (Go: String()).</summary>
    public override string ToString()
    {
        if (message == null && messageText != "")
        {
            return messageText;
        }
        return DiagnosticsUtil.Localize(Locale.Default, message, messageKey, displayMessageArgs());
    }

    /// <summary>
    /// displayMessageArgs substitutes the original text for a complete alias span when a diagnostic argument exactly
    /// matches the virtual alias. Stored arguments remain unchanged for code fixes and serialization.
    /// </summary>
    internal string[] displayMessageArgs()
    {
        if (file == null || source != "")
        {
            return messageArgs;
        }
        var (segment, ok) = file.SpanMap().AliasForVirtualSpan(loc);
        if (!ok)
        {
            return messageArgs;
        }
        var virtualText = file.Text();
        var originalText = file.OriginalText();
        if (segment.VirtualStart < 0 || segment.VirtualEnd > virtualText.Length ||
            segment.OriginalStart < 0 || segment.OriginalEnd > originalText.Length)
        {
            return messageArgs;
        }
        var virtualName = virtualText[segment.VirtualStart..segment.VirtualEnd];
        var originalName = originalText[segment.OriginalStart..segment.OriginalEnd];
        string[] result = null;
        if (messageArgs != null)
        {
            for (var i = 0; i < messageArgs.Length; i++)
            {
                if (messageArgs[i] != virtualName)
                {
                    continue;
                }
                result ??= (string[])messageArgs.Clone();
                result[i] = originalName;
            }
        }
        if (result != null)
        {
            return result;
        }
        return messageArgs;
    }

    internal Message messageForIdentity() => message;
}

public static partial class AstUtil
{
    public static Diagnostic NewDiagnosticFromSerialized(
        SourceFile file,
        TextRange loc,
        int code,
        Category category,
        string messageKey,
        string[] messageArgs,
        List<Diagnostic> messageChain,
        List<Diagnostic> relatedInformation,
        bool reportsUnnecessary,
        bool reportsDeprecated,
        bool skippedOnNoEmit) => new()
        {
            file = file,
            loc = loc,
            code = code,
            category = category,
            messageKey = messageKey,
            messageArgs = messageArgs,
            messageChain = messageChain,
            relatedInformation = relatedInformation,
            reportsUnnecessary = reportsUnnecessary,
            reportsDeprecated = reportsDeprecated,
            skippedOnNoEmit = skippedOnNoEmit,
        };

    public static Diagnostic NewDiagnosticFromText(
        SourceFile file,
        TextRange loc,
        int code,
        Category category,
        string text,
        List<Diagnostic> messageChain,
        List<Diagnostic> relatedInformation,
        bool reportsUnnecessary,
        bool reportsDeprecated) => new()
        {
            file = file,
            loc = loc,
            code = code,
            category = category,
            message = DiagnosticsUtil.NewAdHocMessage(text),
            messageChain = messageChain,
            relatedInformation = relatedInformation,
            reportsUnnecessary = reportsUnnecessary,
            reportsDeprecated = reportsDeprecated,
        };

    public static Diagnostic NewDiagnostic(SourceFile file, TextRange loc, Message message, params ReadOnlySpan<object> args) => new()
    {
        file = file,
        loc = loc,
        code = message.Code(),
        category = message.Category(),
        message = message,
        messageKey = message.Key(),
        messageArgs = DiagnosticsUtil.StringifyArgs(args),
        reportsUnnecessary = message.ReportsUnnecessary(),
        reportsDeprecated = message.ReportsDeprecated(),
    };

    public static Diagnostic NewDiagnosticChain(Diagnostic chain, Message message, params ReadOnlySpan<object> args)
    {
        if (chain != null)
        {
            return NewDiagnostic(chain.file, chain.loc, message, args).AddMessageChain(chain).SetRelatedInfo(chain.relatedInformation);
        }
        return NewDiagnostic(null, default, message, args);
    }

    public static Diagnostic NewCompilerDiagnostic(Message message, params ReadOnlySpan<object> args) =>
        NewDiagnostic(null, CoreUtil.UndefinedTextRange(), message, args);

    /// <summary>
    /// NewExternalDiagnostic creates a diagnostic reported by an external source such as a content mapper. The message
    /// text is already localized (the external source owns localization) and the code is shown with the given source
    /// prefix (e.g. "vue") instead of "TS". The location refers to the file's original, untransformed content.
    /// </summary>
    public static Diagnostic NewExternalDiagnostic(SourceFile file, TextRange loc, string source, Category category, int code, string messageText) => new()
    {
        file = file,
        loc = loc,
        code = code,
        category = category,
        source = source,
        messageText = messageText,
    };

    internal static string getDiagnosticPath(Diagnostic d)
    {
        if (d.File() != null)
        {
            return d.File().FileName().AsString();
        }
        return "";
    }

    public static bool EqualDiagnostics(Diagnostic d1, Diagnostic d2)
    {
        if (d1 == d2)
        {
            return true;
        }
        return EqualDiagnosticsNoRelatedInfo(d1, d2) &&
            equalSlices(d1.RelatedInformation(), d2.RelatedInformation(), EqualDiagnostics);
    }

    public static bool EqualDiagnosticsNoRelatedInfo(Diagnostic d1, Diagnostic d2)
    {
        if (d1 == d2)
        {
            return true;
        }
        return getDiagnosticPath(d1) == getDiagnosticPath(d2) &&
            d1.Loc() == d2.Loc() &&
            d1.Code() == d2.Code() &&
            d1.Category() == d2.Category() &&
            d1.Source() == d2.Source() &&
            getDiagnosticMessageIdentity(d1) == getDiagnosticMessageIdentity(d2) &&
            equalStrings(d1.MessageArgs(), d2.MessageArgs()) &&
            equalSlices(d1.MessageChain(), d2.MessageChain(), equalMessageChain);
    }

    internal static string getDiagnosticMessageIdentity(Diagnostic diagnostic)
    {
        if (diagnostic.MessageText() != "")
        {
            return diagnostic.MessageText();
        }
        if (diagnostic.message != null && diagnostic.Code() == -1)
        {
            return diagnostic.message.ToString();
        }
        return diagnostic.MessageKey();
    }

    internal static bool equalMessageChain(Diagnostic c1, Diagnostic c2)
    {
        if (c1 == c2)
        {
            return true;
        }
        return c1.Code() == c2.Code() &&
            equalStrings(c1.MessageArgs(), c2.MessageArgs()) &&
            equalSlices(c1.MessageChain(), c2.MessageChain(), equalMessageChain);
    }

    internal static int compareMessageChainSize(List<Diagnostic> c1, List<Diagnostic> c2)
    {
        var c = len(c2) - len(c1);
        if (c != 0)
        {
            return c;
        }
        for (var i = 0; i < len(c1); i++)
        {
            c = compareMessageChainSize(c1[i].MessageChain(), c2[i].MessageChain());
            if (c != 0)
            {
                return c;
            }
        }
        return 0;
    }

    internal static int compareMessageChainContent(List<Diagnostic> c1, List<Diagnostic> c2)
    {
        for (var i = 0; i < len(c1); i++)
        {
            var c = compareStringSlices(c1[i].MessageArgs(), c2[i].MessageArgs());
            if (c != 0)
            {
                return c;
            }
            if (c1[i].MessageChain() != null)
            {
                c = compareMessageChainContent(c1[i].MessageChain(), c2[i].MessageChain());
                if (c != 0)
                {
                    return c;
                }
            }
        }
        return 0;
    }

    internal static int compareRelatedInfo(List<Diagnostic> r1, List<Diagnostic> r2)
    {
        var c = len(r2) - len(r1);
        if (c != 0)
        {
            return c;
        }
        for (var i = 0; i < len(r1); i++)
        {
            c = CompareDiagnostics(r1[i], r2[i]);
            if (c != 0)
            {
                return c;
            }
        }
        return 0;
    }

    public static int CompareDiagnostics(Diagnostic d1, Diagnostic d2)
    {
        if (d1 == d2)
        {
            return 0;
        }
        var c = compareStringsGo(getDiagnosticPath(d1), getDiagnosticPath(d2));
        if (c != 0)
        {
            return c;
        }
        c = d1.Loc().Pos - d2.Loc().Pos;
        if (c != 0)
        {
            return c;
        }
        c = d1.Loc().End - d2.Loc().End;
        if (c != 0)
        {
            return c;
        }
        c = d1.Code() - d2.Code();
        if (c != 0)
        {
            return c;
        }
        c = (int)d1.Category() - (int)d2.Category();
        if (c != 0)
        {
            return c;
        }
        c = compareStringsGo(d1.Source(), d2.Source());
        if (c != 0)
        {
            return c;
        }
        c = compareStringsGo(getDiagnosticMessageIdentity(d1), getDiagnosticMessageIdentity(d2));
        if (c != 0)
        {
            return c;
        }
        c = compareStringSlices(d1.MessageArgs(), d2.MessageArgs());
        if (c != 0)
        {
            return c;
        }
        c = compareMessageChainSize(d1.MessageChain(), d2.MessageChain());
        if (c != 0)
        {
            return c;
        }
        c = compareMessageChainContent(d1.MessageChain(), d2.MessageChain());
        if (c != 0)
        {
            return c;
        }
        return compareRelatedInfo(d1.RelatedInformation(), d2.RelatedInformation());
    }

    private static int len<T>(List<T> list) => list == null ? 0 : list.Count;

    private static bool equalSlices(List<Diagnostic> a, List<Diagnostic> b, Func<Diagnostic, Diagnostic, bool> eq)
    {
        // Go: slices.EqualFunc
        if (len(a) != len(b))
        {
            return false;
        }
        for (var i = 0; i < len(a); i++)
        {
            if (!eq(a[i], b[i]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool equalStrings(string[] a, string[] b)
    {
        // Go: slices.Equal
        var la = a == null ? 0 : a.Length;
        var lb = b == null ? 0 : b.Length;
        if (la != lb)
        {
            return false;
        }
        for (var i = 0; i < la; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }

    private static int compareStringSlices(string[] a, string[] b)
    {
        // Go: slices.Compare (element-wise strings.Compare, then length)
        var la = a == null ? 0 : a.Length;
        var lb = b == null ? 0 : b.Length;
        for (var i = 0; i < la && i < lb; i++)
        {
            var c = compareStringsGo(a[i], b[i]);
            if (c != 0)
            {
                return c;
            }
        }
        if (la < lb)
        {
            return -1;
        }
        if (la > lb)
        {
            return 1;
        }
        return 0;
    }

    /// <summary>
    /// Go strings.Compare orders by UTF-8 bytes, i.e. by code point. UTF-16 ordinal order differs only between
    /// surrogates (U+D800–U+DFFF) and U+E000–U+FFFF, so those are remapped before comparing code units.
    /// (Equivalent of StringUtil.CompareCodePoints from the stringutil lane; local to avoid a shim.)
    /// </summary>
    internal static int compareStringsGo(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        for (var i = 0; i < n; i++)
        {
            var ca = a[i];
            var cb = b[i];
            if (ca != cb)
            {
                return fixupForCodePointOrder(ca) < fixupForCodePointOrder(cb) ? -1 : 1;
            }
        }
        return a.Length < b.Length ? -1 : a.Length > b.Length ? 1 : 0;
    }

    private static int fixupForCodePointOrder(char c) => c >= 0xE000 ? c - 0x800 : c >= 0xD800 ? c + 0x2000 : c;
}

public sealed class DiagnosticsCollection
{
    private readonly Lock mu = new();
    private int count;
    private Dictionary<PathKey, List<Diagnostic>> fileDiagnostics;
    private readonly Set<PathKey> fileDiagnosticsSorted = new();
    private List<Diagnostic> nonFileDiagnostics;
    private bool nonFileDiagnosticsSorted;
    private Dictionary<diagnosticLocationKey, Diagnostic> diagnosticIndex;
    private Dictionary<diagnosticLocationKey, List<Diagnostic>> diagnosticCollisions;

    public Diagnostic Add(Diagnostic diagnostic)
    {
        lock (mu)
        {
            var key = getDiagnosticLocationKey(diagnostic);
            Diagnostic existing = null;
            if (diagnosticIndex != null && diagnosticIndex.TryGetValue(key, out existing) && existing != null)
            {
                if (AstUtil.EqualDiagnostics(existing, diagnostic))
                {
                    return existing;
                }
                if (diagnosticCollisions != null && diagnosticCollisions.TryGetValue(key, out var collisions))
                {
                    foreach (var collision in collisions)
                    {
                        if (AstUtil.EqualDiagnostics(collision, diagnostic))
                        {
                            return collision;
                        }
                    }
                }
            }
            diagnosticIndex ??= [];
            if (existing == null)
            {
                diagnosticIndex[key] = diagnostic;
            }
            else
            {
                diagnosticCollisions ??= [];
                if (!diagnosticCollisions.TryGetValue(key, out var list))
                {
                    diagnosticCollisions[key] = list = [];
                }
                list.Add(diagnostic);
            }

            count++;

            if (diagnostic.File() != null)
            {
                var path = diagnostic.File().PathKey();
                fileDiagnostics ??= [];
                if (!fileDiagnostics.TryGetValue(path, out var list))
                {
                    fileDiagnostics[path] = list = [];
                }
                list.Add(diagnostic);
                fileDiagnosticsSorted.Delete(path);
            }
            else
            {
                nonFileDiagnostics ??= [];
                nonFileDiagnostics.Add(diagnostic);
                nonFileDiagnosticsSorted = false;
            }
            return diagnostic;
        }
    }

    private readonly record struct diagnosticLocationKey(PathKey path, TextRange loc, int code);

    private static diagnosticLocationKey getDiagnosticLocationKey(Diagnostic diagnostic)
    {
        PathKey path = default;
        if (diagnostic.File() != null)
        {
            path = diagnostic.File().PathKey();
        }
        return new diagnosticLocationKey(path, diagnostic.Loc(), diagnostic.Code());
    }

    public Diagnostic Lookup(Diagnostic diagnostic)
    {
        lock (mu)
        {
            Diagnostic[] diagnostics;
            if (diagnostic.File() != null)
            {
                diagnostics = getDiagnosticsForFileLocked(diagnostic.File());
            }
            else
            {
                diagnostics = getGlobalDiagnosticsLocked();
            }
            // Go: slices.BinarySearchFunc (first index where cmp >= 0)
            int lo = 0, hi = diagnostics.Length;
            while (lo < hi)
            {
                var mid = (int)((uint)(lo + hi) >> 1);
                if (AstUtil.CompareDiagnostics(diagnostics[mid], diagnostic) < 0)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            if (lo < diagnostics.Length && AstUtil.CompareDiagnostics(diagnostics[lo], diagnostic) == 0)
            {
                return diagnostics[lo];
            }
            return null;
        }
    }

    public Diagnostic[] GetGlobalDiagnostics()
    {
        lock (mu)
        {
            return getGlobalDiagnosticsLocked();
        }
    }

    private Diagnostic[] getGlobalDiagnosticsLocked()
    {
        if (nonFileDiagnostics == null)
        {
            return [];
        }
        if (!nonFileDiagnosticsSorted)
        {
            GoSort.SortStableFunc(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(nonFileDiagnostics), AstUtil.CompareDiagnostics);
            nonFileDiagnosticsSorted = true;
        }
        return nonFileDiagnostics.ToArray();
    }

    public Diagnostic[] GetDiagnosticsForFile(SourceFile file)
    {
        lock (mu)
        {
            return getDiagnosticsForFileLocked(file);
        }
    }

    private Diagnostic[] getDiagnosticsForFileLocked(SourceFile file)
    {
        var path = file.PathKey();
        List<Diagnostic> list = null;
        fileDiagnostics?.TryGetValue(path, out list);
        if (!fileDiagnosticsSorted.Has(path))
        {
            if (list != null)
            {
                GoSort.SortStableFunc(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list), AstUtil.CompareDiagnostics);
            }
            fileDiagnosticsSorted.Add(path);
        }
        return list == null ? [] : list.ToArray();
    }

    public Diagnostic[] GetDiagnostics()
    {
        lock (mu)
        {
            var diagnostics = new List<Diagnostic>(count);
            if (nonFileDiagnostics != null)
            {
                diagnostics.AddRange(nonFileDiagnostics);
            }
            if (fileDiagnostics != null)
            {
                // Go ranges over a map (random order) and then sorts; any enumeration order gives the same result
                // after sorting, up to elements that compare equal.
                foreach (var diags in fileDiagnostics.Values)
                {
                    diagnostics.AddRange(diags);
                }
            }
            var result = diagnostics.ToArray();
            GoSort.SortFunc<Diagnostic>(result, AstUtil.CompareDiagnostics);
            return result;
        }
    }
}
