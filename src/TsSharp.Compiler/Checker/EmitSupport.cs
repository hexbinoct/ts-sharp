// Ported from TypeScript v7.1.2: tsc/internal/checker/emitsupport.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal bool isDeclarationVisible(Node node)
    {
        if (!AstUtil.IsParseTreeNode(node))
        {
            return false;
        }
        if (node == null)
        {
            return false;
        }

        ref var links = ref emitResolverLinks.declarationLinks.Get(node);
        if (links.isVisible == Tristate.TSUnknown)
        {
            if (determineIfDeclarationIsVisible(node))
            {
                links.isVisible = Tristate.TSTrue;
            }
            else
            {
                links.isVisible = Tristate.TSFalse;
            }
        }
        return links.isVisible == Tristate.TSTrue;
    }

    internal bool determineIfDeclarationIsVisible(Node node)
    {
        switch (node.Kind)
        {
            case Kind.JSDocCallbackTag:
            // ast.KindJSDocEnumTag, // !!! TODO: JSDoc @enum support?
            case Kind.JSDocTypedefTag:
                // Top-level jsdoc type aliases are considered exported
                // First parent is comment node, second is hosting declaration or token; we only care about those tokens or declarations whose parent is a source file
                return node.Parent != null && node.Parent.Parent != null && node.Parent.Parent.Parent != null && AstUtil.IsSourceFile(node.Parent.Parent.Parent);
            case Kind.BindingElement:
                return isDeclarationVisible(node.Parent.Parent);
            case Kind.VariableDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.FunctionDeclaration:
            case Kind.EnumDeclaration:
            case Kind.ImportEqualsDeclaration:
            {
                if (AstUtil.IsVariableDeclaration(node))
                {
                    if (AstUtil.IsBindingPattern(node.Name()) &&
                        len(node.Name().Elements()) == 0)
                    {
                        // If the binding pattern is empty, this variable declaration is not visible
                        return false;
                    }
                    // falls through
                }
                // External module augmentation is always visible
                // A @typedef at top-level in an external module is always visible
                if (AstUtil.IsExternalModuleAugmentation(node) || AstUtil.IsImplicitlyExportedJSDocDeclaration(node))
                {
                    return true;
                }
                var parent = AstUtil.GetDeclarationContainer(node);
                // If the node is not exported or it is not ambient module element (except import declaration)
                if ((getCombinedModifierFlagsCached(node) & ModifierFlags.Export) == 0 &&
                    !(node.Kind != Kind.ImportEqualsDeclaration && parent.Kind != Kind.SourceFile && (parent.Flags & NodeFlags.Ambient) != 0))
                {
                    return AstUtil.IsGlobalSourceFile(parent);
                }
                // Exported members/ambient module elements (exception import declaration) are visible if parent is visible
                return isDeclarationVisible(parent);
            }

            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                if (GetEffectiveDeclarationFlags(node, ModifierFlags.Private | ModifierFlags.Protected) != 0)
                {
                    // Private/protected properties/methods are not visible
                    return false;
                }
                // Public properties/methods are visible if its parents are visible, so:
                return isDeclarationVisible(node.Parent);

            case Kind.Constructor:
            case Kind.ConstructSignature:
            case Kind.CallSignature:
            case Kind.IndexSignature:
            case Kind.Parameter:
            case Kind.ModuleBlock:
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.TypeLiteral:
            case Kind.TypeReference:
            case Kind.ArrayType:
            case Kind.TupleType:
            case Kind.UnionType:
            case Kind.IntersectionType:
            case Kind.ParenthesizedType:
            case Kind.NamedTupleMember:
                return isDeclarationVisible(node.Parent);

            // Default binding, import specifier and namespace import is visible
            // only on demand so by default it is not visible
            case Kind.ImportClause:
            case Kind.NamespaceImport:
            case Kind.ImportSpecifier:
                return false;

            // Type parameters are always visible
            case Kind.TypeParameter:
                return true;
            // Source file and namespace export are always visible
            case Kind.SourceFile:
            case Kind.NamespaceExportDeclaration:
                return true;

            // Export assignments do not create name bindings outside the module
            case Kind.ExportAssignment:
                return false;

            // An `export {X}` (without a module specifier) is itself a visible re-export of
            // the named binding; it contributes to the symbol's external visibility.
            case Kind.ExportSpecifier:
            {
                var exportDecl = node.Parent.Parent;
                if (AstUtil.IsExportDeclaration(exportDecl) && exportDecl.AsExportDeclaration().ModuleSpecifier == null)
                {
                    return isDeclarationVisible(exportDecl.Parent);
                }
                return false;
            }

            default:
                return false;
        }
    }

    internal SymbolAccessibilityResult isEntityNameVisible(Node entityName, Node enclosingDeclaration, bool shouldComputeAliasToMakeVisible)
    {
        if (!AstUtil.IsParseTreeNode(entityName))
        {
            return new SymbolAccessibilityResult { Accessibility = SymbolAccessibility.NotAccessible };
        }

        var meaning = getMeaningOfEntityNameReference(entityName);
        var firstIdentifier = AstUtil.GetFirstIdentifier(entityName);

        var symbol = resolveName(enclosingDeclaration, firstIdentifier.Text(), meaning, null, false, false);

        if (symbol != null && (symbol.Flags() & SymbolFlags.TypeParameter) != 0 && (meaning & SymbolFlags.Type) != 0)
        {
            return new SymbolAccessibilityResult { Accessibility = SymbolAccessibility.Accessible };
        }

        if (symbol == null && AstUtil.IsThisIdentifier(firstIdentifier))
        {
            var sym = getSymbolOfDeclaration(getThisContainer(firstIdentifier, false, false));
            if (IsSymbolAccessible(sym, enclosingDeclaration, meaning, false).Accessibility == SymbolAccessibility.Accessible)
            {
                return new SymbolAccessibilityResult { Accessibility = SymbolAccessibility.Accessible };
            }
        }

        if (symbol == null)
        {
            return new SymbolAccessibilityResult
            {
                Accessibility = SymbolAccessibility.NotResolved,
                ErrorSymbolName = firstIdentifier.Text(),
                ErrorNode = firstIdentifier,
            };
        }

        var visible = hasVisibleDeclarations_nullable(symbol, shouldComputeAliasToMakeVisible);
        if (visible != null)
        {
            return visible.Value;
        }

        return new SymbolAccessibilityResult
        {
            Accessibility = SymbolAccessibility.NotAccessible,
            ErrorSymbolName = firstIdentifier.Text(),
            ErrorNode = firstIdentifier,
        };
    }

    // ADAPTER: Go returns *printer.SymbolAccessibilityResult, where nil means "some declaration is not visible". The
    // manifest declares the value struct, which cannot carry nil; this declared form returns a NotAccessible result for
    // Go's nil. Part C's callers use hasVisibleDeclarations_nullable, which keeps the nil.
    internal SymbolAccessibilityResult hasVisibleDeclarations(Symbol symbol, bool shouldComputeAliasToMakeVisible)
    {
        return hasVisibleDeclarations_nullable(symbol, shouldComputeAliasToMakeVisible) ?? new SymbolAccessibilityResult { Accessibility = SymbolAccessibility.NotAccessible };
    }

    internal SymbolAccessibilityResult? hasVisibleDeclarations_nullable(Symbol symbol, bool shouldComputeAliasToMakeVisible)
    {
        // Go: map[ast.NodeId]*ast.Node; Go collects its values in map order, which no output depends on.
        Dictionary<NodeId, Node> aliasesToMakeVisibleSet = null;

        Action<Node, Node> addVisibleAlias;
        if (shouldComputeAliasToMakeVisible)
        {
            addVisibleAlias = (declaration, aliasingStatement) =>
            {
                emitResolverLinks.declarationLinks.Get(declaration).isVisible = Tristate.TSTrue;
                if (aliasesToMakeVisibleSet == null)
                {
                    aliasesToMakeVisibleSet = new Dictionary<NodeId, Node>();
                }
                aliasesToMakeVisibleSet[AstUtil.GetNodeId(declaration)] = aliasingStatement;
            };
        }
        else
        {
            addVisibleAlias = noopAddVisibleAlias;
        }

        foreach (var declaration in symbol.Declarations() ?? [])
        {
            if (AstUtil.IsIdentifier(declaration))
            {
                continue;
            }
            if (!isDeclarationVisible(declaration))
            {
                // Mark the unexported alias as visible if its parent is visible
                // because these kind of aliases can be used to name types in declaration file
                var anyImportSyntax = getAnyImportSyntax(declaration);
                if (anyImportSyntax != null &&
                    !AstUtil.HasSyntacticModifier(anyImportSyntax, ModifierFlags.Export) && // import clause without export
                    isDeclarationVisible(anyImportSyntax.Parent))
                {
                    addVisibleAlias(declaration, anyImportSyntax);
                    continue;
                }
                if (AstUtil.IsVariableDeclaration(declaration) && AstUtil.IsVariableStatement(declaration.Parent.Parent) &&
                    !AstUtil.HasSyntacticModifier(declaration.Parent.Parent, ModifierFlags.Export) && // unexported variable statement
                    isDeclarationVisible(declaration.Parent.Parent.Parent))
                {
                    addVisibleAlias(declaration, declaration.Parent.Parent);
                    continue;
                }
                if (AstUtil.IsLateVisibilityPaintedStatement(declaration) && // unexported top-level statement
                    !AstUtil.HasSyntacticModifier(declaration, ModifierFlags.Export) &&
                    isDeclarationVisible(declaration.Parent))
                {
                    addVisibleAlias(declaration, declaration);
                    continue;
                }
                if (AstUtil.IsBindingElement(declaration))
                {
                    if ((symbol.Flags() & SymbolFlags.Alias) != 0 && AstUtil.IsInJSFile(declaration) && declaration.Parent != null && declaration.Parent.Parent != null && // exported import-like top-level JS require statement
                        AstUtil.IsVariableDeclaration(declaration.Parent.Parent) &&
                        declaration.Parent.Parent.Parent.Parent != null && AstUtil.IsVariableStatement(declaration.Parent.Parent.Parent.Parent) &&
                        !AstUtil.HasSyntacticModifier(declaration.Parent.Parent.Parent.Parent, ModifierFlags.Export) &&
                        declaration.Parent.Parent.Parent.Parent.Parent != null && // check if the thing containing the variable statement is visible (ie, the file)
                        isDeclarationVisible(declaration.Parent.Parent.Parent.Parent.Parent))
                    {
                        addVisibleAlias(declaration, declaration.Parent.Parent.Parent.Parent);
                        continue;
                    }
                    if ((symbol.Flags() & SymbolFlags.BlockScopedVariable) != 0)
                    {
                        var rootDeclaration = AstUtil.WalkUpBindingElementsAndPatterns(declaration);
                        if (AstUtil.IsParameterDeclaration(rootDeclaration))
                        {
                            return null;
                        }
                        var variableStatement = rootDeclaration.Parent.Parent;
                        if (!AstUtil.IsVariableStatement(variableStatement))
                        {
                            return null;
                        }
                        if (AstUtil.HasSyntacticModifier(variableStatement, ModifierFlags.Export))
                        {
                            continue; // no alias to add, already exported
                        }
                        if (!isDeclarationVisible(variableStatement.Parent))
                        {
                            return null; // not visible
                        }
                        addVisibleAlias(declaration, variableStatement);
                        continue;
                    }
                }

                // Declaration is not visible
                return null;
            }
        }

        Node[] aliasesToMakeVisible = null;
        if (aliasesToMakeVisibleSet != null)
        {
            aliasesToMakeVisible = new Node[aliasesToMakeVisibleSet.Count];
            aliasesToMakeVisibleSet.Values.CopyTo(aliasesToMakeVisible, 0);
        }
        return new SymbolAccessibilityResult
        {
            Accessibility = SymbolAccessibility.Accessible,
            AliasesToMakeVisible = aliasesToMakeVisible,
        };
    }

    internal bool requiresAddingImplicitUndefined(Node declaration, Symbol symbol, Node enclosingDeclaration)
    {
        if (!AstUtil.IsParseTreeNode(declaration))
        {
            return false;
        }
        switch (declaration.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.JSDocPropertyTag:
            {
                if (symbol == null)
                {
                    symbol = getSymbolOfDeclaration(declaration);
                }
                var t = getTypeOfSymbol(symbol);
                mappedSymbolLinks.Has(symbol);
                return ((symbol.Flags() & SymbolFlags.Property) != 0) && ((symbol.Flags() & SymbolFlags.Optional) != 0) && isOptionalDeclaration(declaration) && ReverseMappedSymbolLinks.Has(symbol) && ReverseMappedSymbolLinks.Get(symbol).mappedType != null && containsNonMissingUndefinedType(this, t);
            }
            case Kind.Parameter:
            case Kind.JSDocParameterTag:
                return requiresAddingImplicitUndefinedWorker(declaration, enclosingDeclaration);
            default:
                throw new InvalidOperationException("Node cannot possibly require adding undefined");
        }
    }

    internal bool requiresAddingImplicitUndefinedWorker(Node parameter, Node enclosingDeclaration)
    {
        return (isRequiredInitializedParameter(parameter, enclosingDeclaration) || isOptionalUninitializedParameterProperty(parameter)) && !declaredParameterTypeContainsUndefined(parameter);
    }

    internal bool declaredParameterTypeContainsUndefined(Node parameter)
    {
        // typeNode := getNonlocalEffectiveTypeAnnotationNode(parameter); // !!! JSDoc Support
        var typeNode = parameter.Type();
        if (typeNode == null)
        {
            return false;
        }
        var t = getTypeFromTypeNode(typeNode);
        // allow error type here to avoid confusing errors that the annotation has to contain undefined when it does in cases like this:
        //
        // export function fn(x?: Unresolved | undefined): void {}
        return isErrorType(t) || containsUndefinedType(t);
    }

    internal bool isOptionalUninitializedParameterProperty(Node parameter)
    {
        return strictNullChecks &&
            isOptionalParameter(parameter) &&
            ( /*isJSDocParameterTag(parameter) ||*/ parameter.Initializer() == null) && // !!! TODO: JSDoc support
            AstUtil.HasSyntacticModifier(parameter, ModifierFlags.ParameterPropertyModifier);
    }

    internal bool isRequiredInitializedParameter(Node parameter, Node enclosingDeclaration)
    {
        if (!strictNullChecks || isOptionalParameter(parameter) || /*isJSDocParameterTag(parameter) ||*/ parameter.Initializer() == null) // !!! TODO: JSDoc Support
        {
            return false;
        }
        if (AstUtil.HasSyntacticModifier(parameter, ModifierFlags.ParameterPropertyModifier))
        {
            return enclosingDeclaration != null && AstUtil.IsFunctionLikeDeclaration(enclosingDeclaration);
        }
        return true;
    }
}

