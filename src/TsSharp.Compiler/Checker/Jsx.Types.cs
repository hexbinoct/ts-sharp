// Ported from TypeScript v7.1.2: tsc/internal/checker/jsx.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of jsx.go are in the files the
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

[Flags]
public enum JsxFlags : uint
{
    None = 0u,
    IntrinsicNamedElement = (1u << 0), // An element from a named property of the JSX.IntrinsicElements interface
    IntrinsicIndexedElement = (1u << 1), // An element inferred from the string index signature of the JSX.IntrinsicElements interface
    IntrinsicElement = IntrinsicNamedElement | IntrinsicIndexedElement,
}

public enum JsxReferenceKind : int
{
    Component = 0,
    Function = 1,
    Mixed = 2,
}

public sealed partial class JsxElementLinks
{
    internal JsxFlags jsxFlags; // Flags for the JSX element
    internal Type resolvedJsxElementAttributesType; // Resolved element attributes type of a JSX opening-like element
    internal Symbol jsxNamespace; // Resolved JSX namespace symbol for this node
    internal Symbol jsxImplicitImportContainer; // Resolved module symbol the implicit JSX import of this file should refer to
    internal Node firstJSXTagInFile; // The first JSX tag in the file
}

//   var /*struct*/object JsxNames

//   var /*struct*/object ReactNames

public partial struct JsxElaborationElement
{
    internal Node errorNode;
    internal Node innerExpression;
    internal Type nameType;
    internal Func<Node, Diagnostic> createDiagnostic; // Optional: creates a custom diagnostic for this element
}
