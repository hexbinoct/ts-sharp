// Ported from TypeScript v7.1.2: tsc/internal/transformers/moduletransforms/esmodule.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.TsPath;

namespace TsSharp.Transformers.ModuleTransforms;

public sealed partial class ESModuleTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal ReferenceResolver resolver;
    internal Func<HasFileName, ModuleKind> getEmitModuleFormatOfFile;
    internal ExtensionRewrite[] contentMapperExtensionRewrites;
    internal Func<RootedFilePath, string> contentMapperExtensionForFileName;
    internal CaseSensitivity caseSensitivity;
    internal SourceFile currentSourceFile;
    internal importRequireStatements importRequireStatements;
    internal Dictionary<string, Node> helperNameSubstitutions;
}

internal sealed class importRequireStatements
{
    internal Node[] statements;
    internal Node requireHelperName;
}

public static partial class ModuleTransformsUtil
{
    public static Transformer NewESModuleTransformer(TransformOptions opts)
    {
        var compilerOptions = opts.CompilerOptions;
        var tx = new ESModuleTransformer { compilerOptions = compilerOptions, resolver = opts.Resolver, getEmitModuleFormatOfFile = opts.GetEmitModuleFormatOfFile, contentMapperExtensionRewrites = opts.ContentMapperExtensionRewrites, caseSensitivity = opts.CaseSensitivity };
        tx.contentMapperExtensionForFileName = opts.ContentMapperExtensionForFileName;
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

public sealed partial class ESModuleTransformer
{
    /// <summary>Visits source elements that are not top-level or top-level nested statements.</summary>
    internal Node visit(Node node)
    {
        switch (node.Kind)
        {
            case Kind.SourceFile:
                node = visitSourceFile(node.AsSourceFile());
                break;
            case Kind.ImportDeclaration:
                node = visitImportDeclaration(node.AsImportDeclaration());
                break;
            case Kind.ImportEqualsDeclaration:
                node = visitImportEqualsDeclaration(node.AsImportEqualsDeclaration());
                break;
            case Kind.ExportAssignment:
                node = visitExportAssignment(node.AsExportAssignment());
                break;
            case Kind.ExportDeclaration:
                node = visitExportDeclaration(node.AsExportDeclaration());
                break;
            case Kind.CallExpression:
                node = visitCallExpression(node.AsCallExpression());
                break;
            default:
                node = Visitor().VisitEachChild(node);
                break;
        }
        return node;
    }

    internal Node visitSourceFile(SourceFile node)
    {
        if (node.IsDeclarationFile ||
            !(AstUtil.IsExternalModule(node) || compilerOptions.GetIsolatedModules()))
        {
            return node.AsNode();
        }

        currentSourceFile = node;
        importRequireStatements = null;

        var result = Visitor().VisitEachChild(node.AsNode()).AsSourceFile();
        EmitContext().AddEmitHelper(result.AsNode(), EmitContext().ReadEmitHelpers());

        var externalHelpersImportDeclaration = ModuleTransformsUtil.createExternalHelpersImportDeclarationIfNeeded(EmitContext(), result, compilerOptions, getEmitModuleFormatOfFile(node), false /*hasExportStarsToExportValues*/, false /*hasImportStar*/, false /*hasImportDefault*/);
        if (externalHelpersImportDeclaration != null || importRequireStatements != null)
        {
            var (prologue, rest) = Factory().SplitStandardPrologue(result.Statements.Nodes);
            (var custom, rest) = Factory().SplitCustomPrologue(rest);
            var statements = new List<Node>(prologue.ToArray());
            statements.AddRange(custom);
            if (externalHelpersImportDeclaration != null)
            {
                // The helpers import must be visited so that `import x = require("tslib")`
                // (TypeScript-only syntax) is transformed to `const x = require("tslib")`
                // for CJS output files via visitImportEqualsDeclaration.
                statements.Add(Visitor().VisitNode(externalHelpersImportDeclaration));
            }
            if (importRequireStatements != null)
            {
                statements.AddRange(importRequireStatements.statements);
            }
            statements.AddRange(rest);
            var statementList = Factory().NewNodeList(statements.ToArray());
            statementList.Loc = result.Statements.Loc;
            result = Factory().UpdateSourceFile(result, statementList, node.EndOfFileToken).AsSourceFile();
        }

        if (AstUtil.IsExternalModule(result) &&
            compilerOptions.GetEmitModuleKind() != ModuleKind.Preserve &&
            !CoreUtil.Some<Node>(result.Statements.Nodes, AstUtil.IsExternalModuleIndicator))
        {
            var statements = new List<Node>(result.Statements.Nodes.ToArray());
            statements.Add(ModuleTransformsUtil.createEmptyImports(Factory()));
            var statementList = Factory().NewNodeList(statements.ToArray());
            statementList.Loc = result.Statements.Loc;
            result = Factory().UpdateSourceFile(result, statementList, node.EndOfFileToken).AsSourceFile();
        }

        importRequireStatements = null;
        currentSourceFile = null;
        return result.AsNode();
    }

    internal Node visitImportDeclaration(ImportDeclaration node)
    {
        if (!compilerOptions.RewriteRelativeImportExtensions.IsTrue())
        {
            return node.AsNode();
        }
        var updatedModuleSpecifier = ModuleTransformsUtil.rewriteModuleSpecifier(EmitContext(), node.ModuleSpecifier, compilerOptions, contentMapperExtensionRewrites, caseSensitivity, currentSourceFile, contentMapperExtensionForFileName);
        return Factory().UpdateImportDeclaration(
            node,
            null, /*modifiers*/
            Visitor().VisitNode(node.ImportClause),
            updatedModuleSpecifier,
            Visitor().VisitNode(node.Attributes));
    }

    internal Node visitImportEqualsDeclaration(ImportEqualsDeclaration node)
    {
        // Though an error in es2020 modules, in node-flavor es2020 modules, we can helpfully transform this to a synthetic `require` call
        // To give easy access to a synchronous `require` in node-flavor esm. We do the transform even in scenarios where we error, but `import.meta.url`
        // is available, just because the output is reasonable for a node-like runtime.
        if (compilerOptions.GetEmitModuleKind() < ModuleKind.Node16)
        {
            return null;
        }

        if (!AstUtil.IsExternalModuleImportEqualsDeclaration(node.AsNode()))
        {
            throw new InvalidOperationException("import= for internal module references should be handled in an earlier transformer.");
        }

        var varStatement = Factory().NewVariableStatement(
            null, /*modifiers*/
            Factory().NewVariableDeclarationList(
                Factory().NewNodeList([
                    Factory().NewVariableDeclaration(
                        node.Name().Clone(Factory()),
                        null, /*exclamationToken*/
                        null, /*type*/
                        createRequireCall(node.AsNode())),
                ]),
                NodeFlags.Const));
        EmitContext().SetOriginal(varStatement, node.AsNode());
        EmitContext().AssignCommentAndSourceMapRanges(varStatement, node.AsNode());

        var statements = new List<Node>();
        statements.Add(varStatement);
        statements = appendExportsOfImportEqualsDeclaration(statements, node);
        return TransformersUtil.SingleOrMany(statements.ToArray(), Factory());
    }

    internal List<Node> appendExportsOfImportEqualsDeclaration(List<Node> statements, ImportEqualsDeclaration node)
    {
        if (AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export))
        {
            statements.Add(Factory().NewExportDeclaration(
                null, /*modifiers*/
                false, /*isTypeOnly*/
                Factory().NewNamedExports(
                    Factory().NewNodeList([
                        Factory().NewExportSpecifier(
                            false, /*isTypeOnly*/
                            null, /*propertyName*/
                            node.Name().Clone(Factory())),
                    ])),
                null, /*moduleSpecifier*/
                null /*attributes*/));
        }
        return statements;
    }

    internal Node visitExportAssignment(ExportAssignment node)
    {
        if (!node.IsExportEquals)
        {
            return Visitor().VisitEachChild(node.AsNode());
        }
        if (compilerOptions.GetEmitModuleKind() != ModuleKind.Preserve)
        {
            // Elide `export=` as it is not legal with --module ES6
            return null;
        }
        var statement = Factory().NewExpressionStatement(
            Factory().NewAssignmentExpression(
                Factory().NewPropertyAccessExpression(
                    Factory().NewIdentifier("module"),
                    null, /*questionDotToken*/
                    Factory().NewIdentifier("exports"),
                    NodeFlags.None),
                Visitor().VisitNode(node.Expression)));
        EmitContext().SetOriginal(statement, node.AsNode());
        return statement;
    }

    internal Node visitExportDeclaration(ExportDeclaration node)
    {
        if (node.ModuleSpecifier == null)
        {
            return node.AsNode();
        }

        var updatedModuleSpecifier = ModuleTransformsUtil.rewriteModuleSpecifier(EmitContext(), node.ModuleSpecifier, compilerOptions, contentMapperExtensionRewrites, caseSensitivity, currentSourceFile, contentMapperExtensionForFileName);
        if (compilerOptions.Module > ModuleKind.ES2015 || node.ExportClause == null || !AstUtil.IsNamespaceExport(node.ExportClause))
        {
            // Either ill-formed or don't need to be transformed.
            return Factory().UpdateExportDeclaration(
                node,
                null, /*modifiers*/
                false, /*isTypeOnly*/
                node.ExportClause,
                updatedModuleSpecifier,
                Visitor().VisitNode(node.Attributes));
        }

        var oldIdentifier = node.ExportClause.Name();
        var synthName = Factory().NewGeneratedNameForNode(oldIdentifier);
        var importDecl = Factory().NewImportDeclaration(
            null, /*modifiers*/
            Factory().NewImportClause(
                Kind.Unknown, /*phaseModifier*/
                null, /*name*/
                Factory().NewNamespaceImport(synthName)),
            updatedModuleSpecifier,
            Visitor().VisitNode(node.Attributes));
        EmitContext().SetOriginal(importDecl, node.ExportClause);

        Node exportDecl;
        if (AstUtil.IsExportNamespaceAsDefaultDeclaration(node.AsNode()))
        {
            exportDecl = Factory().NewExportAssignment(null /*modifiers*/, false /*isExportEquals*/, null /*typeNode*/, synthName);
        }
        else
        {
            exportDecl = Factory().NewExportDeclaration(
                null, /*modifiers*/
                false, /*isTypeOnly*/
                Factory().NewNamedExports(
                    Factory().NewNodeList([
                        Factory().NewExportSpecifier(false /*isTypeOnly*/, synthName, oldIdentifier),
                    ])),
                null, /*moduleSpecifier*/
                null /*attributes*/);
        }
        EmitContext().SetOriginal(exportDecl, node.AsNode());
        return TransformersUtil.SingleOrMany([importDecl, exportDecl], Factory());
    }

    internal Node visitCallExpression(CallExpression node)
    {
        if (compilerOptions.RewriteRelativeImportExtensions.IsTrue() &&
            (!compilerOptions.DisableDynamicImportExtensionRewriting.IsTrue() ||
                node.Arguments.Nodes.Length > 0 && AstUtil.IsStringLiteralLike(node.Arguments.Nodes[0])))
        {
            if (AstUtil.IsImportCall(node.AsNode()) && node.Arguments.Nodes.Length > 0 ||
                AstUtil.IsInJSFile(node.AsNode()) && AstUtil.IsRequireCall(node.AsNode(), false /*requireStringLiteralLikeArgument*/))
            {
                return visitImportOrRequireCall(node);
            }
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitImportOrRequireCall(CallExpression node)
    {
        if (node.Arguments.Nodes.Length == 0)
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var expression = Visitor().VisitNode(node.Expression);

        Node argument;
        if (AstUtil.IsStringLiteralLike(node.Arguments.Nodes[0]))
        {
            argument = ModuleTransformsUtil.rewriteModuleSpecifier(EmitContext(), node.Arguments.Nodes[0], compilerOptions, contentMapperExtensionRewrites, caseSensitivity, currentSourceFile, contentMapperExtensionForFileName);
        }
        else
        {
            argument = Factory().NewRewriteRelativeImportExtensionsHelper(node.Arguments.Nodes[0], compilerOptions.Jsx == JsxEmit.Preserve, contentMapperExtensionRewrites, caseSensitivity);
        }

        var arguments = new List<Node>();
        arguments.Add(argument);

        var rest = Visitor().VisitSlice(node.Arguments.Nodes[1..]).result;
        arguments.AddRange(rest);

        var argumentList = Factory().NewNodeList(arguments.ToArray());
        argumentList.Loc = node.Arguments.Loc;
        return Factory().UpdateCallExpression(
            node,
            expression,
            node.QuestionDotToken,
            null, /*typeArguments*/
            argumentList,
            node.Flags);
    }

    internal Node createRequireCall(Node node /*ImportDeclaration | ImportEqualsDeclaration | ExportDeclaration*/)
    {
        var moduleName = ModuleTransformsUtil.getExternalModuleNameLiteral(Factory(), node, currentSourceFile, null /*host*/, null /*emitResolver*/, compilerOptions);

        var args = new List<Node>();
        if (moduleName != null)
        {
            args.Add(ModuleTransformsUtil.rewriteModuleSpecifier(EmitContext(), moduleName, compilerOptions, contentMapperExtensionRewrites, caseSensitivity, currentSourceFile, contentMapperExtensionForFileName));
        }

        if (compilerOptions.GetEmitModuleKind() == ModuleKind.Preserve)
        {
            return Factory().NewCallExpression(
                Factory().NewIdentifier("require"),
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Factory().NewNodeList(args.ToArray()),
                NodeFlags.None);
        }

        if (importRequireStatements == null)
        {
            var createRequireName = Factory().NewUniqueNameEx("_createRequire", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });
            var importStatement = Factory().NewImportDeclaration(
                null, /*modifiers*/
                Factory().NewImportClause(
                    Kind.Unknown, /*phaseModifier*/
                    null, /*name*/
                    Factory().NewNamedImports(
                        Factory().NewNodeList([
                            Factory().NewImportSpecifier(
                                false, /*isTypeOnly*/
                                Factory().NewIdentifier("createRequire"),
                                createRequireName),
                        ]))),
                Factory().NewStringLiteral("module", TokenFlags.None),
                null /*attributes*/);
            EmitContext().AddEmitFlags(importStatement, EmitFlags.EFCustomPrologue);

            var requireHelperName = Factory().NewUniqueNameEx("__require", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });
            var requireStatement = Factory().NewVariableStatement(
                null, /*modifiers*/
                Factory().NewVariableDeclarationList(
                    Factory().NewNodeList([
                        Factory().NewVariableDeclaration(
                            requireHelperName,
                            null, /*exclamationToken*/
                            null, /*type*/
                            Factory().NewCallExpression(
                                createRequireName.Clone(Factory()),
                                null, /*questionDotToken*/
                                null, /*typeArguments*/
                                Factory().NewNodeList([
                                    Factory().NewPropertyAccessExpression(
                                        Factory().NewMetaProperty(Kind.ImportKeyword, Factory().NewIdentifier("meta")),
                                        null, /*questionDotToken*/
                                        Factory().NewIdentifier("url"),
                                        NodeFlags.None),
                                ]),
                                NodeFlags.None)),
                    ]),
                    NodeFlags.Const));
            EmitContext().AddEmitFlags(requireStatement, EmitFlags.EFCustomPrologue);
            importRequireStatements = new importRequireStatements
            {
                statements = [importStatement, requireStatement],
                requireHelperName = requireHelperName,
            };
        }

        return Factory().NewCallExpression(
            importRequireStatements.requireHelperName.Clone(Factory()),
            null, /*questionDotToken*/
            null, /*typeArguments*/
            Factory().NewNodeList(args.ToArray()),
            NodeFlags.None);
    }
}
