// Ported from TypeScript v7.1.2: tsc/internal/checker/nodebuilder.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of nodebuilder.go are in the files the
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

public sealed partial class NodeBuilder
{
    internal List<NodeBuilderContext> ctxStack; // Go: appended slice
    internal Host host;
    internal NodeBuilderImpl impl;
    internal VerbosityContext verbosity; // nil for non-hover callers
}

public sealed partial class VerbosityContext
{
    public int Level; // 0 = default (no expansion), 1+ = expansion depth
    public int MaxTruncationLength; // 0 = use default
    public bool CanIncreaseVerbosity; // output: whether increasing Level would reveal more
    public bool Truncated; // output: whether output was truncated
}
