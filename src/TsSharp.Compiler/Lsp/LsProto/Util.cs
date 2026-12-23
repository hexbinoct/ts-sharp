// Ported from TypeScript v7.1.2: tsc/internal/lsp/lsproto/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace TsSharp.Lsp.LsProto;

public readonly partial struct StringOrMarkupContent
{
    /// <summary>
    /// AsString returns the plain text of a StringOrMarkupContent, reading the MarkupContent value when the message is
    /// not a plain string.
    /// </summary>
    public string AsString() => String ?? MarkupContent?.Value ?? "";
}

public readonly partial struct IntegerOrString
{
    public string AsString() => String ?? (Integer ?? -1).ToString(CultureInfo.InvariantCulture);
}

public sealed partial class Diagnostic
{
    /// <summary>For Go's nil <c>Code</c>, on which this panics, the code here is "-1".</summary>
    public string AsString() =>
        $"{CodeText} ({Range.Start.Line}:{Range.Start.Character}-{Range.End.Line}:{Range.End.Character}): {Message.AsString()}";

    public string CodeAsString() => $"Code({CodeText})";

    private string CodeText => Code.GetValueOrDefault().AsString();
}

public static partial class LsProtoUtil
{
    /// <summary>
    /// Implements a cmp.Compare like function for two Position:
    /// ComparePositions(pos, other) == cmp.Compare(pos, other)
    /// </summary>
    public static int ComparePositions(Position pos, Position other) => pos.Compare(other);

    /// <summary>
    /// Implements a cmp.Compare like function for two Range: CompareRanges(lsRange, other) == cmp.Compare(lsRange, other).
    /// Range.Start is compared before Range.End.
    /// </summary>
    public static int CompareRanges(Range lsRange, Range other) => lsRange.Compare(other);

    private static bool DiagnosticExistsInSlice(Diagnostic elem, Diagnostic[] diags) => Array.Exists(diags, diag => DiagnosticsEqual(elem, diag));

    private static bool DiagnosticsEqual(Diagnostic diag1, Diagnostic diag2) =>
        DiagnosticCodesEqual(diag1.Code.GetValueOrDefault(), diag2.Code.GetValueOrDefault())
        && DiagnosticMessagesEqual(diag1.Message, diag2.Message)
        && diag1.Range == diag2.Range;

    private static bool DiagnosticCodesEqual(IntegerOrString code1, IntegerOrString code2) => (code1, code2) switch
    {
        ({ String: { } s1 }, { String: { } s2 }) => s1 == s2,
        ({ Integer: { } i1 }, { Integer: { } i2 }) => i1 == i2,
        _ => false,
    };

    private static bool DiagnosticMessagesEqual(StringOrMarkupContent message1, StringOrMarkupContent message2) => (message1, message2) switch
    {
        ({ String: { } s1 }, { String: { } s2 }) => s1 == s2,
        ({ MarkupContent: { } m1 }, { MarkupContent: { } m2 }) => m1.Kind == m2.Kind && m1.Value == m2.Value,
        _ => false,
    };

    public static (Diagnostic[] missingFromList1, Diagnostic[] missingFromList2) CompareDiagnostics(Diagnostic[] list1, Diagnostic[] list2)
    {
        var missingFromList1 = new List<Diagnostic>();
        var missingFromList2 = new List<Diagnostic>();
        foreach (Diagnostic elem in list1)
        {
            if (!DiagnosticExistsInSlice(elem, list2))
            {
                missingFromList2.Add(elem);
            }
        }
        foreach (Diagnostic elem in list2)
        {
            if (!DiagnosticExistsInSlice(elem, list1))
            {
                missingFromList1.Add(elem);
            }
        }
        return ([.. missingFromList1], [.. missingFromList2]);
    }
}