public static partial class CheckerUtil
{
    internal static SymbolFlags getMeaningOfEntityNameReference(Node entityName)
    {
        // get symbol of the first identifier of the entityName
        if (entityName.Parent.Kind == Kind.TypeQuery ||
            entityName.Parent.Kind == Kind.ExpressionWithTypeArguments && !AstUtil.IsPartOfTypeNode(entityName.Parent) ||
            entityName.Parent.Kind == Kind.ComputedPropertyName ||
            entityName.Parent.Kind == Kind.TypePredicate && entityName.Parent.AsTypePredicateNode().ParameterName == entityName ||
            entityName.Parent.Kind == Kind.BinaryExpression)
        {
            // Typeof value
            return SymbolFlags.Value | SymbolFlags.ExportValue;
        }
        if (entityName.Kind == Kind.QualifiedName || entityName.Kind == Kind.PropertyAccessExpression ||
            entityName.Parent.Kind == Kind.ImportEqualsDeclaration ||
            (entityName.Parent.Kind == Kind.QualifiedName && entityName.Parent.AsQualifiedName().Left == entityName) ||
            (entityName.Parent.Kind == Kind.PropertyAccessExpression && entityName.Parent.Expression() == entityName) ||
            (entityName.Parent.Kind == Kind.ElementAccessExpression && entityName.Parent.Expression() == entityName))
        {
            // Left identifier from type reference or TypeAlias
            // Entity name of the import declaration
            return SymbolFlags.Namespace;
        }
        // Type Reference or TypeAlias entity = Identifier
        return SymbolFlags.Type;
    }

    internal static void noopAddVisibleAlias(Node declaration, Node aliasingStatement)
    {
    }
}
