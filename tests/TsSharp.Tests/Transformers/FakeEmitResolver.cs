// C#-only test helper: a minimal printer.EmitResolver for transformer emit tests that would need the checker in Go.
// The expected outputs of the tests that use it were produced by tsgo with its real checker-backed EmitResolver
// (parse -> transform -> print); this fake answers the few questions those transforms ask the same way.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Evaluation;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.Scanning;

namespace TsSharp.Tests.Transformers;

internal sealed class FakeEmitResolver : EmitResolver
{
    private readonly EmitContext _emitContext;

    /// <summary>Constant values by the source text of the property/element access (e.g. "E.A").</summary>
    internal Dictionary<string, object> ConstantValues = new();

    /// <summary>Enum member values by "Enum.Member".</summary>
    internal System.Func<string, Result> EnumMemberValues;

    /// <summary>Enum member values by member node; takes precedence over <see cref="EnumMemberValues"/> when set.</summary>
    internal System.Func<Node, Result> EnumMemberValueOf;

    /// <summary>Type reference serialization kinds by the source text of the type name.</summary>
    internal Dictionary<string, TypeReferenceSerializationKind> TypeReferenceKinds = new();

    /// <summary>
    /// When set, the binder.ReferenceResolver questions are answered by this resolver (the binder-only one), except that
    /// names registered with <see cref="SetReferencedImportDeclaration"/> resolve to the registered import, as the
    /// checker's EmitResolver does for generated JSX factory names.
    /// </summary>
    internal TsSharp.Binding.ReferenceResolver Inner;

    private readonly Dictionary<Node, Node> _importRefs = new(ReferenceEqualityComparer.Instance);

    internal FakeEmitResolver(EmitContext emitContext) => _emitContext = emitContext;

    private static Exception unused() => new NotSupportedException("not needed by these tests");

    // binder.ReferenceResolver
    public Node GetReferencedExportContainer(Node node, bool prefixLocals) => Inner?.GetReferencedExportContainer(node, prefixLocals);
    public Node GetReferencedImportDeclaration(Node node) =>
        _importRefs.TryGetValue(node, out var importRef) ? importRef : Inner != null ? Inner.GetReferencedImportDeclaration(node) : throw unused();
    public Node GetReferencedValueDeclaration(Node node) => Inner != null ? Inner.GetReferencedValueDeclaration(node) : throw unused();
    public Node[] GetReferencedValueDeclarations(Node node) => Inner != null ? Inner.GetReferencedValueDeclarations(node) : throw unused();
    public string GetElementAccessExpressionName(ElementAccessExpression expression) => Inner != null ? Inner.GetElementAccessExpressionName(expression) : throw unused();
    public Node GetReferencedMemberValueDeclaration(Node node) => Inner != null ? Inner.GetReferencedMemberValueDeclaration(node) : throw unused();

    public EmitContext EmitContext() => _emitContext;
    public bool IsReferencedAliasDeclaration(Node node) => throw unused();
    public bool IsValueAliasDeclaration(Node node) => throw unused();
    public bool IsTopLevelValueImportEqualsWithEntityName(Node node) => throw unused();
    public void MarkLinkedReferencesRecursively(SourceFile file) => throw unused();
    public SourceFile GetExternalModuleFileFromDeclaration(Node node) => throw unused();
    public ModifierFlags GetEffectiveDeclarationFlags(Node node, ModifierFlags flags) => throw unused();
    public TypeReferenceSerializationKind GetTypeReferenceSerializationKind(Node name, Node serialScope) => TypeReferenceKinds[ScannerUtil.GetTextOfNode(name)];

    public object GetConstantValue(Node node) =>
        ConstantValues.TryGetValue(ScannerUtil.GetTextOfNode(node), out var value) ? value : null;

    public Node GetJsxFactoryEntity(Node location) => null;
    public Node GetJsxFragmentFactoryEntity(Node location) => null;
    public void SetReferencedImportDeclaration(Node node, Node @ref) => _importRefs[node] = @ref;

    public void PrecalculateDeclarationEmitVisibility(SourceFile file) => throw unused();
    public SymbolAccessibilityResult IsSymbolAccessible(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, bool shouldComputeAliasToMarkVisible) => throw unused();
    public SymbolAccessibilityResult IsEntityNameVisible(Node entityName, Node enclosingDeclaration) => throw unused();
    public bool IsExpandoFunctionDeclaration(Node node) => throw unused();
    public bool IsExpandoFunctionDeclarationUnsafe(Node node) => throw unused();
    public bool IsLiteralConstDeclaration(Node node) => throw unused();
    public bool RequiresAddingImplicitUndefined(Node node, Symbol symbol, Node enclosingDeclaration) => throw unused();
    public bool IsDeclarationVisible(Node node) => throw unused();
    public bool IsNameResolvable(Node location, string name) => throw unused();
    public bool IsImportRequiredByAugmentation(ImportDeclaration decl) => throw unused();
    public bool IsDefinitelyReferenceToGlobalSymbolObject(Node node) => throw unused();
    public bool IsImplementationOfOverload(Node node) => throw unused();
    public Result GetEnumMemberValue(Node node) =>
        EnumMemberValueOf != null ? EnumMemberValueOf(node) : EnumMemberValues(node.Parent.Name().Text() + "." + node.Name().Text());
    public bool IsLateBound(Node node) => throw unused();
    public bool IsOptionalParameter(Node node) => throw unused();
    public bool IsThisPropertyAssignmentDeclarationRedundant(Node node) => throw unused();
    public Symbol[] GetPropertiesOfContainerFunction(Node node) => throw unused();
    public bool RequiresAddingImplicitUndefinedUnsafe(Node node, Symbol symbol, Node enclosingDeclaration) => throw unused();
    public Node GetReferencedValueDeclarationUnsafe(Node node) => throw unused();
    public Node CreateTypeOfDeclaration(Node declaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker) => throw unused();
    public Node CreateReturnTypeOfSignatureDeclaration(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker) => throw unused();
    public Node[] CreateTypeParametersOfSignatureDeclaration(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker) => throw unused();
    public Node CreateLiteralConstValue(Node node, SymbolTracker tracker) => throw unused();
    public Node CreateTypeOfExpression(Node expression, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker) => throw unused();
    public Node[] CreateLateBoundIndexSignatures(Node container, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker) => throw unused();
    public Node TryJSTypeNodeToTypeNode(Node typeNode, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker) => throw unused();
}
