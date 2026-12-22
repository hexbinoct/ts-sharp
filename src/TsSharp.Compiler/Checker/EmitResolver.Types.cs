// Ported from TypeScript v7.1.2: tsc/internal/checker/emitresolver.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of emitresolver.go are in the files the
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

//   var EmitResolver _

public sealed partial class JSXLinks
{
    internal Node importRef;
}

public sealed partial class DeclarationLinks
{
    internal Tristate isVisible; // if declaration is depended upon by exported declarations
}

public sealed partial class DeclarationFileLinks
{
    internal bool aliasesMarked; // if file has had alias visibility marked
}

public sealed partial class EmitResolverLinks
{
    internal LinkStore<Node, JSXLinks> jsxLinks = new();
    internal LinkStore<Node, DeclarationLinks> declarationLinks = new();
    internal LinkStore<Node, DeclarationFileLinks> declarationFileLinks = new();
}

public sealed partial class EmitResolver
{
    internal Checker checker;
    internal Lock checkerMu;
    internal EmitContext emitContext;
    internal NodeBuilder requestNodeBuilder;
    internal Func<Node, bool> isValueAliasDeclaration;
    internal Visitor aliasMarkingVisitor; // Go: func(*ast.Node) bool; a Visitor, so ForEachChild needs no wrapper delegate
    internal ReferenceResolver referenceResolver;
}
