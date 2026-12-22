// Ported from TypeScript v7.1.2: tsc/internal/checker/relater.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of relater.go are in the files the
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

public enum SignatureCheckMode : uint
{
    None = 0u,
    BivariantCallback = (1u << 0),
    StrictCallback = (1u << 1),
    IgnoreReturnTypes = (1u << 2),
    StrictArity = (1u << 3),
    StrictTopSignature = (1u << 4),
    Callback = BivariantCallback | StrictCallback,
}

[Flags]
public enum MinArgumentCountFlags : uint
{
    None = 0u,
    StrongArityForUntypedJS = (1u << 0),
    VoidIsNonOptional = (1u << 1),
}

public enum IntersectionState : uint
{
    None = 0u,
    Source = (1u << 0), // Source type is a constituent of an outer intersection
    Target = (1u << 1), // Target type is a constituent of an outer intersection
}

[Flags]
public enum RecursionFlags : uint
{
    None = 0u,
    Source = (1u << 0),
    Target = (1u << 1),
    Both = Source | Target,
}

[Flags]
public enum ExpandingFlags : byte
{
    None = 0,
    Source = (1 << 0),
    Target = (1 << 1),
    Both = Source | Target,
}

public enum RelationComparisonResult : uint
{
    None = 0u,
    Succeeded = (1u << 0),
    Failed = (1u << 1),
    ReportsUnmeasurable = (1u << 3),
    ReportsUnreliable = (1u << 4),
    ComplexityOverflow = (1u << 5),
    ReportsMask = ReportsUnmeasurable | ReportsUnreliable,
    Overflow = ComplexityOverflow,
}

public partial struct DiagnosticAndArguments
{
    internal Message message;
    internal object[] arguments;
}

public partial struct ErrorOutputContainer
{
    internal Diagnostic[] errors;
    internal bool skipLogging;
}

public delegate void ErrorReporter(Message message, params ReadOnlySpan<object> args);

public partial struct RecursionId
{
    internal object value;
}

public sealed partial class Relation
{
    // Go: map[CacheHashKey]RelationComparisonResult. Here an open-addressing clearableMap (never cleared): a lookup
    // reads one entry array, where Dictionary reads its bucket array and then its entry array. Never iterated.
    internal clearableMap<RelationComparisonResult> results;
}

public sealed partial class TypeDiscriminator
{
    internal Checker c;
    internal Symbol[] props;
    internal Func<Type, Type, Ternary> isRelatedTo;
}

public partial interface Discriminator
{
    int len();
    bool matches(int index, Type t);
    string name(int index);
}

internal partial struct errorState
{
    internal ErrorChain errorChain;
    internal Diagnostic[] relatedInfo;
}

public sealed partial class ErrorChain
{
    internal ErrorChain next;
    internal Message message;
    internal object[] args;
}

public sealed partial class Relater
{
    internal Checker c;
    internal Relation relation;
    internal Node errorNode;
    internal ErrorChain errorChain;
    internal List<Diagnostic> relatedInfo; // Go: appended slice
    internal List<CacheHashKey> maybeKeys; // Go: appended slice
    internal Set<CacheHashKey> maybeKeysSet = new();
    internal List<Type> sourceStack; // Go: appended slice
    internal List<Type> targetStack; // Go: appended slice
    internal int maybeCount;
    internal int sourceDepth;
    internal int targetDepth;
    internal ExpandingFlags expandingFlags;
    internal bool overflow;
    internal int relationCount;
    internal Relater next;
}
