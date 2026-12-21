// SHIM (printer lane): full port of tsc/internal/nodebuilder/types.go, needed by printer/emitresolver.go.
// Owner: the checker/nodebuilder lane — move this file to its final folder (the namespace is final) when it lands.
// Ported from TypeScript v7.1.2: tsc/internal/nodebuilder/types.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.NodeBuilding;

// TODO: previously all symboltracker methods were optional, but now they're required.
public interface SymbolTracker
{
    bool TrackSymbol(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning);
    void ReportInaccessibleThisError();
    void ReportPrivateInBaseOfClassExpression(string propertyName);
    void ReportInaccessibleUniqueSymbolError();
    void ReportCyclicStructureError();
    void ReportLikelyUnsafeImportRequiredError(string specifier, string symbolName);
    void ReportTruncationError();
    void ReportNonlocalAugmentation(SourceFile containingFile, Symbol parentSymbol, Symbol augmentingSymbol);
    void ReportNonSerializableProperty(string propertyName);

    void ReportInferenceFallback(Node node);
    void PushErrorFallbackNode(Node node);
    void PopErrorFallbackNode();
}

// NOTE: If modifying this enum, must modify `TypeFormatFlags` too!
[Flags]
public enum Flags : uint
{
    None = 0,
    // Options
    NoTruncation = 1u << 0,
    WriteArrayAsGenericType = 1u << 1,
    GenerateNamesForShadowedTypeParams = 1u << 2,
    UseStructuralFallback = 1u << 3,
    ForbidIndexedAccessSymbolReferences = 1u << 4,
    WriteTypeArgumentsOfSignature = 1u << 5,
    UseFullyQualifiedType = 1u << 6,
    UseOnlyExternalAliasing = 1u << 7,
    SuppressAnyReturnType = 1u << 8,
    WriteTypeParametersInQualifiedName = 1u << 9,
    MultilineObjectLiterals = 1u << 10,
    WriteClassExpressionAsTypeLiteral = 1u << 11,
    UseTypeOfFunction = 1u << 12,
    OmitParameterModifiers = 1u << 13,
    UseAliasDefinedOutsideCurrentScope = 1u << 14,
    UseSingleQuotesForStringLiteralType = 1u << 28,
    NoTypeReduction = 1u << 29,
    UseInstantiationExpressions = 1u << 30,
    OmitThisParameter = 1u << 25,
    WriteCallStyleSignature = 1u << 27,
    // Error handling
    AllowThisInObjectLiteral = 1u << 15,
    AllowQualifiedNameInPlaceOfIdentifier = 1u << 16,
    AllowAnonymousIdentifier = 1u << 17,
    AllowEmptyUnionOrIntersection = 1u << 18,
    AllowEmptyTuple = 1u << 19,
    AllowUniqueESSymbolType = 1u << 20,
    AllowEmptyIndexInfoType = 1u << 21,
    // Errors (cont.)
    AllowNodeModulesRelativePaths = 1u << 26,
    IgnoreErrors = AllowThisInObjectLiteral | AllowQualifiedNameInPlaceOfIdentifier | AllowAnonymousIdentifier | AllowEmptyUnionOrIntersection | AllowEmptyTuple | AllowEmptyIndexInfoType | AllowNodeModulesRelativePaths,
    // State
    InObjectTypeLiteral = 1u << 22,
    InTypeAlias = 1u << 23,
    InInitialEntityName = 1u << 24,
}

[Flags]
public enum InternalFlags
{
    None = 0,
    WriteComputedProps = 1 << 0,
    NoSyntacticPrinter = 1 << 1,
    DoNotIncludeSymbolChain = 1 << 2,
    AllowUnresolvedNames = 1 << 3,
    RewriteModuleSpecifiers = 1 << 4,
}
