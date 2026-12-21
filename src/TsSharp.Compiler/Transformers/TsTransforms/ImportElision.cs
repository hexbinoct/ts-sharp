// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/importelision.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;

namespace TsSharp.Transformers.TsTransforms;

public sealed partial class ImportElisionTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal SourceFile currentSourceFile;
    internal EmitResolver emitResolver;
}

public static partial class TsTransformsUtil
{
    public static Transformer NewImportElisionTransformer(TransformOptions opt)
    {
        var compilerOptions = opt.CompilerOptions;
        var emitContext = opt.Context;
        if (compilerOptions.VerbatimModuleSyntax.IsTrue())
        {
            throw new InvalidOperationException("ImportElisionTransformer should not be used with VerbatimModuleSyntax");
        }
        var tx = new ImportElisionTransformer { compilerOptions = compilerOptions, emitResolver = opt.EmitResolver };
        return tx.NewTransformer(tx.visit, emitContext);
    }
}

public sealed partial class ImportElisionTransformer
{
    internal Node visit(Node node)
    {
        if (AstUtil.IsSourceFile(node) && emitResolver != null)
        {
            emitResolver.MarkLinkedReferencesRecursively(EmitContext().MostOriginal(node).AsSourceFile());
        }

        switch (node.Kind)
        {
            case Kind.ImportEqualsDeclaration:
                if (AstUtil.IsExternalModuleImportEqualsDeclaration(node))
                {
                    if (!shouldEmitAliasDeclaration(node))
                    {
                        return null;
                    }
                }
                else
                {
                    if (!shouldEmitImportEqualsDeclaration(node.AsImportEqualsDeclaration()))
                    {
                        return null;
                    }
                }
                return Visitor().VisitEachChild(node);
            case Kind.ImportDeclaration:
            {
                var n = node.AsImportDeclaration();
                // Do not elide a side-effect only import declaration.
                //  import "foo";
                if (n.ImportClause != null)
                {
                    var importClause = Visitor().VisitNode(n.ImportClause);
                    if (importClause == null)
                    {
                        return null;
                    }
                    return Factory().UpdateImportDeclaration(n, n.Modifiers(), importClause, n.ModuleSpecifier, Visitor().VisitNode(n.Attributes));
                }
                return Visitor().VisitEachChild(node);
            }
            case Kind.ImportClause:
            {
                var n = node.AsImportClause();
                var name = CoreUtil.IfElse(shouldEmitAliasDeclaration(node), n.Name(), null);
                var namedBindings = Visitor().VisitNode(n.NamedBindings);
                if (name == null && namedBindings == null)
                {
                    // all import bindings were elided
                    return null;
                }
                return Factory().UpdateImportClause(n, n.PhaseModifier, name, namedBindings);
            }
            case Kind.NamespaceImport:
                if (!shouldEmitAliasDeclaration(node))
                {
                    // elide unused imports
                    return null;
                }
                return node;
            case Kind.NamedImports:
            {
                var n = node.AsNamedImports();
                var elements = Visitor().VisitNodes(n.Elements);
                if (elements.Nodes.Length == 0)
                {
                    // all import specifiers were elided
                    return null;
                }
                return Factory().UpdateNamedImports(n, elements);
            }
            case Kind.ImportSpecifier:
                if (!shouldEmitAliasDeclaration(node))
                {
                    // elide type-only or unused imports
                    return null;
                }
                return node;
            case Kind.ExportAssignment:
                if (!compilerOptions.VerbatimModuleSyntax.IsTrue() && !isValueAliasDeclaration(node))
                {
                    // elide unused import
                    return null;
                }
                return Visitor().VisitEachChild(node);
            case Kind.ExportDeclaration:
            {
                var n = node.AsExportDeclaration();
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
                var elements = Visitor().VisitNodes(n.Elements);
                if (elements.Nodes.Length == 0)
                {
                    // all export specifiers were elided
                    return null;
                }
                return Factory().UpdateNamedExports(n, elements);
            }
            case Kind.ExportSpecifier:
                if (!isValueAliasDeclaration(node))
                {
                    // elide unused export
                    return null;
                }
                return node;
            case Kind.SourceFile:
            {
                var savedCurrentSourceFile = currentSourceFile;
                currentSourceFile = node.AsSourceFile();
                node = Visitor().VisitEachChild(node);
                currentSourceFile = savedCurrentSourceFile;
                return node;
            }
            case Kind.ModuleDeclaration:
            case Kind.ModuleBlock:
                return Visitor().VisitEachChild(node);
            default:
                return node;
        }
    }

    internal bool shouldEmitAliasDeclaration(Node node)
    {
        return AstUtil.IsInJSFile(node) || isReferencedAliasDeclaration(node);
    }

    internal bool shouldEmitImportEqualsDeclaration(ImportEqualsDeclaration node)
    {
        // preserve old compiler's behavior: emit import declaration (even if we do not consider them referenced) when
        // - current file is not external module
        // - import declaration is top level and target is value imported by entity name
        return shouldEmitAliasDeclaration(node.AsNode()) || (!AstUtil.IsExternalModule(currentSourceFile) && isTopLevelValueImportEqualsWithEntityName(node.AsNode()));
    }

    internal bool isReferencedAliasDeclaration(Node node)
    {
        node = EmitContext().ParseNode(node);
        return node == null || emitResolver.IsReferencedAliasDeclaration(node);
    }

    internal bool isValueAliasDeclaration(Node node)
    {
        node = EmitContext().ParseNode(node);
        return node == null || emitResolver.IsValueAliasDeclaration(node);
    }

    internal bool isTopLevelValueImportEqualsWithEntityName(Node node)
    {
        node = EmitContext().ParseNode(node);
        return node != null && emitResolver.IsTopLevelValueImportEqualsWithEntityName(node);
    }
}
