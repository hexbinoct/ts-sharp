// Ported from TypeScript v7.1.2: tsc/internal/transformers/declarations/tracker.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using EmitResolver = TsSharp.Printing.EmitResolver;
using CheckerUtil = TsSharp.Checking.CheckerUtil;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.Scanning;

namespace TsSharp.Transformers.Declarations;

public sealed class SymbolTrackerImpl : SymbolTracker
{
    internal EmitResolver resolver;
    internal SymbolTrackerSharedState state;
    internal DeclarationEmitHost host;
    internal List<Node> fallbackStack;

    // For detecting class expression self-references during member serialization.
    // When set, TrackSymbol will record usage without reporting accessibility errors.
    internal Symbol watchedClassSymbol;
    internal bool classSymbolTracked;

    internal Func<Node, Diagnostic> getIsolatedDeclarationError;

    // PopErrorFallbackNode implements checker.SymbolTracker.
    public void PopErrorFallbackNode()
    {
        fallbackStack.RemoveAt(fallbackStack.Count - 1);
    }

    // PushErrorFallbackNode implements checker.SymbolTracker.
    public void PushErrorFallbackNode(Node node)
    {
        fallbackStack ??= new List<Node>();
        fallbackStack.Add(node);
    }

    // ReportCyclicStructureError implements checker.SymbolTracker.
    public void ReportCyclicStructureError()
    {
        var location = errorLocation();
        if (location != null)
        {
            state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.The_inferred_type_of_0_references_a_type_with_a_cyclic_structure_which_cannot_be_trivially_serialized_A_type_annotation_is_necessary, errorDeclarationNameWithFallback()));
        }
    }

    // ReportInaccessibleThisError implements checker.SymbolTracker.
    public void ReportInaccessibleThisError()
    {
        var location = errorLocation();
        if (location != null)
        {
            state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.The_inferred_type_of_0_references_an_inaccessible_1_type_A_type_annotation_is_necessary, errorDeclarationNameWithFallback(), "this"));
        }
    }

    // ReportInaccessibleUniqueSymbolError implements checker.SymbolTracker.
    public void ReportInaccessibleUniqueSymbolError()
    {
        var location = errorLocation();
        if (location != null)
        {
            state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.The_inferred_type_of_0_references_an_inaccessible_1_type_A_type_annotation_is_necessary, errorDeclarationNameWithFallback(), "unique symbol"));
        }
    }

    internal bool isBoundExpando(Node node)
    {
        if (!(AstUtil.IsExpandoPropertyDeclaration(node) && AstUtil.IsPropertyAccessExpression(node.AsBinaryExpression().Left)))
        {
            return false;
        }
        // Match transformExpandoAssignment: only an assignment rooted at an identifier (`f.x = ...`) can bind an expando
        // property; `this.x = ...`, `super.x = ...`, `f().x = ...` and the like have no referenced declaration.
        var ns = AstUtil.GetLeftmostAccessExpression(node.AsBinaryExpression().Left);
        if (!AstUtil.IsIdentifier(ns))
        {
            return false;
        }
        var @ref = resolver.GetReferencedValueDeclarationUnsafe(ns);
        if (@ref == null)
        {
            return false;
        }
        return resolver.IsExpandoFunctionDeclarationUnsafe(@ref);
    }

    internal bool isChildOfBoundExpando(Node node)
    {
        return AstUtil.FindAncestorOrQuit(node, n =>
        {
            if (AstUtil.IsSourceFile(n) || AstUtil.IsBlock(n))
            {
                return FindAncestorResult.Quit;
            }
            return AstUtil.ToFindAncestorResult(isBoundExpando(n));
        }) != null;
    }

    // ReportInferenceFallback implements checker.SymbolTracker.
    public void ReportInferenceFallback(Node node)
    {
        if (!state.isolatedDeclarations)
        {
            return;
        }
        if (AstUtil.GetSourceFileOfNode(node) != state.currentSourceFile)
        {
            return; // Nested error on a declaration in another file - ignore, will be reemitted if file is in the output file set
        }
        if (state.resolver.IsExpandoFunctionDeclarationUnsafe(node))
        { // within a node builder call that should already lock the checker, use the unsafe call
            state.reportExpandoFunctionErrors(node);
        }
        if (!isChildOfBoundExpando(node))
        { // expando props get an error when their host is visited by the above, this prevents a follow-on error on a non-inferrable expression
            state.addDiagnostic(getIsolatedDeclarationError(node));
        }
    }

    // ReportLikelyUnsafeImportRequiredError implements checker.SymbolTracker.
    public void ReportLikelyUnsafeImportRequiredError(string specifier, string symbolName)
    {
        var location = errorLocation();
        if (location != null)
        {
            if (!string.IsNullOrEmpty(symbolName))
            {
                state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.The_inferred_type_of_0_cannot_be_named_without_a_reference_to_2_from_1_This_is_likely_not_portable_A_type_annotation_is_necessary, errorDeclarationNameWithFallback(), specifier, symbolName));
            }
            else
            {
                state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.The_inferred_type_of_0_cannot_be_named_without_a_reference_to_1_This_is_likely_not_portable_A_type_annotation_is_necessary, errorDeclarationNameWithFallback(), specifier));
            }
        }
    }

    // ReportNonSerializableProperty implements checker.SymbolTracker.
    public void ReportNonSerializableProperty(string propertyName)
    {
        var location = errorLocation();
        if (location != null)
        {
            state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.The_type_of_this_node_cannot_be_serialized_because_its_property_0_cannot_be_serialized, propertyName));
        }
    }

    // ReportNonlocalAugmentation implements checker.SymbolTracker.
    public void ReportNonlocalAugmentation(SourceFile containingFile, Symbol parentSymbol, Symbol augmentingSymbol)
    {
        var primaryDeclaration = CoreUtil.Find<Node>(parentSymbol.Declarations(), d => AstUtil.GetSourceFileOfNode(d) == containingFile);
        var augmentingDeclarations = CoreUtil.Filter(augmentingSymbol.Declarations(), d => AstUtil.GetSourceFileOfNode(d) != containingFile);
        if (primaryDeclaration != null && augmentingDeclarations != null && augmentingDeclarations.Length > 0)
        {
            foreach (var augmentations in augmentingDeclarations)
            {
                var diag = DeclarationsUtil.createDiagnosticForNode(augmentations, Diagnostics.Declaration_augments_declaration_in_another_file_This_cannot_be_serialized);
                var related = DeclarationsUtil.createDiagnosticForNode(primaryDeclaration, Diagnostics.This_is_the_declaration_being_augmented_Consider_moving_the_augmenting_declaration_into_the_same_file);
                diag.AddRelatedInfo(related);
                state.addDiagnostic(diag);
            }
        }
    }

    // ReportPrivateInBaseOfClassExpression implements checker.SymbolTracker.
    public void ReportPrivateInBaseOfClassExpression(string propertyName)
    {
        var location = errorLocation();
        if (location != null)
        {
            var diag = DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.Property_0_of_exported_anonymous_class_type_may_not_be_private_or_protected, propertyName);
            if (AstUtil.IsVariableDeclaration(location.Parent))
            {
                var related = DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.Add_a_type_annotation_to_the_variable_0, errorDeclarationNameWithFallback());
                diag.AddRelatedInfo(related);
            }
            state.addDiagnostic(diag);
        }
    }

    // ReportTruncationError implements checker.SymbolTracker.
    public void ReportTruncationError()
    {
        var location = errorLocation();
        if (location != null)
        {
            state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(location, Diagnostics.The_inferred_type_of_this_node_exceeds_the_maximum_length_the_compiler_will_serialize_An_explicit_type_annotation_is_needed));
        }
    }

    internal Node errorFallbackNode()
    {
        if (fallbackStack != null && fallbackStack.Count >= 1)
        {
            return fallbackStack[fallbackStack.Count - 1];
        }
        return null;
    }

    internal Node errorLocation()
    {
        var location = state.errorNameNode;
        if (location == null)
        {
            location = errorFallbackNode();
        }
        return location;
    }

    internal string errorDeclarationNameWithFallback()
    {
        if (state.errorNameNode != null)
        {
            return ScannerUtil.DeclarationNameToString(state.errorNameNode);
        }
        if (errorFallbackNode() != null && AstUtil.GetNameOfDeclaration(errorFallbackNode()) != null)
        {
            return ScannerUtil.DeclarationNameToString(AstUtil.GetNameOfDeclaration(errorFallbackNode()));
        }
        if (errorFallbackNode() != null && AstUtil.IsExportAssignment(errorFallbackNode()))
        {
            if (errorFallbackNode().AsExportAssignment().IsExportEquals)
            {
                return "export=";
            }
            return "default";
        }
        return "(Missing)"; // same fallback declarationNameToString uses when node is zero-width (ie, nameless)
    }

    // TrackSymbol implements checker.SymbolTracker.
    public bool TrackSymbol(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning)
    {
        if ((symbol.Flags() & SymbolFlags.TypeParameter) != 0)
        {
            return false;
        }
        // When watching for a class expression symbol, record its usage without
        // reporting accessibility errors — the caller will handle visibility by
        // wrapping the class in a namespace.
        if (watchedClassSymbol != null && symbol == watchedClassSymbol)
        {
            classSymbolTracked = true;
            return false;
        }
        var issuedDiagnostic = handleSymbolAccessibilityError(resolver.IsSymbolAccessible(symbol, enclosingDeclaration, meaning, true /*shouldComputeAliasToMarkVisible*/));
        return issuedDiagnostic;
    }

    internal bool handleSymbolAccessibilityError(SymbolAccessibilityResult symbolAccessibilityResult)
    {
        if (symbolAccessibilityResult.Accessibility == SymbolAccessibility.Accessible)
        {
            // Add aliases back onto the possible imports list if they're not there so we can try them again with updated visibility info
            if (symbolAccessibilityResult.AliasesToMakeVisible != null && symbolAccessibilityResult.AliasesToMakeVisible.Length > 0)
            {
                foreach (var @ref in symbolAccessibilityResult.AliasesToMakeVisible)
                {
                    state.lateMarkedStatements = CoreUtil.AppendIfUnique(state.lateMarkedStatements, @ref);
                }
            }
            // TODO: Do all these accessibility checks inside/after the first pass in the checker when declarations are enabled, if possible

            // The checker should issue errors on unresolvable names, skip the declaration emit error for using a private/unreachable name for those
        }
        else if (symbolAccessibilityResult.Accessibility != SymbolAccessibility.NotResolved)
        {
            // Report error
            var errorInfo = state.diagnosticContext.getDiagnostic(symbolAccessibilityResult);
            if (errorInfo != null)
            {
                var info = errorInfo;
                var diagNode = symbolAccessibilityResult.ErrorNode;
                if (diagNode == null)
                {
                    diagNode = errorInfo.errorNode;
                }
                if (info.typeName != null)
                {
                    state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(diagNode, info.diagnosticMessage, ScannerUtil.GetTextOfNode(info.typeName), symbolAccessibilityResult.ErrorSymbolName ?? "", symbolAccessibilityResult.ErrorModuleName ?? ""));
                }
                else
                {
                    state.addDiagnostic(DeclarationsUtil.createDiagnosticForNode(diagNode, info.diagnosticMessage, symbolAccessibilityResult.ErrorSymbolName ?? "", symbolAccessibilityResult.ErrorModuleName ?? ""));
                }
                return true;
            }
        }
        return false;
    }
}

public static partial class DeclarationsUtil
{
    internal static Diagnostic createDiagnosticForNode(Node node, Message message, params ReadOnlySpan<object> args)
    {
        return CheckerUtil.NewDiagnosticForNode(node, message, args);
    }

    public static SymbolTrackerImpl NewSymbolTracker(DeclarationEmitHost host, EmitResolver resolver, SymbolTrackerSharedState state)
    {
        var tracker = new SymbolTrackerImpl { host = host, resolver = resolver, state = state, getIsolatedDeclarationError = createGetIsolatedDeclarationErrors(resolver) };
        return tracker;
    }
}

public sealed class SymbolTrackerSharedState
{
    internal List<Node> lateMarkedStatements;
    internal List<Diagnostic> diagnostics;
    internal symbolAccessibilityDiagnosticContext diagnosticContext;
    internal Node errorNameNode;
    internal bool isolatedDeclarations;
    internal bool stripInternal;
    internal SourceFile currentSourceFile;
    internal EmitResolver resolver;
    internal Action<Node> reportExpandoFunctionErrors;

    internal void addDiagnostic(Diagnostic diag)
    {
        diagnostics ??= new List<Diagnostic>();
        diagnostics.Add(diag);
    }
}
