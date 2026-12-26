// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (types declared after line 1345)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of checker.go are in the files the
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

//   var Func<Dictionary<string, Symbol>> primitiveTypeAliasSuggestions

public partial struct InheritanceInfo
{
    internal Symbol prop;
    internal Type containingType;
}

public enum UnusedKind : int
{
    Local = 0,
    Parameter = 1,
}

internal sealed partial class constructorAccessibilityError
{
    internal ModifierFlags kind;
    internal Type declaringClass;
}

/// <summary>A struct on the stack of <see cref="Checker.resolveCall"/>, as in Go: always pass it by reference.</summary>
public struct CallState
{
    internal Node node;
    internal Node[] typeArguments;
    internal Node[] args;
    internal List<Signature> candidates;
    internal CheckMode argCheckMode;
    internal bool isSingleNonGenericCandidate;
    internal bool signatureHelpTrailingComma;
    internal bool recursiveResolution;
    internal List<Signature> candidatesForArgumentError; // Go: appended slice
    internal Signature candidateForArgumentArityError;
    internal Signature candidateForTypeArgumentError;
}

public enum PredicateSemantics : uint
{
    None = 0u,
    Always = (1u << 0),
    Never = (1u << 1),
    Sometimes = Always | Never,
}

/// <summary>
/// Go: <c>ExportCollisionTable</c>, a map from every merged name to its first `export *` text and the later duplicates.
/// Nearly all names have no duplicate, so this is keyed by position in the merged table, which already knows the name.
/// </summary>
internal sealed class ExportCollisions(int ownExports)
{
    internal readonly int ownExports = ownExports; // the first entries of the merged table: what the module exports itself
    internal Dictionary<int, Symbol> hidden; // by the position of such an entry: the first symbol of that name that an `export *` has
    internal readonly List<Node> exporters = []; // per entry after them: the `export *` that added it
    internal SortedDictionary<int, List<Node>> exportsWithDuplicate; // by entry position; null while there are none
}

// alias: type ExportCollisionTable = ExportCollisionTable

internal enum thisAssignmentDeclarationKind : int
{
    thisAssignmentDeclarationNone = 0, // not (all) this.property assignments
    thisAssignmentDeclarationTyped = 1, // typed; use the type annotation
    thisAssignmentDeclarationConstructor = 2, // at least one in the constructor; use control flow
    thisAssignmentDeclarationMethod = 3, // methods only; look in base first, and if not found, union all declaration types plus undefined
}

public sealed partial class TupleNormalizer
{
    internal Checker c;
    internal readonly temporaryTypeSet types = new(); // Go: appended slice
    internal readonly List<TupleElementInfo> infos = []; // Go: appended slice
    internal int lastRequiredIndex;
    internal int firstRestIndex;
    internal int lastOptionalOrRestIndex;
    internal TupleNormalizer next; // C#-only: Checker.freeTupleNormalizers
}

public enum UnionReduction : int
{
    None = 0,
    Literal = 1,
    Subtype = 2,
}

[Flags]
public enum IntersectionFlags : uint
{
    None = 0u,
    NoSupertypeReduction = (1u << 0),
    NoConstraintReduction = (1u << 1),
}

internal partial struct baseConstraintFrame
{
    internal RecursionId identity;
    internal TypeId id;
}

public static partial class CheckerUtil { internal const int maxTemplateLiteralTypeLength = 50000000; }
public static partial class CheckerUtil { internal const int maxTemplateLiteralTypeSpans = 100000; }

public sealed partial class ObjectLiteralDiscriminator
{
    internal Checker c;
    internal Node[] props;
    internal Symbol[] members;
}
