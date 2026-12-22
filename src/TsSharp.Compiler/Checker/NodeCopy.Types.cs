// Ported from TypeScript v7.1.2: tsc/internal/checker/nodecopy.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of nodecopy.go are in the files the
// split plan (docs/CHECKER.md) assigns them to.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Evaluation;
using TsSharp.JsNum;
using TsSharp.Module;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.PseudoChecking;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

internal sealed partial class recoveryBoundary
{
    internal NodeBuilderContext ctx;
    internal bool hadError;
    internal List<Action> deferredReports; // Go: appended slice
    internal SymbolTracker oldTracker;
    internal List<TrackedSymbolArgs> oldTrackedSymbols; // Go: shared slice
    internal List<TrackedSymbolArgs> trackedSymbols; // Go: appended slice
    internal bool oldEncounteredError;
    internal int oldApproximateLength;
}

internal partial struct originalRecoveryScopeState
{
    internal int trackedSymbolsTop;
    internal int unreportedErrorsTop;
    internal bool hadError;
}

internal sealed partial class wrappingTracker
{
    internal SymbolTracker wrapped;
    internal recoveryBoundary bound;
}
