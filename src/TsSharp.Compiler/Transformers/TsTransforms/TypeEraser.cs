// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/typeeraser.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;

namespace TsSharp.Transformers.TsTransforms;

public sealed partial class TypeEraserTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal Node parentNode;
    internal Node currentNode;
}

public static partial class TsTransformsUtil
{
    public static Transformer NewTypeEraserTransformer(TransformOptions opt)
    {
        var compilerOptions = opt.CompilerOptions;
        var emitContext = opt.Context;
        var tx = new TypeEraserTransformer { compilerOptions = compilerOptions };
        return tx.NewTransformer(tx.visit, emitContext);
    }
}

public sealed partial class TypeEraserTransformer
{
    /// <summary>Pushes a new child node onto the ancestor tracking stack, returning the grandparent node to be restored later via `popNode`.</summary>
    internal Node pushNode(Node node)
    {
        var grandparentNode = parentNode;
        parentNode = currentNode;
        currentNode = node;
        return grandparentNode;
    }

    /// <summary>Pops the last child node off the ancestor tracking stack, restoring the grandparent node.</summary>
    internal void popNode(Node grandparentNode)
    {
        currentNode = parentNode;
        parentNode = grandparentNode;
    }

    internal Node elide(Node node)
    {
        return EmitContext().NewNotEmittedStatement(node.AsNode());
    }

    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsTypeScript) == 0)
        {
            return node;
        }

        if (AstUtil.IsStatement(node) && AstUtil.HasSyntacticModifier(node, ModifierFlags.Ambient))
        {
            return elide(node);
        }

        var grandparentNode = pushNode(node);
        try
        {
            return visitWorker(node);
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    // Go: the body of visit after `defer tx.popNode(grandparentNode)`.
    private Node visitWorker(Node node)
    {
        switch (node.Kind)
        {
            case
                // TypeScript accessibility and readonly modifiers are elided
                Kind.PublicKeyword or
                Kind.PrivateKeyword or
                Kind.ProtectedKeyword or
                Kind.AbstractKeyword or
                Kind.OverrideKeyword or
                Kind.ConstKeyword or
                Kind.DeclareKeyword or
                Kind.ReadonlyKeyword or
                // TypeScript type nodes are elided.
                Kind.ArrayType or
                Kind.TupleType or
                Kind.OptionalType or
                Kind.RestType or
                Kind.TypeLiteral or
                Kind.TypePredicate or
                Kind.TypeParameter or
                Kind.AnyKeyword or
                Kind.UnknownKeyword or
                Kind.BooleanKeyword or
                Kind.StringKeyword or
                Kind.NumberKeyword or
                Kind.NeverKeyword or
                Kind.VoidKeyword or
                Kind.SymbolKeyword or
                Kind.ConstructorType or
                Kind.FunctionType or
                Kind.TypeQuery or
                Kind.TypeReference or
                Kind.UnionType or
                Kind.IntersectionType or
                Kind.ConditionalType or
                Kind.ParenthesizedType or
                Kind.ThisType or
                Kind.TypeOperator or
                Kind.IndexedAccessType or
                Kind.MappedType or
                Kind.LiteralType or
                Kind.ImportType or
                Kind.JSDocNullableType or
                Kind.JSDocNonNullableType or
                Kind.JSDocOptionalType or
                Kind.JSDocVariadicType or
                // TypeScript index signatures are elided.
                Kind.IndexSignature:
                return null;

            case Kind.InKeyword:
            case Kind.OutKeyword:
                // TypeScript `in`/`out` variance modifiers are elided. These keywords are only
                // meaningful as modifiers on type parameters (which are themselves elided), but they may
                // appear as a grammar error on other declarations and must not leak into the emitted JS.
                // The `in` binary operator shares this token kind, so only elide when used as a modifier.
                if (parentNode == null || !AstUtil.IsBinaryExpression(parentNode))
                {
                    return null;
                }
                return Visitor().VisitEachChild(node);

            case Kind.JSImportDeclaration:
                // reparsed commonjs are elided
                return null;
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.InterfaceDeclaration:
                // TypeScript type-only declarations are elided.
                return elide(node);

            case Kind.NamespaceExportDeclaration:
                // TypeScript namespace export declarations are elided.
                return null;

            case Kind.ModuleDeclaration:
                if (!AstUtil.IsIdentifier(node.Name()) ||
                    !AstUtil.IsInstantiatedModule(node, compilerOptions.ShouldPreserveConstEnums()) ||
                    TsTransformsUtil.getInnermostModuleDeclarationFromDottedModule(node.AsModuleDeclaration()).Body == null)
                {
                    // TypeScript module declarations are elided if they are not instantiated or have no body
                    return elide(node);
                }
                return Visitor().VisitEachChild(node);

            case Kind.ExpressionWithTypeArguments:
            {
                var n = node.AsExpressionWithTypeArguments();
                return Factory().UpdateExpressionWithTypeArguments(n, Visitor().VisitNode(n.Expression), null);
            }

            case Kind.PropertyDeclaration:
            {
                if (compilerOptions.ExperimentalDecorators.IsTrue() && AstUtil.HasSyntacticModifier(node, ModifierFlags.Ambient | ModifierFlags.Abstract) && AstUtil.HasDecorators(node))
                {
                    // declare/abstract props with decorators must be preserved until the decorator transform can process them and remove them
                    var pd = node.AsPropertyDeclaration();
                    var updated = Factory().UpdatePropertyDeclaration(pd, Visitor().VisitModifiers(pd.Modifiers()), Visitor().VisitNode(pd.Name()), null, null, Visitor().VisitNode(pd.Initializer));
                    if (updated != node && !AstUtil.HasSyntacticModifier(node, ModifierFlags.Ambient))
                    {
                        // `abstract` is elided by VisitModifiers; mark the rebuilt node ambient so the decorator transform
                        // erases the field and treats its computed name like a `declare` property's.
                        updated.Flags |= NodeFlags.Ambient;
                    }
                    return updated;
                }
                if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Ambient | ModifierFlags.Abstract))
                {
                    // TypeScript `declare` fields are elided
                    return null;
                }
                var n = node.AsPropertyDeclaration();
                return Factory().UpdatePropertyDeclaration(n, Visitor().VisitModifiers(n.Modifiers()), Visitor().VisitNode(n.Name()), null, null, Visitor().VisitNode(n.Initializer));
            }

            case Kind.Constructor:
            {
                var n = node.AsConstructorDeclaration();
                if (AstUtil.NodeIsMissing(n.Body))
                {
                    // TypeScript overloads are elided
                    return null;
                }
                return Factory().UpdateConstructorDeclaration(n, null, null, Visitor().VisitNodes(n.Parameters), null, null, Visitor().VisitNode(n.Body));
            }

            case Kind.MethodDeclaration:
            {
                var n = node.AsMethodDeclaration();
                if (AstUtil.NodeIsMissing(n.Body))
                {
                    // TypeScript overloads are elided
                    return null;
                }
                return Factory().UpdateMethodDeclaration(n, Visitor().VisitModifiers(n.Modifiers()), n.AsteriskToken, Visitor().VisitNode(n.Name()), null, null, Visitor().VisitNodes(n.Parameters), null, null, Visitor().VisitNode(n.Body));
            }

            case Kind.GetAccessor:
            {
                var n = node.AsGetAccessorDeclaration();
                if (AstUtil.NodeIsMissing(n.Body) && AstUtil.HasSyntacticModifier(node, ModifierFlags.Abstract))
                {
                    // Abstract accessors are elided
                    return null;
                }
                var body = Visitor().VisitNode(n.Body);
                if (body == null)
                {
                    body = Factory().NewBlock(Factory().NewNodeList(null), false);
                }
                return Factory().UpdateGetAccessorDeclaration(n, Visitor().VisitModifiers(n.Modifiers()), Visitor().VisitNode(n.Name()), null, Visitor().VisitNodes(n.Parameters), null, null, body);
            }

            case Kind.SetAccessor:
            {
                var n = node.AsSetAccessorDeclaration();
                if (AstUtil.NodeIsMissing(n.Body) && AstUtil.HasSyntacticModifier(node, ModifierFlags.Abstract))
                {
                    // Abstract accessors are elided
                    return null;
                }
                var body = Visitor().VisitNode(n.Body);
                if (body == null)
                {
                    body = Factory().NewBlock(Factory().NewNodeList(null), false);
                }
                return Factory().UpdateSetAccessorDeclaration(n, Visitor().VisitModifiers(n.Modifiers()), Visitor().VisitNode(n.Name()), null, Visitor().VisitNodes(n.Parameters), null, null, body);
            }

            case Kind.VariableDeclaration:
            {
                var n = node.AsVariableDeclaration();
                var updated = Factory().UpdateVariableDeclaration(n, Visitor().VisitNode(n.Name()), null, null, Visitor().VisitNode(n.Initializer));
                if (n.Type != null)
                {
                    EmitContext().SetTypeNode(updated.AsVariableDeclaration().Name(), n.Type);
                }
                return updated;
            }

            case Kind.HeritageClause:
            {
                var n = node.AsHeritageClause();
                if (n.Token == Kind.ImplementsKeyword)
                {
                    // TypeScript `implements` clauses are elided
                    return null;
                }
                return Factory().UpdateHeritageClause(n, n.Token, Visitor().VisitNodes(n.Types));
            }

            case Kind.ClassDeclaration:
            {
                var n = node.AsClassDeclaration();
                return Factory().UpdateClassDeclaration(n, Visitor().VisitModifiers(n.Modifiers()), Visitor().VisitNode(n.Name()), null, Visitor().VisitNodes(n.HeritageClauses), Visitor().VisitNodes(n.Members));
            }

            case Kind.ClassExpression:
            {
                var n = node.AsClassExpression();
                return Factory().UpdateClassExpression(n, Visitor().VisitModifiers(n.Modifiers()), Visitor().VisitNode(n.Name()), null, Visitor().VisitNodes(n.HeritageClauses), Visitor().VisitNodes(n.Members));
            }

            case Kind.FunctionDeclaration:
            {
                var n = node.AsFunctionDeclaration();
                if (AstUtil.NodeIsMissing(n.Body))
                {
                    // TypeScript overloads are elided
                    return elide(node);
                }
                return Factory().UpdateFunctionDeclaration(n, Visitor().VisitModifiers(n.Modifiers()), n.AsteriskToken, Visitor().VisitNode(n.Name()), null, Visitor().VisitNodes(n.Parameters), null, null, Visitor().VisitNode(n.Body));
            }

            case Kind.FunctionExpression:
            {
                var n = node.AsFunctionExpression();
                return Factory().UpdateFunctionExpression(n, Visitor().VisitModifiers(n.Modifiers()), n.AsteriskToken, Visitor().VisitNode(n.Name()), null, Visitor().VisitNodes(n.Parameters), null, null, Visitor().VisitNode(n.Body));
            }

            case Kind.ArrowFunction:
            {
                var n = node.AsArrowFunction();
                return Factory().UpdateArrowFunction(n, Visitor().VisitModifiers(n.Modifiers()), null, Visitor().VisitNodes(n.Parameters), null, null, n.EqualsGreaterThanToken, Visitor().VisitNode(n.Body));
            }

            case Kind.Parameter:
            {
                if (AstUtil.IsThisParameter(node))
                {
                    // TypeScript `this` parameters are elided
                    return null;
                }
                var n = node.AsParameterDeclaration();
                // preserve parameter property modifiers to be handled by the runtime transformer
                ModifierList modifiers = null;
                if (AstUtil.IsParameterPropertyDeclaration(node, parentNode))
                {
                    modifiers = TransformersUtil.ExtractModifiers(EmitContext(), n.Modifiers(), ModifierFlags.ParameterPropertyModifier);
                }
                // preserve decorators for the decorator transforms
                if (AstUtil.HasDecorators(node))
                {
                    var decorators = node.Decorators();
                    var (visited, _) = Visitor().VisitSlice(decorators);
                    if (modifiers == null)
                    {
                        modifiers = Factory().NewModifierList(visited);
                    }
                    else
                    {
                        modifiers = Factory().NewModifierList([.. modifiers.Nodes, .. visited ?? []]);
                    }
                }
                return Factory().UpdateParameterDeclaration(n, modifiers, n.DotDotDotToken, Visitor().VisitNode(n.Name()), null, null, Visitor().VisitNode(n.Initializer));
            }

            case Kind.CallExpression:
            {
                var n = node.AsCallExpression();
                return Factory().UpdateCallExpression(n, Visitor().VisitNode(n.Expression), n.QuestionDotToken, null, Visitor().VisitNodes(n.Arguments), n.Flags);
            }

            case Kind.NewExpression:
            {
                var n = node.AsNewExpression();
                return Factory().UpdateNewExpression(n, Visitor().VisitNode(n.Expression), null, Visitor().VisitNodes(n.Arguments));
            }

            case Kind.TaggedTemplateExpression:
            {
                var n = node.AsTaggedTemplateExpression();
                return Factory().UpdateTaggedTemplateExpression(n, Visitor().VisitNode(n.Tag), n.QuestionDotToken, null, Visitor().VisitNode(n.Template), n.Flags);
            }

            case Kind.NonNullExpression:
            case Kind.TypeAssertionExpression:
            case Kind.AsExpression:
            case Kind.SatisfiesExpression:
            {
                var partial = Factory().NewPartiallyEmittedExpression(Visitor().VisitNode(node.Expression()));
                EmitContext().SetOriginal(partial, node);
                partial.Loc = node.Loc;
                return partial;
            }

            case Kind.ParenthesizedExpression:
                if (!AstUtil.IsJSDocTypeAssertion(node))
                {
                    var n = node.AsParenthesizedExpression();
                    var expression = AstUtil.SkipOuterExpressions(n.Expression, OuterExpressionKinds.OEKAllExceptAssertionsOrExpressionsWithTypeArguments);
                    if (AstUtil.IsAssertionExpression(expression) || AstUtil.IsSatisfiesExpression(expression))
                    {
                        var partial = Factory().NewPartiallyEmittedExpression(Visitor().VisitNode(n.Expression));
                        EmitContext().SetOriginal(partial, node);
                        partial.Loc = node.Loc;
                        return partial;
                    }
                }
                return Visitor().VisitEachChild(node);

            case Kind.JsxSelfClosingElement:
            {
                var n = node.AsJsxSelfClosingElement();
                return Factory().UpdateJsxSelfClosingElement(n, Visitor().VisitNode(n.TagName), null, Visitor().VisitNode(n.Attributes));
            }

            case Kind.JsxOpeningElement:
            {
                var n = node.AsJsxOpeningElement();
                return Factory().UpdateJsxOpeningElement(n, Visitor().VisitNode(n.TagName), null, Visitor().VisitNode(n.Attributes));
            }

            case Kind.ImportEqualsDeclaration:
            {
                var n = node.AsImportEqualsDeclaration();
                if (n.IsTypeOnly)
                {
                    // elide type-only imports
                    return null;
                }
                return Visitor().VisitEachChild(node);
            }

            case Kind.ImportDeclaration:
            {
                var n = node.AsImportDeclaration();
                if (n.ImportClause == null)
                {
                    // Do not elide a side-effect only import declaration.
                    //  import "foo";
                    return node;
                }
                var importClause = Visitor().VisitNode(n.ImportClause);
                if (importClause == null)
                {
                    return null;
                }
                return Factory().UpdateImportDeclaration(n, n.Modifiers(), importClause, n.ModuleSpecifier, n.Attributes);
            }

            case Kind.ImportClause:
            {
                var n = node.AsImportClause();
                if (n.IsTypeOnly())
                {
                    // Always elide type-only imports
                    return null;
                }
                var name = n.Name();
                var namedBindings = Visitor().VisitNode(n.NamedBindings);
                // Empty {} due to type-only import erasure can be skipped if there is also a default import
                if (name != null && namedBindings != null && AstUtil.IsNamedImports(namedBindings) &&
                    namedBindings.AsNamedImports().Elements.Nodes.Length == 0 &&
                    n.NamedBindings.AsNamedImports().Elements.Nodes.Length != 0)
                {
                    // the default binding keeps the import; a source-written {} is left as is
                    namedBindings = null;
                }
                if (name == null && namedBindings == null)
                {
                    // all import bindings were elided
                    return null;
                }
                return Factory().UpdateImportClause(n, n.PhaseModifier, name, namedBindings);
            }

            case Kind.NamedImports:
            {
                var n = node.AsNamedImports();
                if (n.Elements.Nodes.Length == 0)
                {
                    // Do not elide a side-effect only import declaration.
                    return node;
                }
                var elements = Visitor().VisitNodes(n.Elements);
                if (!compilerOptions.VerbatimModuleSyntax.IsTrue() && elements.Nodes.Length == 0)
                {
                    // all import specifiers were elided
                    return null;
                }
                return Factory().UpdateNamedImports(n, elements);
            }

            case Kind.ImportSpecifier:
            {
                var n = node.AsImportSpecifier();
                if (n.IsTypeOnly)
                {
                    // elide type-only or unused imports
                    return null;
                }
                return node;
            }

            case Kind.ExportDeclaration:
            {
                var n = node.AsExportDeclaration();
                if (n.IsTypeOnly)
                {
                    // elide type-only exports
                    return null;
                }
                Node exportClause = null;
                if (n.ExportClause != null)
                {
                    exportClause = Visitor().VisitNode(n.ExportClause);
                    if (exportClause == null)
                    {
                        // all export bindings were elided
                        return null;
                    }
                }
                return Factory().UpdateExportDeclaration(n, null /*modifiers*/, false /*isTypeOnly*/, exportClause, Visitor().VisitNode(n.ModuleSpecifier), Visitor().VisitNode(n.Attributes));
            }

            case Kind.NamedExports:
            {
                var n = node.AsNamedExports();
                if (n.Elements.Nodes.Length == 0)
                {
                    // Do not elide an empty export declaration.
                    return node;
                }

                var elements = Visitor().VisitNodes(n.Elements);
                if (!compilerOptions.VerbatimModuleSyntax.IsTrue() && elements.Nodes.Length == 0)
                {
                    // all export specifiers were elided
                    return null;
                }
                return Factory().UpdateNamedExports(n, elements);
            }

            case Kind.ExportSpecifier:
            {
                var n = node.AsExportSpecifier();
                if (n.IsTypeOnly)
                {
                    // elide unused export
                    return null;
                }
                return node;
            }

            case Kind.ExportAssignment:
            {
                var n = node.AsExportAssignment();
                return Factory().UpdateExportAssignment(n, Visitor().VisitModifiers(n.Modifiers()), n.IsExportEquals, null, Visitor().VisitNode(n.Expression));
            }

            case Kind.EnumDeclaration:
            {
                if (!AstUtil.IsEnumConst(node))
                {
                    return Visitor().VisitEachChild(node);
                }
                if (!compilerOptions.ShouldPreserveConstEnums())
                {
                    return node;
                }
                // Preserve the const modifier for the runtime syntax transform.
                var n = node.AsEnumDeclaration();
                return Factory().UpdateEnumDeclaration(n, n.Modifiers(), n.Name(), Visitor().VisitNodes(n.Members));
            }

            default:
                return Visitor().VisitEachChild(node);
        }
    }
}
