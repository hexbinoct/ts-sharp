// Ported from TypeScript v7.1.2: tsc/internal/checker/nodebuilderimpl.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of nodebuilderimpl.go are in the files the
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

public sealed partial class CompositeSymbolIdentity
{
    internal bool isConstructorNode;
    internal SymbolId symbolId;
    internal NodeId nodeId;
}

public sealed partial class TrackedSymbolArgs
{
    internal Symbol symbol;
    internal Node enclosingDeclaration;
    internal SymbolFlags meaning;
}

public sealed partial class SerializedTypeEntry
{
    internal Node node;
    internal bool truncating;
    internal int addedLength;
    internal List<TrackedSymbolArgs> trackedSymbols; // Go: shared slice
}

public partial record struct CompositeTypeCacheIdentity
{
    internal TypeId typeId;
    internal Flags flags;
    internal InternalFlags internalFlags;
    internal CacheHashKey inferTypeParameters;
}

public sealed partial class NodeBuilderLinks
{
    internal Dictionary<CompositeTypeCacheIdentity, SerializedTypeEntry> serializedTypes; // Collection of types serialized at this location
    internal StrongBox<string> fakeScopeForSignatureDeclaration; // If present, this is a fake scope injected into an enclosing declaration chain.
}

public sealed partial class NodeBuilderSymbolLinks
{
    internal Dictionary<ModeAwareCacheKey, moduleSpecifierResult> specifierCache;
}

internal partial struct moduleSpecifierResult
{
    internal ModuleSpecifier specifier;
    internal Type importAttributesType;
}

public sealed partial class NodeBuilderContext
{
    internal Host host;
    internal SymbolTracker tracker;
    internal int approximateLength;
    internal int maxTruncationLength;
    internal bool encounteredError;
    internal bool truncating;
    internal bool reportedDiagnostic;
    internal Flags flags;
    internal InternalFlags internalFlags;
    internal int depth;
    internal int maxExpansionDepth; // -1 means no expansion, 0+ = verbosity levels
    internal List<Type> typeStack; // Go: appended slice
    internal bool canIncreaseExpansionDepth;
    internal bool expansionTruncated;
    internal Node enclosingDeclaration;
    internal SourceFile enclosingFile;
    internal Type[] inferTypeParameters;
    internal Set<TypeId> visitedTypes = new();
    internal Dictionary<CompositeSymbolIdentity, int> symbolDepth;
    internal List<TrackedSymbolArgs> trackedSymbols; // Go: appended slice
    internal TypeMapper mapper;
    internal List<Symbol> reverseMappedStack; // Go: appended slice
    internal Dictionary<SymbolId, Type> enclosingSymbolTypes;
    internal bool suppressReportInferenceFallback;
    internal Dictionary<SymbolId, Symbol> remappedSymbolReferences;
    internal CopyOnWriteMap<TypeId, Identifier> typeParameterNames;
    internal CopyOnWriteSet<string> typeParameterNamesByText;
    internal CopyOnWriteMap<string, int> typeParameterNamesByTextNextNameCount;
    internal CopyOnWriteSet<SymbolId> typeParameterSymbolList;
}

public sealed partial class NodeBuilderImpl
{
    internal NodeFactory f;
    internal Checker ch;
    internal EmitContext e;
    internal PseudoChecker pc;
    internal LinkStore<Node, NodeBuilderLinks> links = new();
    internal LinkStore<Symbol, NodeBuilderSymbolLinks> symbolLinks = new();
    internal NodeBuilderContext ctx;
    internal NodeVisitor cloneBindingNameVisitor;
    internal Dictionary<Node, Symbol> idToSymbol;
}

public static partial class CheckerUtil { internal const int defaultMaximumTruncationLength = 160; }
public static partial class CheckerUtil { internal const int noTruncationMaximumTruncationLength = 1000000; }

internal partial struct sortedSymbolNamePair
{
    internal Symbol sym;
    internal string name;
}

public sealed partial class SignatureToSignatureDeclarationOptions
{
    internal Node[] modifiers;
    internal Node name;
    internal Node questionToken;
}

public static partial class CheckerUtil { internal const int MAX_REVERSE_MAPPED_NESTING_INSPECTION_DEPTH = 3; }

internal enum propertyNameNodeKind : int
{
    Identifier = 0,
    NumericLiteral = 1,
    StringLiteral = 2,
}

public static partial class CheckerUtil { internal const Flags displayFlags = (Flags)1073742368u; }
