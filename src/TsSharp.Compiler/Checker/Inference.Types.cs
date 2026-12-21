// Ported from TypeScript v7.1.2: tsc/internal/checker/inference.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of inference.go are in the files the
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

public partial struct InferenceKey
{
    internal TypeId source;
    internal TypeId target;
    internal InferencePriority priority;
    internal bool contravariant;
    internal bool bivariant;
}

public sealed partial class InferenceState
{
    internal InferenceInfo[] inferences;
    internal Type originalSource;
    internal Type originalTarget;
    internal InferencePriority priority;
    internal InferencePriority inferencePriority;
    internal bool contravariant;
    internal bool bivariant;
    internal ExpandingFlags expandingFlags;
    internal Type propagationType;
    internal clearableMap<InferencePriority> visited;
    internal List<Type> sourceStack; // Go: appended slice
    internal List<Type> targetStack; // Go: appended slice
    internal InferenceState next;
}
