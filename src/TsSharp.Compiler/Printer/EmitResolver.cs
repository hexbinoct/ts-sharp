// Ported from TypeScript v7.1.2: tsc/internal/printer/emitresolver.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Evaluation;
using TsSharp.NodeBuilding;

namespace TsSharp.Printing;

public enum SymbolAccessibility
{
    Accessible,
    NotAccessible,
    CannotBeNamed,
    NotResolved,
}

public struct SymbolAccessibilityResult
{
    public SymbolAccessibility Accessibility;
    public Node[] AliasesToMakeVisible; // aliases that need to have this symbol visible
    public string ErrorSymbolName; // Optional - symbol name that results in error
    public Node ErrorNode; // Optional - node that results in error
    public string ErrorModuleName; // Optional - If the symbol is not visible from module, module's name
}

/// <summary>Indicates how to serialize the name for a TypeReferenceNode when emitting decorator metadata.</summary>
public enum TypeReferenceSerializationKind
{
    // The TypeReferenceNode could not be resolved.
    // The type name should be emitted using a safe fallback.
    Unknown,

    // The TypeReferenceNode resolves to a type with a constructor
    // function that can be reached at runtime (e.g. a `class`
    // declaration or a `var` declaration for the static side
    // of a type, such as the global `Promise` type in lib.d.ts).
    TypeWithConstructSignatureAndValue,

    // The TypeReferenceNode resolves to a Void-like, Nullable, or Never type.
    VoidNullableOrNeverType,

    // The TypeReferenceNode resolves to a Number-like type.
    NumberLikeType,

    // The TypeReferenceNode resolves to a BigInt-like type.
    BigIntLikeType,

    // The TypeReferenceNode resolves to a String-like type.
    StringLikeType,

    // The TypeReferenceNode resolves to a Boolean-like type.
    BooleanType,

    // The TypeReferenceNode resolves to an Array-like type.
    ArrayLikeType,

    // The TypeReferenceNode resolves to the ESSymbol type.
    ESSymbolType,

    // The TypeReferenceNode resolved to the global Promise constructor symbol.
    Promise,

    // The TypeReferenceNode resolves to a Function type or a type with call signatures.
    TypeWithCallSignature,

    // The TypeReferenceNode resolves to any other type.
    ObjectType,
}

public interface EmitResolver : ReferenceResolver
{
    EmitContext EmitContext();
    bool IsReferencedAliasDeclaration(Node node);
    bool IsValueAliasDeclaration(Node node);
    bool IsTopLevelValueImportEqualsWithEntityName(Node node);
    void MarkLinkedReferencesRecursively(SourceFile file);
    SourceFile GetExternalModuleFileFromDeclaration(Node node);
    ModifierFlags GetEffectiveDeclarationFlags(Node node, ModifierFlags flags);

    // decorator metadata
    TypeReferenceSerializationKind GetTypeReferenceSerializationKind(Node name, Node serialScope);

    // const enum inlining
    object GetConstantValue(Node node);

    // JSX Emit
    Node GetJsxFactoryEntity(Node location);
    Node GetJsxFragmentFactoryEntity(Node location);
    void SetReferencedImportDeclaration(Node node, Node @ref); // for overriding the reference resolver behavior for generated identifiers

    // declaration emit checker functionality projections
    void PrecalculateDeclarationEmitVisibility(SourceFile file);
    SymbolAccessibilityResult IsSymbolAccessible(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool shouldComputeAliasToMarkVisible);
    SymbolAccessibilityResult IsEntityNameVisible(Node entityName, Node enclosingDeclaration); // previously SymbolVisibilityResult in strada - ErrorModuleName never set
    bool IsExpandoFunctionDeclaration(Node node);
    bool IsExpandoFunctionDeclarationUnsafe(Node node);
    bool IsLiteralConstDeclaration(Node node);
    bool RequiresAddingImplicitUndefined(Node node, Symbol symbol, Node enclosingDeclaration);
    bool IsDeclarationVisible(Node node);
    bool IsNameResolvable(Node location, string name);
    bool IsImportRequiredByAugmentation(ImportDeclaration decl);
    bool IsDefinitelyReferenceToGlobalSymbolObject(Node node);
    bool IsImplementationOfOverload(Node node);
    Result GetEnumMemberValue(Node node);
    bool IsLateBound(Node node);
    bool IsOptionalParameter(Node node);
    bool IsThisPropertyAssignmentDeclarationRedundant(Node node);

    // isolatedDeclarations-specific declaration emit
    Symbol[] GetPropertiesOfContainerFunction(Node node);
    bool RequiresAddingImplicitUndefinedUnsafe(Node node, Symbol symbol, Node enclosingDeclaration);
    Node GetReferencedValueDeclarationUnsafe(Node node);

    // Node construction for declaration emit
    Node CreateTypeOfDeclaration(Node declaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker);
    Node CreateReturnTypeOfSignatureDeclaration(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker);
    Node[] CreateTypeParametersOfSignatureDeclaration(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker);
    Node CreateLiteralConstValue(Node node, SymbolTracker tracker);
    Node CreateTypeOfExpression(Node expression, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker);
    Node[] CreateLateBoundIndexSignatures(Node container, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker);
    Node TryJSTypeNodeToTypeNode(Node typeNode, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker);
}
