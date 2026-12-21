// Ported from TypeScript v7.1.2: tsc/internal/checker/flow.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of flow.go are in the files the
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

public partial struct FlowType
{
    internal Type t;
    internal bool incomplete;
}

public partial struct SharedFlow
{
    internal FlowNode flow;
    internal FlowType flowType;
}

public sealed partial class FlowState
{
    internal Node reference;
    internal Type declaredType;
    internal Type initialType;
    internal Node flowContainer;
    internal CacheHashKey refKey;
    internal int depth;
    internal int sharedFlowStart;
    internal List<FlowReduceLabelData> reduceLabels; // Go: appended slice
    internal FlowState next;
}

//   var Dictionary<string, TypeFacts> typeofNEFacts

//   var CacheHashKey nonDottedNameCacheKey
