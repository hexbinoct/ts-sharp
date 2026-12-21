// Ported from TypeScript v7.1.2: tsc/internal/checker/symbolaccessibility.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of symbolaccessibility.go are in the files the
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

internal sealed partial class externalModuleContainerIndex
{
    internal bool complete;
    internal Dictionary<Symbol, Symbol[]> containersByTarget;
    internal Dictionary<Symbol, int> moduleOrder;
}

internal partial struct accessibleSymbolChainContext
{
    internal Symbol symbol;
    internal Node enclosingDeclaration;
    internal SymbolFlags meaning;
    internal bool useOnlyExternalAliasing;
    internal Dictionary<SymbolId, HashSet<symbolTableID>> visitedSymbolTablesMap;
}

internal enum symbolTableID : ulong
{
    stKindLocals = 0,
    stKindExports = 1UL << 61,
    stKindMembers = 1UL << 62,
    stKindGlobals = 6917529027641081856,
    stKindResolvedExports = 1UL << 63, // resolved/derived exports from getExportsOfSymbol, distinct from raw sym.Exports
    stKindMask = ~((1UL << stKindShift) - 1UL),
}

public static partial class CheckerUtil { internal const int stKindShift = 61; }
