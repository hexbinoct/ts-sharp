// Ported from TypeScript v7.1.2: tsc/internal/checker/symboltracker.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.NodeBuilding;

namespace TsSharp.Checking;

public sealed partial class SymbolTrackerImpl : SymbolTracker
{
    internal NodeBuilderContext context;
    internal SymbolTracker inner;
    public bool DisableTrackSymbol;

    public bool TrackSymbol(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning)
    {
        if (!DisableTrackSymbol)
        {
            if (inner != null && inner.TrackSymbol(symbol, enclosingDeclaration, meaning))
            {
                onDiagnosticReported();
                return true;
            }
            // Skip recording type parameters as they dont contribute to late painted statements
            if ((symbol.Flags() & SymbolFlags.TypeParameter) == 0)
            {
                (context.trackedSymbols ??= new()).Add(new TrackedSymbolArgs { symbol = symbol, enclosingDeclaration = enclosingDeclaration, meaning = meaning });
            }
        }
        return false;
    }

    public void ReportInaccessibleThisError()
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportInaccessibleThisError();
    }

    public void ReportPrivateInBaseOfClassExpression(string propertyName)
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportPrivateInBaseOfClassExpression(propertyName);
    }

    public void ReportInaccessibleUniqueSymbolError()
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportInaccessibleUniqueSymbolError();
    }

    public void ReportCyclicStructureError()
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportCyclicStructureError();
    }

    public void ReportLikelyUnsafeImportRequiredError(string specifier, string symbolName)
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportLikelyUnsafeImportRequiredError(specifier, symbolName);
    }

    public void ReportTruncationError()
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportTruncationError();
    }

    public void ReportNonlocalAugmentation(SourceFile containingFile, Symbol parentSymbol, Symbol augmentingSymbol)
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportNonlocalAugmentation(containingFile, parentSymbol, augmentingSymbol);
    }

    public void ReportNonSerializableProperty(string propertyName)
    {
        onDiagnosticReported();
        if (inner == null)
        {
            return;
        }
        inner.ReportNonSerializableProperty(propertyName);
    }

    internal void onDiagnosticReported()
    {
        context.reportedDiagnostic = true;
    }

    public void ReportInferenceFallback(Node node)
    {
        if (inner == null)
        {
            return;
        }
        inner.ReportInferenceFallback(node);
    }

    public void PushErrorFallbackNode(Node node)
    {
        if (inner == null)
        {
            return;
        }
        inner.PushErrorFallbackNode(node);
    }

    public void PopErrorFallbackNode()
    {
        if (inner == null)
        {
            return;
        }
        inner.PopErrorFallbackNode();
    }
}

public static partial class CheckerUtil
{
    public static SymbolTrackerImpl NewSymbolTrackerImpl(NodeBuilderContext context, SymbolTracker tracker)
    {
        if (tracker != null)
        {
            while (true)
            {
                if (tracker is not SymbolTrackerImpl t)
                {
                    break;
                }
                tracker = t.inner;
            }
        }

        return new SymbolTrackerImpl { context = context, inner = tracker, DisableTrackSymbol = false };
    }
}
