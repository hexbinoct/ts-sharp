// Ported from TypeScript v7.1.2: tsc/internal/transformers/moduletransforms/commonjsmodule.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.TsPath;

namespace TsSharp.Transformers.ModuleTransforms;

public sealed partial class CommonJSModuleTransformer : Transformer
{
    internal NodeVisitor topLevelVisitor; // visits statements at top level of a module
    internal NodeVisitor topLevelNestedVisitor; // visits nested statements at top level of a module
    internal NodeVisitor discardedValueVisitor; // visits expressions whose values would be discarded at runtime
    internal NodeVisitor assignmentPatternVisitor; // visits assignment patterns in a destructuring assignment
    internal CompilerOptions compilerOptions;
    internal ReferenceResolver resolver;
    internal Func<HasFileName, ModuleKind> getEmitModuleFormatOfFile;
    internal ModuleKind moduleKind;
    internal ScriptTarget languageVersion;
    internal SourceFile currentSourceFile;
    internal externalModuleInfo currentModuleInfo;
    internal Node parentNode; // used for ancestor tracking via pushNode/popNode to detect expression identifiers
    internal Node currentNode; // used for ancestor tracking via pushNode/popNode to detect expression identifiers
    internal ExtensionRewrite[] contentMapperExtensionRewrites;
    internal Func<RootedFilePath, string> contentMapperExtensionForFileName;
    internal CaseSensitivity caseSensitivity;
}

public static partial class ModuleTransformsUtil
{
    public static Transformer NewCommonJSModuleTransformer(TransformOptions opts)
    {
        var compilerOptions = opts.CompilerOptions;
        var emitContext = opts.Context;
        var tx = new CommonJSModuleTransformer { compilerOptions = compilerOptions, resolver = opts.Resolver, getEmitModuleFormatOfFile = opts.GetEmitModuleFormatOfFile, contentMapperExtensionRewrites = opts.ContentMapperExtensionRewrites, caseSensitivity = opts.CaseSensitivity };
        tx.contentMapperExtensionForFileName = opts.ContentMapperExtensionForFileName;
        tx.topLevelVisitor = emitContext.NewNodeVisitor(tx.visitTopLevel);
        tx.topLevelNestedVisitor = emitContext.NewNodeVisitor(tx.visitTopLevelNested);
        tx.discardedValueVisitor = emitContext.NewNodeVisitor(tx.visitDiscardedValue);
        tx.assignmentPatternVisitor = emitContext.NewNodeVisitor(tx.visitAssignmentPattern);
        tx.languageVersion = compilerOptions.GetEmitScriptTarget();
        tx.moduleKind = compilerOptions.GetEmitModuleKind();
        return tx.NewTransformer(tx.visit, emitContext);
    }
}

public sealed partial class CommonJSModuleTransformer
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

    /// <summary>Visits a node at the top level of the source file.</summary>
    internal Node visitTopLevel(Node node)
    {
        var grandparentNode = pushNode(node);
        try
        {
            switch (node.Kind)
            {
                case Kind.ImportDeclaration:
                    node = visitTopLevelImportDeclaration(node.AsImportDeclaration());
                    break;
                case Kind.ImportEqualsDeclaration:
                    node = visitTopLevelImportEqualsDeclaration(node.AsImportEqualsDeclaration());
                    break;
                case Kind.ExportDeclaration:
                    node = visitTopLevelExportDeclaration(node.AsExportDeclaration());
                    break;
                case Kind.ExportAssignment:
                    node = visitTopLevelExportAssignment(node.AsExportAssignment());
                    break;
                case Kind.FunctionDeclaration:
                    node = visitTopLevelFunctionDeclaration(node.AsFunctionDeclaration());
                    break;
                case Kind.ClassDeclaration:
                    node = visitTopLevelClassDeclaration(node.AsClassDeclaration());
                    break;
                case Kind.VariableStatement:
                    node = visitTopLevelVariableStatement(node.AsVariableStatement());
                    break;
                default:
                    node = visitTopLevelNestedNoStack(node);
                    break;
            }
            return node;
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    /// <summary>Visits nested elements at the top-level of a module.</summary>
    internal Node visitTopLevelNested(Node node)
    {
        var grandparentNode = pushNode(node);
        try
        {
            return visitTopLevelNestedNoStack(node);
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    /// <summary>Visits nested elements at the top-level of a module without ancestor tracking.</summary>
    internal Node visitTopLevelNestedNoStack(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableStatement:
                node = visitTopLevelVariableStatement(node.AsVariableStatement());
                break;
            case Kind.ForStatement:
                node = visitTopLevelNestedForStatement(node.AsForStatement());
                break;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                node = visitTopLevelNestedForInOrOfStatement(node.AsForInOrOfStatement());
                break;
            case Kind.DoStatement:
                node = visitTopLevelNestedDoStatement(node.AsDoStatement());
                break;
            case Kind.WhileStatement:
                node = visitTopLevelNestedWhileStatement(node.AsWhileStatement());
                break;
            case Kind.LabeledStatement:
                node = visitTopLevelNestedLabeledStatement(node.AsLabeledStatement());
                break;
            case Kind.WithStatement:
                node = visitTopLevelNestedWithStatement(node.AsWithStatement());
                break;
            case Kind.IfStatement:
                node = visitTopLevelNestedIfStatement(node.AsIfStatement());
                break;
            case Kind.SwitchStatement:
                node = visitTopLevelNestedSwitchStatement(node.AsSwitchStatement());
                break;
            case Kind.CaseBlock:
                node = visitTopLevelNestedCaseBlock(node.AsCaseBlock());
                break;
            case Kind.CaseClause:
            case Kind.DefaultClause:
                node = visitTopLevelNestedCaseOrDefaultClause(node);
                break;
            case Kind.TryStatement:
                node = visitTopLevelNestedTryStatement(node.AsTryStatement());
                break;
            case Kind.CatchClause:
                node = visitTopLevelNestedCatchClause(node.AsCatchClause());
                break;
            case Kind.Block:
                node = visitTopLevelNestedBlock(node.AsBlock());
                break;
            default:
                node = visitNoStack(node, false /*resultIsDiscarded*/);
                break;
        }
        return node;
    }

    /// <summary>Visits source elements that are not top-level or top-level nested statements.</summary>
    internal Node visit(Node node)
    {
        var grandparentNode = pushNode(node);
        try
        {
            return visitNoStack(node, false /*resultIsDiscarded*/);
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    /// <summary>Visits source elements that are not top-level or top-level nested statements without ancestor tracking.</summary>
    internal Node visitNoStack(Node node, bool resultIsDiscarded)
    {
        // This visitor does not need to descend into the tree if there are no dynamic imports or identifiers in the subtree
        if (!AstUtil.IsSourceFile(node) && (node.SubtreeFacts() & (SubtreeFacts.SubtreeContainsDynamicImport | SubtreeFacts.SubtreeContainsIdentifier)) == 0)
        {
            return node;
        }

        switch (node.Kind)
        {
            case Kind.SourceFile:
                node = visitSourceFile(node.AsSourceFile());
                break;
            case Kind.ForStatement:
                node = visitForStatement(node.AsForStatement());
                break;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                node = visitForInOrOfStatement(node.AsForInOrOfStatement());
                break;
            case Kind.ExpressionStatement:
                node = visitExpressionStatement(node.AsExpressionStatement());
                break;
            case Kind.VoidExpression:
                node = visitVoidExpression(node.AsVoidExpression());
                break;
            case Kind.ParenthesizedExpression:
                node = visitParenthesizedExpression(node.AsParenthesizedExpression(), resultIsDiscarded);
                break;
            case Kind.PartiallyEmittedExpression:
                node = visitPartiallyEmittedExpression(node.AsPartiallyEmittedExpression(), resultIsDiscarded);
                break;
            case Kind.CallExpression:
                node = visitCallExpression(node.AsCallExpression());
                break;
            case Kind.TaggedTemplateExpression:
                node = visitTaggedTemplateExpression(node.AsTaggedTemplateExpression());
                break;
            case Kind.BinaryExpression:
                node = visitBinaryExpression(node.AsBinaryExpression(), resultIsDiscarded);
                break;
            case Kind.PrefixUnaryExpression:
                node = visitPrefixUnaryExpression(node.AsPrefixUnaryExpression(), resultIsDiscarded);
                break;
            case Kind.PostfixUnaryExpression:
                node = visitPostfixUnaryExpression(node.AsPostfixUnaryExpression(), resultIsDiscarded);
                break;
            case Kind.ShorthandPropertyAssignment:
                node = visitShorthandPropertyAssignment(node.AsShorthandPropertyAssignment());
                break;
            case Kind.Identifier:
                node = visitIdentifier(node);
                break;
            default:
                node = Visitor().VisitEachChild(node);
                break;
        }

        return node;
    }

    /// <summary>Visits source elements whose value is discarded if they are expressions.</summary>
    internal Node visitDiscardedValue(Node node)
    {
        var grandparentNode = pushNode(node);
        try
        {
            return visitNoStack(node, true /*resultIsDiscarded*/);
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    internal Node visitAssignmentPattern(Node node)
    {
        var grandparentNode = pushNode(node);
        try
        {
            return visitAssignmentPatternNoStack(node);
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    internal Node visitAssignmentPatternNoStack(Node node)
    {
        switch (node.Kind)
        {
            // AssignmentPattern
            case Kind.ObjectLiteralExpression:
            case Kind.ArrayLiteralExpression:
                node = assignmentPatternVisitor.VisitEachChild(node);
                break;

            // AssignmentProperty
            case Kind.PropertyAssignment:
                node = visitAssignmentProperty(node.AsPropertyAssignment());
                break;
            case Kind.ShorthandPropertyAssignment:
                node = visitShorthandAssignmentProperty(node.AsShorthandPropertyAssignment());
                break;

            // AssignmentRestProperty
            case Kind.SpreadAssignment:
                node = visitAssignmentRestProperty(node.AsSpreadAssignment());
                break;

            // AssignmentRestElement
            case Kind.SpreadElement:
                node = visitAssignmentRestElement(node.AsSpreadElement());
                break;

            // AssignmentElement
            default:
                if (AstUtil.IsExpression(node))
                {
                    node = visitAssignmentElement(node);
                    break;
                }

                node = visitNoStack(node, false /*resultIsDiscarded*/);
                break;
        }
        return node;
    }

    internal Node visitSourceFile(SourceFile node)
    {
        if (node.IsDeclarationFile ||
            !(AstUtil.IsEffectiveExternalModule(node, compilerOptions) ||
                (node.SubtreeFacts() & SubtreeFacts.SubtreeContainsDynamicImport) != 0))
        {
            return node.AsNode();
        }

        currentSourceFile = node;
        currentModuleInfo = ModuleTransformsUtil.collectExternalModuleInfo(node, compilerOptions, EmitContext(), resolver);
        var updated = transformCommonJSModule(node);
        currentSourceFile = null;
        currentModuleInfo = null;
        return updated;
    }

    internal bool shouldEmitUnderscoreUnderscoreESModule()
    {
        if (currentSourceFile.FileName().ExtensionIsOneOf(TsPathUtil.SupportedJSExtensionsFlat) &&
            currentSourceFile.CommonJSModuleIndicator != null &&
            (currentSourceFile.ExternalModuleIndicator == null || currentSourceFile.ExternalModuleIndicator.Kind == Kind.SourceFile))
        {
            return false;
        }
        if (currentModuleInfo.exportEquals == null && AstUtil.IsExternalModule(currentSourceFile))
        {
            return true;
        }
        return false;
    }

    internal Node createUnderscoreUnderscoreESModule()
    {
        var statement = Factory().NewExpressionStatement(
            Factory().NewCallExpression(
                Factory().NewPropertyAccessExpression(
                    Factory().NewIdentifier("Object"),
                    null, /*questionDotToken*/
                    Factory().NewIdentifier("defineProperty"),
                    NodeFlags.None),
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Factory().NewNodeList([
                    Factory().NewIdentifier("exports"),
                    Factory().NewStringLiteral("__esModule", TokenFlags.None),
                    Factory().NewObjectLiteralExpression(
                        Factory().NewNodeList([
                            Factory().NewPropertyAssignment(
                                null, /*modifiers*/
                                Factory().NewIdentifier("value"),
                                null, /*postfixToken*/
                                null, /*typeNode*/
                                Factory().NewTrueExpression()),
                        ]),
                        false /*multiLine*/),
                ]),
                NodeFlags.None));
        EmitContext().SetEmitFlags(statement, EmitFlags.EFCustomPrologue);
        return statement;
    }

    internal Node transformCommonJSModule(SourceFile node)
    {
        EmitContext().StartVariableEnvironment();

        // emit standard prologue directives (e.g. "use strict")
        var (prologue, rest) = Factory().SplitStandardPrologue(node.Statements.Nodes);
        var statements = new List<Node>(prologue ?? []);

        // emit custom prologues from other transformations
        (var custom, rest) = Factory().SplitCustomPrologue(rest);
        statements.AddRange(topLevelVisitor.VisitSlice(custom).result ?? []);

        // emits `Object.defineProperty(exports, "__esModule", { value: true });` at the top of the file
        if (shouldEmitUnderscoreUnderscoreESModule())
        {
            statements.Add(createUnderscoreUnderscoreESModule());
        }

        // initialize all exports to `undefined`, e.g.:
        //  exports.a = exports.b = void 0;
        if (currentModuleInfo.exportedNames != null && currentModuleInfo.exportedNames.Count > 0)
        {
            const int chunkSize = 50;
            var l = currentModuleInfo.exportedNames.Count;
            for (var i = 0; i < l; i += chunkSize)
            {
                var right = Factory().NewVoidZeroExpression();
                for (var j = i; j < Math.Min(i + chunkSize, l); j++)
                {
                    var nextId = currentModuleInfo.exportedNames[j];
                    Node left;
                    if (nextId.Kind == Kind.StringLiteral)
                    {
                        left = Factory().NewElementAccessExpression(
                            Factory().NewIdentifier("exports"),
                            null, /*questionDotToken*/
                            Factory().NewStringLiteralFromNode(nextId),
                            NodeFlags.None);
                    }
                    else
                    {
                        var name = nextId.Clone(Factory());
                        EmitContext().SetEmitFlags(name, EmitFlags.EFNoSourceMap | EmitFlags.EFNoComments);
                        left = Factory().NewPropertyAccessExpression(
                            Factory().NewIdentifier("exports"),
                            null, /*questionDotToken*/
                            name,
                            NodeFlags.None);
                    }
                    right = Factory().NewAssignmentExpression(left, right);
                }
                var statement = Factory().NewExpressionStatement(right);
                EmitContext().AddEmitFlags(statement, EmitFlags.EFCustomPrologue);
                statements.Add(statement);
            }
        }

        // initialize exports for function declarations, e.g.:
        //  exports.f = f;
        //  function f() {}
        // These are marked as custom prologue so they are ordered before the external helpers
        // import declaration (e.g., `const tslib_1 = require("tslib")`), matching TypeScript's emit order.
        var exportedFunctionsStart = statements.Count;
        foreach (var f in currentModuleInfo.exportedFunctions.Values())
        {
            statements = appendExportsOfClassOrFunctionDeclaration(statements, f.AsNode());
        }
        for (var i = exportedFunctionsStart; i < statements.Count; i++)
        {
            EmitContext().AddEmitFlags(statements[i], EmitFlags.EFCustomPrologue);
        }

        // visit the remaining statements in the source file
        rest = topLevelVisitor.VisitSlice(rest).result;
        statements.AddRange(rest ?? []);

        // emit `module.exports = ...` if needd
        statements = appendExportEqualsIfNeeded(statements);

        // merge temp variables into the statement list
        var merged = EmitContext().EndAndMergeVariableEnvironment(statements.ToArray());

        var statementList = Factory().NewNodeList(merged);
        statementList.Loc = node.Statements.Loc;
        var result = Factory().UpdateSourceFile(node, statementList, node.EndOfFileToken).AsSourceFile();
        EmitContext().AddEmitHelper(result.AsNode(), EmitContext().ReadEmitHelpers());

        var externalHelpersImportDeclaration = ModuleTransformsUtil.createExternalHelpersImportDeclarationIfNeeded(EmitContext(), result, compilerOptions, getEmitModuleFormatOfFile(node), false /*hasExportStarsToExportValues*/, false /*hasImportStar*/, false /*hasImportDefault*/);
        if (externalHelpersImportDeclaration != null)
        {
            var (prologue2, rest2) = Factory().SplitStandardPrologue(result.Statements.Nodes);
            (var custom2, rest2) = Factory().SplitCustomPrologue(rest2);
            var statements2 = new List<Node>(prologue2 ?? []);
            statements2.AddRange(custom2 ?? []);
            statements2.Add(topLevelVisitor.VisitNode(externalHelpersImportDeclaration));
            statements2.AddRange(rest2 ?? []);
            var statementList2 = Factory().NewNodeList(statements2.ToArray());
            statementList2.Loc = result.Statements.Loc;
            result = Factory().UpdateSourceFile(result, statementList2, node.EndOfFileToken).AsSourceFile();
        }

        return result.AsNode();
    }

    /// <summary>
    /// Adds the down-level representation of `export=` to the statement list if one exists in the source file.
    ///
    /// - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    /// </summary>
    internal List<Node> appendExportEqualsIfNeeded(List<Node> statements)
    {
        if (currentModuleInfo.exportEquals != null)
        {
            var expressionResult = visitExportEquals(currentModuleInfo.exportEquals);
            if (expressionResult != null)
            {
                var statement = Factory().NewExpressionStatement(
                    Factory().NewAssignmentExpression(
                        Factory().NewPropertyAccessExpression(
                            Factory().NewIdentifier("module"),
                            null, /*questionDotToken*/
                            Factory().NewIdentifier("exports"),
                            NodeFlags.None),
                        expressionResult));

                EmitContext().AssignCommentAndSourceMapRanges(statement, currentModuleInfo.exportEquals.AsNode());
                EmitContext().AddEmitFlags(statement, EmitFlags.EFNoComments);
                statements.Add(statement);
            }
        }
        return statements;
    }

    internal Node visitExportEquals(ExportAssignment node)
    {
        var grandparentNode = pushNode(node.AsNode());
        try
        {
            return Visitor().VisitNode(node.Expression);
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    /// <summary>
    /// Appends the exports of an ImportDeclaration to a statement list, returning the statement list.
    ///
    ///   - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    ///   - The `decl` parameter is the declaration whose exports are to be recorded.
    /// </summary>
    internal List<Node> appendExportsOfImportDeclaration(List<Node> statements, ImportDeclaration decl)
    {
        if (currentModuleInfo.exportEquals != null)
        {
            return statements;
        }

        var importClause = decl.ImportClause;
        if (importClause == null)
        {
            return statements;
        }

        var seen = new Set<string>();
        if (importClause.Name() != null)
        {
            statements = appendExportsOfDeclaration(statements, importClause, seen, false /*liveBinding*/);
        }

        var namedBindings = importClause.AsImportClause().NamedBindings;
        if (namedBindings != null)
        {
            switch (namedBindings.Kind)
            {
                case Kind.NamespaceImport:
                    statements = appendExportsOfDeclaration(statements, namedBindings, seen, false /*liveBinding*/);
                    break;

                case Kind.NamedImports:
                    foreach (var importBinding in namedBindings.Elements())
                    {
                        statements = appendExportsOfDeclaration(statements, importBinding, seen, true /*liveBinding*/);
                    }
                    break;
            }
        }

        return statements;
    }

    /// <summary>
    /// Appends the exports of a VariableStatement to a statement list, returning the statement list.
    ///
    ///   - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    ///   - The `node` parameter is the VariableStatement whose exports are to be recorded.
    /// </summary>
    internal List<Node> appendExportsOfVariableStatement(List<Node> statements, VariableStatement node)
    {
        return appendExportsOfVariableDeclarationList(statements, node.DeclarationList.AsVariableDeclarationList() /*isForInOrOfInitializer*/, false);
    }

    /// <summary>
    /// Appends the exports of a VariableDeclarationList to a statement list, returning the statement list.
    ///
    ///   - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    ///   - The `node` parameter is the VariableDeclarationList whose exports are to be recorded.
    /// </summary>
    internal List<Node> appendExportsOfVariableDeclarationList(List<Node> statements, VariableDeclarationList node, bool isForInOrOfInitializer)
    {
        if (currentModuleInfo.exportEquals != null)
        {
            return statements;
        }

        foreach (var decl in node.Declarations.Nodes)
        {
            statements = appendExportsOfBindingElement(statements, decl, isForInOrOfInitializer);
        }

        return statements;
    }

    /// <summary>
    /// Appends the exports of a VariableDeclaration or BindingElement to a statement list, returning the statement list.
    ///
    ///   - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    ///   - The `decl` parameter is the declaration whose exports are to be recorded.
    /// </summary>
    internal List<Node> appendExportsOfBindingElement(List<Node> statements, Node decl /*VariableDeclaration | BindingElement*/, bool isForInOrOfInitializer)
    {
        if (currentModuleInfo.exportEquals != null || decl.Name() == null)
        {
            return statements;
        }

        if (AstUtil.IsBindingPattern(decl.Name()))
        {
            foreach (var element in decl.Name().Elements())
            {
                if (!AstUtil.IsOmittedExpression(element))
                {
                    statements = appendExportsOfBindingElement(statements, element, isForInOrOfInitializer);
                }
            }
        }
        else if (!TransformersUtil.IsGeneratedIdentifier(EmitContext(), decl.Name()) &&
            (!AstUtil.IsVariableDeclaration(decl) || decl.Initializer() != null || isForInOrOfInitializer))
        {
            statements = appendExportsOfDeclaration(statements, decl, null /*seen*/, false /*liveBinding*/);
        }

        return statements;
    }

    /// <summary>
    /// Appends the exports of a ClassDeclaration or FunctionDeclaration to a statement list, returning the statement list.
    ///
    ///   - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    ///   - The `decl` parameter is the declaration whose exports are to be recorded.
    /// </summary>
    internal List<Node> appendExportsOfClassOrFunctionDeclaration(List<Node> statements, Node decl)
    {
        if (currentModuleInfo.exportEquals != null)
        {
            return statements;
        }

        var seen = new Set<string>();
        if (AstUtil.HasSyntacticModifier(decl, ModifierFlags.Export))
        {
            Node exportName;
            if (AstUtil.HasSyntacticModifier(decl, ModifierFlags.Default))
            {
                exportName = Factory().NewIdentifier("default");
            }
            else
            {
                exportName = Factory().GetDeclarationName(decl);
            }

            var exportValue = Factory().GetLocalName(decl);
            statements = appendExportStatement(statements, seen, exportName, exportValue, decl.Loc, false /*allowComments*/, false /*liveBinding*/);
        }

        if (decl.Name() != null)
        {
            return appendExportsOfDeclaration(statements, decl, seen, false /*liveBinding*/);
        }

        return statements;
    }

    /// <summary>
    /// Appends the exports of a declaration to a statement list, returning the statement list.
    ///
    ///   - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    ///   - The `decl` parameter is the declaration to export.
    /// </summary>
    internal List<Node> appendExportsOfDeclaration(List<Node> statements, Node decl, Set<string> seen, bool liveBinding)
    {
        if (currentModuleInfo.exportEquals != null)
        {
            return statements;
        }

        if (seen == null)
        {
            seen = new Set<string>();
        }

        var name = decl.Name();
        if (currentModuleInfo.exportSpecifiers.Len() > 0 && name != null && AstUtil.IsIdentifier(name))
        {
            name = Factory().GetDeclarationName(decl);
            var exportSpecifiers = currentModuleInfo.exportSpecifiers.Get(name.Text());
            if (exportSpecifiers != null && exportSpecifiers.Count > 0)
            {
                var exportValue = visitExpressionIdentifier(name);
                foreach (var exportSpecifier in exportSpecifiers)
                {
                    statements = appendExportStatement(statements, seen, exportSpecifier.Name(), exportValue, exportSpecifier.Name().Loc /*location*/, false /*allowComments*/, liveBinding);
                }
            }
        }

        return statements;
    }

    /// <summary>
    /// Appends the down-level representation of an export to a statement list, returning the statement list.
    ///
    ///   - The `statements` parameter is a statement list to which the down-level export statements are to be appended.
    ///   - The `exportName` parameter is the name of the export.
    ///   - The `expression` parameter is the expression to export.
    ///   - The `location` parameter is the location to use for source maps and comments for the export.
    ///   - The `allowComments` parameter indicates whether to allow comments on the export.
    /// </summary>
    internal List<Node> appendExportStatement(List<Node> statements, Set<string> seen, Node exportName, Node expression, TextRange? location, bool allowComments, bool liveBinding)
    {
        if (exportName.Kind != Kind.StringLiteral)
        {
            if (seen.Has(exportName.Text()))
            {
                return statements;
            }
            seen.Add(exportName.Text());
        }
        (statements ??= new()).Add(createExportStatement(exportName, expression, location, allowComments, liveBinding));
        return statements;
    }

    /// <summary>
    /// Creates a call to the current file's export function to export a value.
    ///
    ///   - The `name` parameter is the bound name of the export.
    ///   - The `value` parameter is the exported value.
    ///   - The `location` parameter is the location to use for source maps and comments for the export.
    ///   - The `allowComments` parameter indicates whether to emit comments for the statement.
    /// </summary>
    internal Node createExportStatement(Node name, Node value, TextRange? location, bool allowComments, bool liveBinding)
    {
        var statement = Factory().NewExpressionStatement(createExportExpression(name, value, null /*location*/, liveBinding));
        if (location != null)
        {
            EmitContext().SetCommentRange(statement, location.Value);
        }
        EmitContext().AddEmitFlags(statement, EmitFlags.EFStartOnNewLine);
        if (!allowComments)
        {
            EmitContext().AddEmitFlags(statement, EmitFlags.EFNoComments);
        }
        return statement;
    }

    /// <summary>
    /// Creates a call to the current file's export function to export a value.
    ///
    ///   - The `name` parameter is the bound name of the export.
    ///   - The `value` parameter is the exported value.
    ///   - The `location` parameter is the location to use for source maps and comments for the export.
    /// </summary>
    internal Node createExportExpression(Node name, Node value, TextRange? location, bool liveBinding)
    {
        Node expression;
        if (liveBinding)
        {
            // For a live binding we emit a getter on `exports` that returns the value:
            //  Object.defineProperty(exports, "<name>", { enumerable: true, get: function () { return <value>; } });
            expression = Factory().NewCallExpression(
                Factory().NewPropertyAccessExpression(
                    Factory().NewIdentifier("Object"),
                    null, /*questionDotToken*/
                    Factory().NewIdentifier("defineProperty"),
                    NodeFlags.None),
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Factory().NewNodeList([
                    Factory().NewIdentifier("exports"),
                    Factory().NewStringLiteralFromNode(name),
                    Factory().NewObjectLiteralExpression(
                        Factory().NewNodeList([
                            Factory().NewPropertyAssignment(
                                null, /*modifiers*/
                                Factory().NewIdentifier("enumerable"),
                                null, /*postfixToken*/
                                null, /*typeNode*/
                                Factory().NewTrueExpression()),
                            Factory().NewPropertyAssignment(
                                null, /*modifiers*/
                                Factory().NewIdentifier("get"),
                                null, /*postfixToken*/
                                null, /*typeNode*/
                                Factory().NewFunctionExpression(
                                    null, /*modifiers*/
                                    null, /*asteriskToken*/
                                    null, /*name*/
                                    null, /*typeParameters*/
                                    Factory().NewNodeList([]),
                                    null, /*type*/
                                    null, /*fullSignature*/
                                    Factory().NewBlock(
                                        Factory().NewNodeList([
                                            Factory().NewReturnStatement(value),
                                        ]),
                                        false /*multiLine*/))),
                        ]),
                        false /*multiLine*/),
                ]),
                NodeFlags.None);
        }
        else
        {
            // Otherwise, we emit a simple property assignment.
            Node left;
            if (name.Kind == Kind.StringLiteral)
            {
                // emits:
                //  exports["<name>"] = <value>;
                left = Factory().NewElementAccessExpression(
                    Factory().NewIdentifier("exports"),
                    null, /*questionDotToken*/
                    Factory().NewStringLiteralFromNode(name),
                    NodeFlags.None);
            }
            else
            {
                // emits:
                //  exports.<name> = <value>;
                left = Factory().NewPropertyAccessExpression(
                    Factory().NewIdentifier("exports"),
                    null, /*questionDotToken*/
                    name.Clone(Factory()),
                    NodeFlags.None);
            }
            expression = Factory().NewAssignmentExpression(left, value);
        }
        if (location != null)
        {
            EmitContext().SetCommentRange(expression, location.Value);
        }
        return expression;
    }

    /// <summary>Creates a `require()` call to import an external module.</summary>
    internal Node createRequireCall(Node node /*ImportDeclaration | ImportEqualsDeclaration | ExportDeclaration*/)
    {
        var args = new List<Node>();
        var moduleName = ModuleTransformsUtil.getExternalModuleNameLiteral(Factory(), node, currentSourceFile, null /*host*/, null /*resolver*/, compilerOptions);
        if (moduleName != null)
        {
            args.Add(ModuleTransformsUtil.rewriteModuleSpecifier(EmitContext(), moduleName, compilerOptions, contentMapperExtensionRewrites, caseSensitivity, currentSourceFile, contentMapperExtensionForFileName));
        }
        return Factory().NewCallExpression(
            Factory().NewIdentifier("require"),
            null, /*questionDotToken*/
            null, /*typeArguments*/
            Factory().NewNodeList(args.ToArray()),
            NodeFlags.None);
    }

    internal Node getHelperExpressionForExport(ExportDeclaration node, Node innerExpr)
    {
        if (ModuleTransformsUtil.getExportNeedsImportStarHelper(node))
        {
            return Visitor().VisitNode(Factory().NewImportStarHelper(innerExpr));
        }
        return innerExpr;
    }

    internal Node getHelperExpressionForImport(ImportDeclaration node, Node innerExpr)
    {
        if (ModuleTransformsUtil.getImportNeedsImportStarHelper(node))
        {
            return Visitor().VisitNode(Factory().NewImportStarHelper(innerExpr));
        }
        if (ModuleTransformsUtil.getImportNeedsImportDefaultHelper(node))
        {
            return Visitor().VisitNode(Factory().NewImportDefaultHelper(innerExpr));
        }
        return innerExpr;
    }

    internal Node visitTopLevelImportDeclaration(ImportDeclaration node)
    {
        if (node.ImportClause == null)
        {
            // import "mod";
            var statement = Factory().NewExpressionStatement(createRequireCall(node.AsNode()));
            EmitContext().SetOriginal(statement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(statement, node.AsNode());
            return statement;
        }

        var statements = new List<Node>();
        var variables = new List<Node>();
        var namespaceDeclaration = AstUtil.GetNamespaceDeclarationNode(node.AsNode());
        if (namespaceDeclaration != null && !AstUtil.IsDefaultImport(node.AsNode()))
        {
            // import * as n from "mod";
            variables.Add(
                Factory().NewVariableDeclaration(
                    namespaceDeclaration.Name().Clone(Factory()),
                    null, /*exclamationToken*/
                    null, /*type*/
                    getHelperExpressionForImport(node, createRequireCall(node.AsNode()))));
        }
        else
        {
            // import d from "mod";
            // import { x, y } from "mod";
            // import d, { x, y } from "mod";
            // import d, * as n from "mod";
            variables.Add(
                Factory().NewVariableDeclaration(
                    Factory().NewGeneratedNameForNode(node.AsNode()),
                    null, /*exclamationToken*/
                    null, /*type*/
                    getHelperExpressionForImport(node, createRequireCall(node.AsNode()))));

            if (namespaceDeclaration != null && AstUtil.IsDefaultImport(node.AsNode()))
            {
                variables.Add(
                    Factory().NewVariableDeclaration(
                        namespaceDeclaration.Name().Clone(Factory()),
                        null, /*exclamationToken*/
                        null, /*type*/
                        Factory().NewGeneratedNameForNode(node.AsNode())));
            }
        }

        var varStatement = Factory().NewVariableStatement(
            null, /*modifiers*/
            Factory().NewVariableDeclarationList(
                Factory().NewNodeList(variables.ToArray()),
                NodeFlags.Const));

        EmitContext().SetOriginal(varStatement, node.AsNode());
        EmitContext().AssignCommentAndSourceMapRanges(varStatement, node.AsNode());
        statements.Add(varStatement);
        statements = appendExportsOfImportDeclaration(statements, node);
        return TransformersUtil.SingleOrMany(statements.ToArray(), Factory());
    }

    internal Node visitTopLevelImportEqualsDeclaration(ImportEqualsDeclaration node)
    {
        if (!AstUtil.IsExternalModuleImportEqualsDeclaration(node.AsNode()))
        {
            // import m = n;
            throw new InvalidOperationException("import= for internal module references should be handled in an earlier transformer.");
        }

        var statements = new List<Node>();
        if (AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export))
        {
            // export import m = require("mod");
            var statement = Factory().NewExpressionStatement(
                createExportExpression(
                    node.Name(),
                    createRequireCall(node.AsNode()),
                    node.Loc,
                    false /*liveBinding*/));

            EmitContext().SetOriginal(statement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(statement, node.AsNode());
            statements.Add(statement);
        }
        else
        {
            // import m = require("mod");
            var statement = Factory().NewVariableStatement(
                null, /*modifiers*/
                Factory().NewVariableDeclarationList(
                    Factory().NewNodeList([
                        Factory().NewVariableDeclaration(
                            node.Name().Clone(Factory()),
                            null, /*exclamationToken*/
                            null, /*typeNode*/
                            createRequireCall(node.AsNode())),
                    ]),
                    NodeFlags.Const));
            EmitContext().SetOriginal(statement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(statement, node.AsNode());
            statements.Add(statement);
        }

        statements = appendExportsOfDeclaration(statements, node.AsNode(), null /*seen*/, false /*liveBinding*/);
        return TransformersUtil.SingleOrMany(statements.ToArray(), Factory());
    }

    internal Node visitTopLevelExportDeclaration(ExportDeclaration node)
    {
        if (node.ModuleSpecifier == null)
        {
            // Elide export declarations with no module specifier as they are handled
            // elsewhere.
            return null;
        }

        var generatedName = Factory().NewGeneratedNameForNode(node.AsNode());
        if (node.ExportClause != null && AstUtil.IsNamedExports(node.ExportClause))
        {
            // export { x, y } from "mod";
            var statements = new List<Node>();
            var varStatement = Factory().NewVariableStatement(
                null, /*modifiers*/
                Factory().NewVariableDeclarationList(
                    Factory().NewNodeList([
                        Factory().NewVariableDeclaration(
                            generatedName,
                            null, /*exclamationToken*/
                            null, /*type*/
                            createRequireCall(node.AsNode())),
                    ]),
                    NodeFlags.None));
            EmitContext().SetOriginal(varStatement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(varStatement, node.AsNode());
            statements.Add(varStatement);

            foreach (var specifier in node.ExportClause.Elements())
            {
                var specifierName = specifier.PropertyNameOrName();
                var exportNeedsImportDefault = AstUtil.ModuleExportNameIsDefault(specifierName);

                Node target;
                if (exportNeedsImportDefault)
                {
                    target = Factory().NewImportDefaultHelper(generatedName);
                }
                else
                {
                    target = generatedName;
                }

                Node exportName;
                if (AstUtil.IsStringLiteral(specifier.Name()))
                {
                    exportName = Factory().NewStringLiteralFromNode(specifier.Name());
                }
                else
                {
                    exportName = Factory().GetExportName(specifier.AsNode());
                }

                Node exportedValue;
                if (AstUtil.IsStringLiteral(specifierName))
                {
                    exportedValue = Factory().NewElementAccessExpression(target, null /*questionDotToken*/, specifierName, NodeFlags.None);
                }
                else
                {
                    exportedValue = Factory().NewPropertyAccessExpression(target, null /*questionDotToken*/, specifierName, NodeFlags.None);
                }
                var statement = Factory().NewExpressionStatement(
                    createExportExpression(
                        exportName,
                        exportedValue,
                        null, /*location*/
                        true /*liveBinding*/));
                EmitContext().SetOriginal(statement, specifier.AsNode());
                EmitContext().AssignCommentAndSourceMapRanges(statement, specifier.AsNode());
                statements.Add(statement);
            }

            return TransformersUtil.SingleOrMany(statements.ToArray(), Factory());
        }

        if (node.ExportClause != null)
        {
            // export * as ns from "mod";
            // export * as default from "mod";
            Node exportName;
            if (AstUtil.IsStringLiteral(node.ExportClause.Name()))
            {
                exportName = Factory().NewStringLiteralFromNode(node.ExportClause.Name());
            }
            else
            {
                exportName = node.ExportClause.Name().Clone(Factory());
            }
            var statement = Factory().NewExpressionStatement(
                createExportExpression(
                    exportName,
                    getHelperExpressionForExport(
                        node,
                        createRequireCall(node.AsNode())),
                    null, /*location*/
                    false /*liveBinding*/));
            EmitContext().SetOriginal(statement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(statement, node.AsNode());
            return statement;
        }

        {
            // export * from "mod";
            var statement = Factory().NewExpressionStatement(
                Visitor().VisitNode(Factory().NewExportStarHelper(createRequireCall(node.AsNode()), Factory().NewIdentifier("exports"))));
            EmitContext().SetOriginal(statement, node.AsNode());
            EmitContext().AssignCommentAndSourceMapRanges(statement, node.AsNode());
            return statement;
        }
    }

    internal Node visitTopLevelExportAssignment(ExportAssignment node)
    {
        if (node.IsExportEquals)
        {
            return null;
        }

        return createExportStatement(
            Factory().NewIdentifier("default"),
            Visitor().VisitNode(node.Expression),
            node.Loc, /*location*/
            true, /*allowComments*/
            false /*liveBinding*/);
    }

    internal Node visitTopLevelFunctionDeclaration(FunctionDeclaration node)
    {
        if (AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export))
        {
            return Factory().UpdateFunctionDeclaration(
                node,
                TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ~ModifierFlags.ExportDefault),
                node.AsteriskToken,
                Factory().GetDeclarationName(node.AsNode()),
                null, /*typeParameters*/
                Visitor().VisitNodes(node.Parameters),
                null, /*type*/
                null, /*fullSignature*/
                Visitor().VisitNode(node.Body));
        }
        else
        {
            return Visitor().VisitEachChild(node.AsNode());
        }
    }

    internal Node visitTopLevelClassDeclaration(ClassDeclaration node)
    {
        var statements = new List<Node>();
        if (AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export))
        {
            statements.Add(Factory().UpdateClassDeclaration(
                node,
                Visitor().VisitModifiers(TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ~ModifierFlags.ExportDefault)),
                Factory().GetDeclarationName(node.AsNode()),
                null, /*typeParameters*/
                Visitor().VisitNodes(node.HeritageClauses),
                Visitor().VisitNodes(node.Members)));
        }
        else
        {
            statements.Add(Visitor().VisitEachChild(node.AsNode()));
        }
        statements = appendExportsOfClassOrFunctionDeclaration(statements, node.AsNode());
        return TransformersUtil.SingleOrMany(statements.ToArray(), Factory());
    }

    internal Node visitTopLevelVariableStatement(VariableStatement node)
    {
        List<Node> statements = null;
        if (AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export))
        {
            // export var a = b;
            List<Node> variables = null;
            List<Node> expressions = null;
            ModifierList modifiers = null;

            void commitPendingVariables()
            {
                if (variables != null && variables.Count > 0)
                {
                    var variableList = Factory().NewNodeList(variables.ToArray());
                    var statement = Factory().UpdateVariableStatement(
                        node,
                        modifiers,
                        Factory().UpdateVariableDeclarationList(
                            node.DeclarationList.AsVariableDeclarationList(),
                            variableList,
                            node.DeclarationList.Flags));
                    if (statements != null && statements.Count > 0)
                    {
                        EmitContext().AddEmitFlags(statement, EmitFlags.EFNoComments);
                    }
                    (statements ??= new()).Add(statement);
                    variables = null;
                }
            }

            void commitPendingExpressions()
            {
                if (expressions != null && expressions.Count > 0)
                {
                    var statement = Factory().NewExpressionStatement(Factory().InlineExpressions(CoreUtil.AsSpan(expressions)));
                    EmitContext().AssignCommentAndSourceMapRanges(statement, node.AsNode());
                    if (statements != null && statements.Count > 0)
                    {
                        EmitContext().AddEmitFlags(statement, EmitFlags.EFNoComments);
                    }
                    (statements ??= new()).Add(statement);
                    expressions = null;
                }
            }

            void pushVariable(Node variable)
            {
                commitPendingExpressions();
                (variables ??= new()).Add(variable);
            }

            void pushExpression(Node expression)
            {
                commitPendingVariables();
                (expressions ??= new()).Add(expression);
            }

            // If we're exporting these variables, then these just become assignments to 'exports.x'.
            foreach (var declaration in node.DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
            {
                var variable = declaration;
                var v = variable.AsVariableDeclaration();

                if (AstUtil.IsIdentifier(v.Name()) && TransformersUtil.IsLocalName(EmitContext(), v.Name()))
                {
                    // A "local name" generally means a variable declaration that *shouldn't* be
                    // converted to `exports.x = ...`, even if the declaration is exported. This
                    // usually indicates a class or function declaration that was converted into
                    // a variable declaration, as most references to the declaration will remain
                    // untransformed (i.e., `new C` rather than `new exports.C`). In these cases,
                    // an `export { x }` declaration will follow.

                    if (modifiers == null)
                    {
                        modifiers = TransformersUtil.ExtractModifiers(EmitContext(), node.Modifiers(), ~ModifierFlags.ExportDefault);
                    }

                    if (v.Initializer != null)
                    {
                        variable = Factory().UpdateVariableDeclaration(
                            v,
                            v.Name(),
                            null, /*exclamationToken*/
                            null, /*type*/
                            createExportExpression(
                                v.Name(),
                                Visitor().VisitNode(v.Initializer),
                                null,
                                false /*liveBinding*/));
                    }

                    pushVariable(variable);
                }
                else if (v.Initializer != null && !AstUtil.IsBindingPattern(v.Name()) && (AstUtil.IsArrowFunction(v.Initializer) || AstUtil.IsFunctionExpression(v.Initializer) || AstUtil.IsClassExpression(v.Initializer)))
                {
                    // preserve variable declarations for functions and classes to assign names

                    pushVariable(Factory().NewVariableDeclaration(
                        v.Name(),
                        v.ExclamationToken,
                        v.Type,
                        Visitor().VisitNode(v.Initializer)));

                    var propertyAccess = Factory().NewPropertyAccessExpression(
                        Factory().NewIdentifier("exports"),
                        null, /*questionDotToken*/
                        v.Name(),
                        NodeFlags.None);
                    EmitContext().AssignCommentAndSourceMapRanges(propertyAccess, v.Name());

                    pushExpression(Factory().NewAssignmentExpression(
                        propertyAccess,
                        v.Name().Clone(Factory())));
                }
                else if (AstUtil.IsIdentifier(v.Name()))
                {
                    var expression = transformInitializedVariable(v);
                    if (expression != null)
                    {
                        pushExpression(Visitor().VisitNode(expression));
                    }
                }
                else if (AstUtil.IsBindingPattern(v.Name()))
                {
                    // For binding patterns with export modifier, use flattenDestructuringAssignment
                    // to decompose into individual export assignments
                    var expression = transformInitializedVariable(v);
                    if (expression != null)
                    {
                        pushExpression(expression);
                    }
                }
                else
                {
                    // For binding patterns, we can't do exports.{pattern} = value
                    // Just emit the assignment and let appendExportsOfVariableStatement handle the exports
                    var expression = TransformersUtil.ConvertVariableDeclarationToAssignmentExpression(EmitContext(), v);
                    if (expression != null)
                    {
                        pushExpression(Visitor().VisitNode(expression));
                    }
                }
            }

            commitPendingVariables();
            commitPendingExpressions();
            statements = appendExportsOfVariableStatement(statements, node);
            return TransformersUtil.SingleOrMany(statements?.ToArray(), Factory());
        }
        return visitTopLevelNestedVariableStatement(node);
    }

    internal Node transformInitializedVariable(VariableDeclaration node)
    {
        if (node.Initializer == null)
        {
            return null;
        }
        var name = node.Name();
        if (AstUtil.IsBindingPattern(name))
        {
            // Convert the binding pattern into an equivalent assignment expression and visit it
            // as a destructuring assignment. This preserves native destructuring (and therefore
            // iterator semantics for array patterns) whenever each leaf identifier can be
            // substituted to an export reference. Only when the destructuring would assign to
            // re-aliased or multi-exported names (where native destructuring cannot update all
            // targets) does `visitDestructuringAssignment` fall back to flattening.
            var assignment = TransformersUtil.ConvertVariableDeclarationToAssignmentExpression(EmitContext(), node);
            var grandparentNode = pushNode(assignment);
            try
            {
                return visitDestructuringAssignment(assignment.AsBinaryExpression(), true /*valueIsDiscarded*/);
            }
            finally
            {
                popNode(grandparentNode);
            }
        }
        var propertyAccess = Factory().NewPropertyAccessExpression(
            Factory().NewIdentifier("exports"),
            null, /*questionDotToken*/
            name,
            NodeFlags.None);
        EmitContext().AssignCommentAndSourceMapRanges(propertyAccess, name);
        return Factory().NewAssignmentExpression(propertyAccess, node.Initializer);
    }

    /// <summary>
    /// Visits a top-level nested variable statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedVariableStatement(VariableStatement node)
    {
        var statements = new List<Node>();
        statements.Add(Visitor().VisitEachChild(node.AsNode()));
        statements = appendExportsOfVariableStatement(statements, node);
        return TransformersUtil.SingleOrMany(statements.ToArray(), Factory());
    }

    /// <summary>
    /// Visits a top-level nested `for` statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedForStatement(ForStatement node)
    {
        if (node.Initializer != null && AstUtil.IsVariableDeclarationList(node.Initializer) && (node.Initializer.Flags & NodeFlags.BlockScoped) == 0)
        {
            var exportStatements = appendExportsOfVariableDeclarationList(null /*statements*/, node.Initializer.AsVariableDeclarationList(), false /*isForInOrOfInitializer*/);
            if (exportStatements != null && exportStatements.Count > 0)
            {
                // given:
                //   export { x }
                //   for (var x = 0; ;) { }
                // emits:
                //   var x = 0;
                //   exports.x = x;
                //   for (; ;) { }

                var statements = new List<Node>();
                var varDeclList = discardedValueVisitor.VisitNode(node.Initializer);
                var varStatement = Factory().NewVariableStatement(null /*modifiers*/, varDeclList);
                statements.Add(varStatement);
                statements.AddRange(exportStatements);

                var condition = Visitor().VisitNode(node.Condition);
                var incrementor = discardedValueVisitor.VisitNode(node.Incrementor);
                var body = EmitContext().VisitIterationBody(node.Statement, topLevelNestedVisitor);
                statements.Add(Factory().UpdateForStatement(
                    node,
                    null, /*initializer*/
                    condition,
                    incrementor,
                    body));
                return TransformersUtil.SingleOrMany(statements.ToArray(), Factory());
            }
        }
        return Factory().UpdateForStatement(
            node,
            discardedValueVisitor.VisitNode(node.Initializer),
            Visitor().VisitNode(node.Condition),
            discardedValueVisitor.VisitNode(node.Incrementor),
            EmitContext().VisitIterationBody(node.Statement, topLevelNestedVisitor));
    }

    /// <summary>
    /// Visits a top-level nested `for..in` or `for..of` statement as it may contain `var` declarations that are hoisted and
    /// may still be exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedForInOrOfStatement(ForInOrOfStatement node)
    {
        if (AstUtil.IsVariableDeclarationList(node.Initializer) && (node.Initializer.Flags & NodeFlags.BlockScoped) == 0)
        {
            var exportStatements = appendExportsOfVariableDeclarationList(null /*statements*/, node.Initializer.AsVariableDeclarationList(), true /*isForInOrOfInitializer*/);
            if (exportStatements != null && exportStatements.Count > 0)
            {
                // given:
                //   export { x }
                //   for (var x in y) {
                //     ...
                //   }
                // emits:
                //   for (var x in y) {
                //     exports.x = x;
                //     ...
                //   }

                var initializer = discardedValueVisitor.VisitNode(node.Initializer);
                var expression = Visitor().VisitNode(node.Expression);
                var body = EmitContext().VisitIterationBody(node.Statement, topLevelNestedVisitor);
                if (AstUtil.IsBlock(body))
                {
                    var block = body.AsBlock();
                    var bodyStatements = exportStatements;
                    bodyStatements.AddRange(block.Statements.Nodes);
                    var bodyStatementList = Factory().NewNodeList(bodyStatements.ToArray());
                    bodyStatementList.Loc = block.Statements.Loc;
                    body = Factory().UpdateBlock(block, bodyStatementList, block.MultiLine);
                }
                else
                {
                    var bodyStatements = exportStatements;
                    bodyStatements.Add(body);
                    body = Factory().NewBlock(Factory().NewNodeList(bodyStatements.ToArray()), true /*multiLine*/);
                }
                return Factory().UpdateForInOrOfStatement(node, node.AwaitModifier, initializer, expression, body);
            }
        }
        return Factory().UpdateForInOrOfStatement(
            node,
            node.AwaitModifier,
            discardedValueVisitor.VisitNode(node.Initializer),
            Visitor().VisitNode(node.Expression),
            EmitContext().VisitIterationBody(node.Statement, topLevelNestedVisitor));
    }

    /// <summary>
    /// Visits a top-level nested `do` statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedDoStatement(DoStatement node)
    {
        return Factory().UpdateDoStatement(
            node,
            EmitContext().VisitIterationBody(node.Statement, topLevelNestedVisitor),
            Visitor().VisitNode(node.Expression));
    }

    /// <summary>
    /// Visits a top-level nested `while` statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedWhileStatement(WhileStatement node)
    {
        return Factory().UpdateWhileStatement(
            node,
            Visitor().VisitNode(node.Expression),
            EmitContext().VisitIterationBody(node.Statement, topLevelNestedVisitor));
    }

    /// <summary>
    /// Visits a top-level nested labeled statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedLabeledStatement(LabeledStatement node)
    {
        var statement = topLevelNestedVisitor.VisitEmbeddedStatement(node.Statement);
        if (statement == null)
        {
            statement = Factory().NewEmptyStatement();
        }
        return Factory().UpdateLabeledStatement(node, node.Label, statement);
    }

    /// <summary>
    /// Visits a top-level nested `with` statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedWithStatement(WithStatement node)
    {
        var statement = topLevelNestedVisitor.VisitEmbeddedStatement(node.Statement);
        if (statement == null)
        {
            statement = Factory().NewEmptyStatement();
        }
        return Factory().UpdateWithStatement(
            node,
            Visitor().VisitNode(node.Expression),
            statement);
    }

    /// <summary>
    /// Visits a top-level nested `if` statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedIfStatement(IfStatement node)
    {
        var expression = Visitor().VisitNode(node.Expression);
        var thenStatement = topLevelNestedVisitor.VisitEmbeddedStatement(node.ThenStatement);
        if (thenStatement == null)
        {
            thenStatement = Factory().NewBlock(Factory().NewNodeList(null), false /*multiLine*/);
        }
        var elseStatement = topLevelNestedVisitor.VisitEmbeddedStatement(node.ElseStatement);
        return Factory().UpdateIfStatement(node, expression, thenStatement, elseStatement);
    }

    /// <summary>
    /// Visits a top-level nested `switch` statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedSwitchStatement(SwitchStatement node)
    {
        return Factory().UpdateSwitchStatement(
            node,
            Visitor().VisitNode(node.Expression),
            topLevelNestedVisitor.VisitNode(node.CaseBlock));
    }

    /// <summary>
    /// Visits a top-level nested case block as it may contain `var` declarations that are hoisted and may still be exported
    /// with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedCaseBlock(CaseBlock node)
    {
        return topLevelNestedVisitor.VisitEachChild(node.AsNode());
    }

    /// <summary>
    /// Visits a top-level nested `case` or `default` clause as it may contain `var` declarations that are hoisted and may
    /// still be exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedCaseOrDefaultClause(Node node /*CaseOrDefaultClause*/)
    {
        if (node.Kind == Kind.CaseClause)
        {
            return Factory().UpdateCaseClause(
                node.AsCaseClause(),
                Visitor().VisitNode(node.Expression()),
                topLevelNestedVisitor.VisitNodes(node.StatementList()));
        }
        return Factory().UpdateDefaultClause(
            node.AsDefaultClause(),
            topLevelNestedVisitor.VisitNodes(node.StatementList()));
    }

    /// <summary>
    /// Visits a top-level nested `try` statement as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedTryStatement(TryStatement node)
    {
        return topLevelNestedVisitor.VisitEachChild(node.AsNode());
    }

    /// <summary>
    /// Visits a top-level nested `catch` clause as it may contain `var` declarations that are hoisted and may still be
    /// exported with `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedCatchClause(CatchClause node)
    {
        return Factory().UpdateCatchClause(
            node,
            Visitor().VisitNode(node.VariableDeclaration),
            topLevelNestedVisitor.VisitNode(node.Block));
    }

    /// <summary>
    /// Visits a top-level nested block as it may contain `var` declarations that are hoisted and may still be exported with
    /// `export {}`.
    /// </summary>
    internal Node visitTopLevelNestedBlock(Block node)
    {
        return topLevelNestedVisitor.VisitEachChild(node.AsNode());
    }

    internal Node visitForStatement(ForStatement node)
    {
        return Factory().UpdateForStatement(
            node,
            discardedValueVisitor.VisitNode(node.Initializer),
            Visitor().VisitNode(node.Condition),
            discardedValueVisitor.VisitNode(node.Incrementor),
            EmitContext().VisitIterationBody(node.Statement, Visitor()));
    }

    internal Node visitForInOrOfStatement(ForInOrOfStatement node)
    {
        return Factory().UpdateForInOrOfStatement(
            node,
            node.AwaitModifier,
            discardedValueVisitor.VisitNode(node.Initializer),
            Visitor().VisitNode(node.Expression),
            EmitContext().VisitIterationBody(node.Statement, Visitor()));
    }

    /// <summary>Visits an expression statement whose value will be discarded at runtime.</summary>
    internal Node visitExpressionStatement(ExpressionStatement node)
    {
        return discardedValueVisitor.VisitEachChild(node.AsNode());
    }

    /// <summary>Visits a `void` expression whose value will be discarded at runtime.</summary>
    internal Node visitVoidExpression(VoidExpression node)
    {
        return discardedValueVisitor.VisitEachChild(node.AsNode());
    }

    /// <summary>Visits a parenthesized expression whose value may be discarded at runtime.</summary>
    internal Node visitParenthesizedExpression(ParenthesizedExpression node, bool resultIsDiscarded)
    {
        var expression = CoreUtil.IfElse(resultIsDiscarded, discardedValueVisitor, Visitor()).VisitNode(node.Expression);
        return Factory().UpdateParenthesizedExpression(node, expression);
    }

    /// <summary>Visits a partially emitted expression whose value may be discarded at runtime.</summary>
    internal Node visitPartiallyEmittedExpression(PartiallyEmittedExpression node, bool resultIsDiscarded)
    {
        var expression = CoreUtil.IfElse(resultIsDiscarded, discardedValueVisitor, Visitor()).VisitNode(node.Expression);
        return Factory().UpdatePartiallyEmittedExpression(node, expression);
    }

    /// <summary>
    /// Visits a binary expression whose value may be discarded, or which might contain an assignment to an exported
    /// identifier.
    /// </summary>
    internal Node visitBinaryExpression(BinaryExpression node, bool resultIsDiscarded)
    {
        if (AstUtil.IsDestructuringAssignment(node.AsNode()))
        {
            return visitDestructuringAssignment(node, resultIsDiscarded);
        }

        if (AstUtil.IsAssignmentExpression(node.AsNode(), false /*excludeCompoundAssignment*/))
        {
            return visitAssignmentExpression(node);
        }

        if (AstUtil.IsCommaExpression(node.AsNode()))
        {
            return visitCommaExpression(node, resultIsDiscarded);
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitAssignmentExpression(BinaryExpression node)
    {
        // When we see an assignment expression whose left-hand side is an exported symbol,
        // we should ensure all exports of that symbol are updated with the correct value.
        //
        // - We do not transform generated identifiers unless they are file-level reserved names.
        // - We do not transform identifiers tagged with the LocalName flag.
        // - We only transform identifiers that are exported at the top level.
        if (AstUtil.IsIdentifier(node.Left) &&
            (!TransformersUtil.IsGeneratedIdentifier(EmitContext(), node.Left) || ModuleTransformsUtil.isFileLevelReservedGeneratedIdentifier(EmitContext(), node.Left)) &&
            !TransformersUtil.IsLocalName(EmitContext(), node.Left))
        {
            var exportedNames = getExports(node.Left);
            if (exportedNames != null && exportedNames.Count > 0)
            {
                // For each additional export of the declaration, apply an export assignment.
                var expression = Visitor().VisitEachChild(node.AsNode());
                foreach (var exportName in exportedNames)
                {
                    expression = createExportExpression(exportName, expression, node.Loc /*location*/, false /*liveBinding*/);
                }
                return expression;
            }
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    /// <summary>Visits a destructuring assignment which might target an exported identifier.</summary>
    internal Node visitDestructuringAssignment(BinaryExpression node, bool valueIsDiscarded)
    {
        if (destructuringNeedsFlattening(node.Left))
        {
            return TransformersUtil.FlattenDestructuringAssignment(
                this,
                node.AsNode(),
                !valueIsDiscarded, /*needsValue*/
                FlattenLevel.All,
                createAllExportExpressions);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    /// <summary>
    /// destructuringNeedsFlattening checks whether a destructuring assignment target contains any
    /// exported identifiers that need to be flattened into individual export assignments.
    /// </summary>
    internal bool destructuringNeedsFlattening(Node node)
    {
        if (AstUtil.IsObjectLiteralExpression(node))
        {
            foreach (var elem in node.Properties())
            {
                switch (elem.Kind)
                {
                    case Kind.PropertyAssignment:
                        if (destructuringNeedsFlattening(elem.Initializer()))
                        {
                            return true;
                        }
                        break;
                    case Kind.ShorthandPropertyAssignment:
                        if (destructuringNeedsFlattening(elem.Name()))
                        {
                            return true;
                        }
                        break;
                    case Kind.SpreadAssignment:
                        if (destructuringNeedsFlattening(elem.Expression()))
                        {
                            return true;
                        }
                        break;
                    case Kind.MethodDeclaration:
                    case Kind.GetAccessor:
                    case Kind.SetAccessor:
                        return false;
                }
            }
        }
        else if (AstUtil.IsArrayLiteralExpression(node))
        {
            foreach (var elem in node.AsArrayLiteralExpression().Elements.Nodes)
            {
                if (AstUtil.IsSpreadElement(elem))
                {
                    if (destructuringNeedsFlattening(elem.Expression()))
                    {
                        return true;
                    }
                }
                else if (destructuringNeedsFlattening(elem))
                {
                    return true;
                }
            }
        }
        else if (AstUtil.IsIdentifier(node))
        {
            var exportedNames = getExports(node);
            var count = exportedNames?.Count ?? 0;
            if (TransformersUtil.IsExportName(EmitContext(), node))
            {
                // The identifier is already wrapped to be an export reference; tolerate up to one
                // matching export.
                return count > 1;
            }
            if (count == 0)
            {
                return false;
            }
            // A single direct export whose export name matches the identifier text can be handled
            // natively: substitution will rewrite the identifier to `exports.X`, so no flattening
            // is needed. Re-aliased exports (where the export name differs from the local name) or
            // multi-exported names cannot be expressed natively in a destructuring assignment.
            if (count == 1 && isDirectExport(node) && exportedNames[0].Text() == node.Text())
            {
                return false;
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// createAllExportExpressions is the callback used during destructuring flattening to create
    /// export expressions for each exported identifier binding.
    /// </summary>
    internal Node createAllExportExpressions(Node name, Node value, TextRange? location)
    {
        var exportedNames = getExports(name);
        if (exportedNames != null && exportedNames.Count > 0)
        {
            // If the name is directly exported (i.e., `export let x`), assign to exports.name directly.
            // Otherwise, assign to the local binding first (i.e., `let x; export { x }`).
            Node expression;
            if (isDirectExport(name))
            {
                // Create exports.name = value to handle the direct export assignment,
                // since the Go port doesn't have an onSubstituteNode mechanism to rewrite identifiers.
                var exportName = name.Clone(Factory());
                EmitContext().AddEmitFlags(exportName, EmitFlags.EFNoComments | EmitFlags.EFNoSourceMap);
                var propertyAccess = Factory().NewPropertyAccessExpression(
                    Factory().NewIdentifier("exports"),
                    null, /*questionDotToken*/
                    exportName,
                    NodeFlags.None);
                EmitContext().AddEmitFlags(propertyAccess, EmitFlags.EFNoComments);
                expression = Factory().NewAssignmentExpression(propertyAccess, value);
                EmitContext().AssignCommentAndSourceMapRanges(expression, name);
            }
            else
            {
                expression = Factory().NewAssignmentExpression(name, value);
            }
            foreach (var exportName in exportedNames)
            {
                expression = createExportExpression(exportName, expression, location, false /*liveBinding*/);
            }
            return expression;
        }
        // If the identifier is directly exported but has no additional export aliases,
        // still write to exports.name.
        if (isDirectExport(name))
        {
            var exportName = name.Clone(Factory());
            EmitContext().AddEmitFlags(exportName, EmitFlags.EFNoComments | EmitFlags.EFNoSourceMap);
            var propertyAccess = Factory().NewPropertyAccessExpression(
                Factory().NewIdentifier("exports"),
                null, /*questionDotToken*/
                exportName,
                NodeFlags.None);
            EmitContext().AddEmitFlags(propertyAccess, EmitFlags.EFNoComments);
            var result = Factory().NewAssignmentExpression(propertyAccess, value);
            EmitContext().AssignCommentAndSourceMapRanges(result, name);
            return result;
        }
        return Factory().NewAssignmentExpression(name, value);
    }

    /// <summary>
    /// isDirectExport checks whether the identifier is directly exported from the source file
    /// (e.g., `export let x` or `export function f()`), as opposed to being re-exported via
    /// `export { x }` for a locally-declared variable.
    /// </summary>
    internal bool isDirectExport(Node name)
    {
        var exportContainer = resolver.GetReferencedExportContainer(EmitContext().MostOriginal(name), false /*prefixLocals*/);
        return exportContainer != null && AstUtil.IsSourceFile(exportContainer);
    }

    internal Node visitAssignmentProperty(PropertyAssignment node)
    {
        return Factory().UpdatePropertyAssignment(
            node,
            null, /*modifiers*/
            Visitor().VisitNode(node.Name()),
            null, /*postfixToken*/
            null, /*typeNode*/
            assignmentPatternVisitor.VisitNode(node.Initializer));
    }

    internal Node visitShorthandAssignmentProperty(ShorthandPropertyAssignment node)
    {
        var target = visitDestructuringAssignmentTargetNoStack(node.Name());
        if (AstUtil.IsIdentifier(target))
        {
            return Factory().UpdateShorthandPropertyAssignment(
                node,
                null, /*modifiers*/
                target,
                null, /*postfixToken*/
                null, /*typeNode*/
                node.EqualsToken,
                Visitor().VisitNode(node.ObjectAssignmentInitializer));
        }
        if (node.ObjectAssignmentInitializer != null)
        {
            var equalsToken = node.EqualsToken;
            if (equalsToken == null)
            {
                equalsToken = Factory().NewToken(Kind.EqualsToken);
            }
            target = Factory().NewBinaryExpression(
                null, /*modifiers*/
                target,
                null, /*typeNode*/
                equalsToken,
                Visitor().VisitNode(node.ObjectAssignmentInitializer));
        }
        var updated = Factory().NewPropertyAssignment(
            null, /*modifiers*/
            node.Name(),
            null, /*postfixToken*/
            null, /*typeNode*/
            target);
        EmitContext().SetOriginal(updated, node.AsNode());
        EmitContext().AssignCommentAndSourceMapRanges(updated, node.AsNode());
        return updated;
    }

    internal Node visitAssignmentRestProperty(SpreadAssignment node)
    {
        return Factory().UpdateSpreadAssignment(
            node,
            visitDestructuringAssignmentTarget(node.Expression));
    }

    internal Node visitAssignmentRestElement(SpreadElement node)
    {
        return Factory().UpdateSpreadElement(
            node,
            visitDestructuringAssignmentTarget(node.Expression));
    }

    internal Node visitAssignmentElement(Node node)
    {
        if (AstUtil.IsBinaryExpression(node))
        {
            var n = node.AsBinaryExpression();
            if (n.OperatorToken.Kind == Kind.EqualsToken)
            {
                return Factory().UpdateBinaryExpression(
                    n,
                    null, /*modifiers*/
                    visitDestructuringAssignmentTarget(n.Left),
                    null, /*typeNode*/
                    n.OperatorToken,
                    Visitor().VisitNode(n.Right));
            }
        }

        return visitDestructuringAssignmentTargetNoStack(node);
    }

    internal Node visitDestructuringAssignmentTarget(Node node)
    {
        var grandparentNode = pushNode(node);
        try
        {
            switch (node.Kind)
            {
                case Kind.ObjectLiteralExpression:
                case Kind.ArrayLiteralExpression:
                    node = visitAssignmentPatternNoStack(node);
                    break;
                default:
                    node = visitDestructuringAssignmentTargetNoStack(node);
                    break;
            }
            return node;
        }
        finally
        {
            popNode(grandparentNode);
        }
    }

    internal Node visitDestructuringAssignmentTargetNoStack(Node node)
    {
        if (AstUtil.IsIdentifier(node) &&
            (!TransformersUtil.IsGeneratedIdentifier(EmitContext(), node) || ModuleTransformsUtil.isFileLevelReservedGeneratedIdentifier(EmitContext(), node)) &&
            !TransformersUtil.IsLocalName(EmitContext(), node))
        {
            var expression = visitExpressionIdentifier(node);
            var exportedNames = getExports(node);
            if (exportedNames != null && exportedNames.Count > 0)
            {
                // transforms:
                //  var x;
                //  export { x }
                //  { x: x } = y
                // to:
                //  { x: { set value(v) { exports.x = x = v; } }.value } = y

                var value = Factory().NewUniqueNameEx("value", new AutoGenerateOptions
                {
                    Flags = GeneratedIdentifierFlags.Optimistic,
                });
                expression = Factory().NewAssignmentExpression(expression, value);

                foreach (var exportName in exportedNames)
                {
                    expression = createExportExpression(exportName, expression, null /*location*/, false /*liveBinding*/);
                }

                var statement = Factory().NewExpressionStatement(expression);
                var statementList = Factory().NewNodeList([statement]);
                var param = Factory().NewParameterDeclaration(
                    null, /*modifiers*/
                    null, /*dotDotDotToken*/
                    value,
                    null, /*questionToken*/
                    null, /*type*/
                    null /*initializer*/);
                var valueSetter = Factory().NewSetAccessorDeclaration(
                    null, /*modifiers*/
                    Factory().NewIdentifier("value"),
                    null, /*typeParameters*/
                    Factory().NewNodeList([param]),
                    null, /*returnType*/
                    null, /*fullSignature*/
                    Factory().NewBlock(statementList, false /*multiLine*/));
                var propertyList = Factory().NewNodeList([valueSetter]);
                expression = Factory().NewObjectLiteralExpression(propertyList, false /*multiLine*/);
                expression = Factory().NewPropertyAccessExpression(expression, null /*questionDotToken*/, Factory().NewIdentifier("value"), NodeFlags.None);
            }
            return expression;
        }

        return visitNoStack(node, false /*resultIsDiscarded*/);
    }

    /// <summary>Visits a comma expression whose left-hand value is always discard, and whose right-hand value may be discarded at runtime.</summary>
    internal Node visitCommaExpression(BinaryExpression node, bool resultIsDiscarded)
    {
        var left = discardedValueVisitor.VisitNode(node.Left);
        var right = CoreUtil.IfElse(resultIsDiscarded, discardedValueVisitor, Visitor()).VisitNode(node.Right);
        return Factory().UpdateBinaryExpression(node, null /*modifiers*/, left, null /*typeNode*/, node.OperatorToken, right);
    }

    /// <summary>Visits a prefix unary expression that might modify an exported identifier.</summary>
    internal Node visitPrefixUnaryExpression(PrefixUnaryExpression node, bool resultIsDiscarded)
    {
        // When we see a prefix increment expression whose operand is an exported
        // symbol, we should ensure all exports of that symbol are updated with the correct
        // value.
        //
        // - We do not transform generated identifiers for any reason.
        // - We do not transform identifiers tagged with the LocalName flag.
        // - We do not transform identifiers that were originally the name of an enum or
        //   namespace due to how they are transformed in TypeScript.
        // - We only transform identifiers that are exported at the top level.
        if ((node.Operator == Kind.PlusPlusToken || node.Operator == Kind.MinusMinusToken) &&
            AstUtil.IsIdentifier(node.Operand) &&
            !TransformersUtil.IsLocalName(EmitContext(), node.Operand))
        {
            var exportedNames = getExports(node.Operand);
            if (exportedNames != null && exportedNames.Count > 0)
            {
                // given:
                //   var x = 0;
                //   export { x }
                //   ++x;
                // emits:
                //   var x = 0;
                //   exports.x = x;
                //   exports.x = ++x;
                // note:
                //   after the operation, `exports.x` will hold the value of `x` after the increment.

                var expression = Factory().UpdatePrefixUnaryExpression(node, node.Operator, Visitor().VisitNode(node.Operand));
                foreach (var exportName in exportedNames)
                {
                    expression = createExportExpression(exportName, expression, null /*location*/, false /*liveBinding*/);
                    EmitContext().AssignCommentAndSourceMapRanges(expression, node.AsNode());
                }
                return expression;
            }
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    /// <summary>Visits a postfix unary expression that might modify an exported identifier.</summary>
    internal Node visitPostfixUnaryExpression(PostfixUnaryExpression node, bool resultIsDiscarded)
    {
        // When we see a postfix increment expression whose operand is an exported
        // symbol, we should ensure all exports of that symbol are updated with the correct
        // value.
        //
        // - We do not transform generated identifiers for any reason.
        // - We do not transform identifiers tagged with the LocalName flag.
        // - We do not transform identifiers that were originally the name of an enum or
        //   namespace due to how they are transformed in TypeScript.
        // - We only transform identifiers that are exported at the top level.
        if ((node.Operator == Kind.PlusPlusToken || node.Operator == Kind.MinusMinusToken) &&
            AstUtil.IsIdentifier(node.Operand) &&
            !TransformersUtil.IsLocalName(EmitContext(), node.Operand))
        {
            var exportedNames = getExports(node.Operand);
            if (exportedNames != null && exportedNames.Count > 0)
            {
                // given (value is discarded):
                //   var x = 0;
                //   export { x }
                //   x++;
                // emits:
                //   var x = 0, y;
                //   exports.x = x;
                //   exports.x = (x++, x);
                // note:
                //   after the operation, `exports.x` will hold the value of `x` after the increment.
                //
                // given (value is not discarded):
                //   var x = 0, y;
                //   export { x }
                //   y = x++;
                // emits:
                //   var _a;
                //   var x = 0, y;
                //   exports.x = x;
                //   y = (exports.x = (_a = x++, x), _a);
                // note:
                //   after the operation, `exports.x` will hold the value of `x` after the increment, while
                //   `y` will hold the value of `x` before the increment.

                Node temp = null;
                var expression = Factory().UpdatePostfixUnaryExpression(node, Visitor().VisitNode(node.Operand), node.Operator);
                if (!resultIsDiscarded)
                {
                    temp = Factory().NewTempVariable();
                    EmitContext().AddVariableDeclaration(temp);

                    expression = Factory().NewAssignmentExpression(temp, expression);
                    EmitContext().AssignCommentAndSourceMapRanges(expression, node.AsNode());
                }

                expression = Factory().NewCommaExpression(expression, Visitor().VisitNode(node.Operand.Clone(Factory())));
                EmitContext().AssignCommentAndSourceMapRanges(expression, node.AsNode());

                foreach (var exportName in exportedNames)
                {
                    expression = createExportExpression(exportName, expression, null /*location*/, false /*liveBinding*/);
                    EmitContext().AssignCommentAndSourceMapRanges(expression, node.AsNode());
                }

                if (temp != null)
                {
                    expression = Factory().NewCommaExpression(expression, temp.AsNode());
                    EmitContext().AssignCommentAndSourceMapRanges(expression, node.AsNode());
                }

                return expression;
            }
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    /// <summary>
    /// Visits a call expression that might reference an imported symbol and thus require an indirect call, or that might
    /// be an `import()` or `require()` call that may need to be rewritten.
    /// </summary>
    internal Node visitCallExpression(CallExpression node)
    {
        var needsRewrite = false;
        if (compilerOptions.RewriteRelativeImportExtensions.IsTrue() &&
            (!compilerOptions.DisableDynamicImportExtensionRewriting.IsTrue() ||
                node.Arguments.Nodes.Length > 0 && AstUtil.IsStringLiteralLike(node.Arguments.Nodes[0])))
        {
            if (AstUtil.IsImportCall(node.AsNode()) && node.Arguments.Nodes.Length > 0 ||
                AstUtil.IsInJSFile(node.AsNode()) && AstUtil.IsRequireCall(node.AsNode(), false /*requireStringLiteralLikeArgument*/))
            {
                needsRewrite = true;
            }
        }
        if (node.Expression.Kind == Kind.ImportKeyword && shouldTransformImportCall())
        {
            return visitImportCallExpression(node, needsRewrite);
        }
        if (needsRewrite)
        {
            return shimOrRewriteImportOrRequireCall(node.AsCallExpression());
        }
        if (AstUtil.IsIdentifier(node.Expression))
        {
            // given:
            //   import { f } from "mod";
            //   f();
            // emits:
            //   const mod_1 = require("mod");
            //   (0, mod_1.f)();
            // note:
            //   the indirect call is applied by the printer by way of the `EFIndirectCall` emit flag.
            var expression = visitExpressionIdentifier(node.Expression);
            var updated = Factory().UpdateCallExpression(
                node,
                expression,
                node.QuestionDotToken,
                null, /*typeArguments*/
                Visitor().VisitNodes(node.Arguments),
                node.Flags);
            if (!AstUtil.IsIdentifier(expression) && !TransformersUtil.IsHelperName(EmitContext(), node.Expression))
            {
                EmitContext().AddEmitFlags(updated, EmitFlags.EFIndirectCall);
            }
            return updated;
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal bool shouldTransformImportCall()
    {
        return AstUtil.ShouldTransformImportCall(currentSourceFile.FileName(), compilerOptions, getEmitModuleFormatOfFile(currentSourceFile));
    }

    internal Node visitImportCallExpression(CallExpression node, bool rewriteOrShim)
    {
        if (moduleKind == ModuleKind.None && languageVersion >= ScriptTarget.ES2020)
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var externalModuleName = ModuleTransformsUtil.getExternalModuleNameLiteral(Factory(), node.AsNode(), currentSourceFile, null /*host*/, null /*resolver*/, compilerOptions);
        var firstArgument = Visitor().VisitNode(CoreUtil.FirstOrNil<Node>(node.Arguments.Nodes));

        // Only use the external module name if it differs from the first argument. This allows us to preserve the quote style of the argument on output.
        Node argument;
        if (externalModuleName != null && (firstArgument == null || !AstUtil.IsStringLiteral(firstArgument) || firstArgument.Text() != externalModuleName.Text()))
        {
            argument = externalModuleName;
        }
        else if (firstArgument != null && rewriteOrShim)
        {
            if (AstUtil.IsStringLiteralLike(firstArgument))
            {
                argument = ModuleTransformsUtil.rewriteModuleSpecifier(EmitContext(), firstArgument, compilerOptions, contentMapperExtensionRewrites, caseSensitivity, currentSourceFile, contentMapperExtensionForFileName);
            }
            else
            {
                argument = Factory().NewRewriteRelativeImportExtensionsHelper(firstArgument, compilerOptions.Jsx == JsxEmit.Preserve, contentMapperExtensionRewrites, caseSensitivity);
            }
        }
        else
        {
            argument = firstArgument;
        }
        return createImportCallExpressionCommonJS(argument);
    }

    internal Node createImportCallExpressionCommonJS(Node arg)
    {
        // import(x)
        // emit as
        // Promise.resolve(`${x}`).then((s) => require(s)) /*CommonJS Require*/
        // We have to wrap require in then callback so that require is done in asynchronously
        // if we simply do require in resolve callback in Promise constructor. We will execute the loading immediately
        // If the arg is not inlineable, we have to evaluate and ToString() it in the current scope
        // Otherwise, we inline it in require() so that it's statically analyzable

        var needSyncEval = arg != null && !ModuleTransformsUtil.isSimpleInlineableExpression(arg);

        Node[] promiseResolveArguments = null;
        if (needSyncEval)
        {
            promiseResolveArguments = [
                Factory().NewTemplateExpression(
                    Factory().NewTemplateHead("", "", TokenFlags.None),
                    Factory().NewNodeList([
                        Factory().NewTemplateSpan(arg, Factory().NewTemplateTail("", "", TokenFlags.None)),
                    ])),
            ];
        }
        var promiseResolveCall = Factory().NewCallExpression(
            Factory().NewPropertyAccessExpression(
                Factory().NewIdentifier("Promise"),
                null, /*questionDotToken*/
                Factory().NewIdentifier("resolve"),
                NodeFlags.None),
            null, /*questionDotToken*/
            null, /*typeArguments*/
            Factory().NewNodeList(promiseResolveArguments),
            NodeFlags.None);

        Node[] requireArguments = null;
        if (needSyncEval)
        {
            requireArguments = [
                Factory().NewIdentifier("s"),
            ];
        }
        else if (arg != null)
        {
            requireArguments = [arg];
        }

        var requireCall = Factory().NewImportStarHelper(
            Factory().NewCallExpression(
                Factory().NewIdentifier("require"),
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Factory().NewNodeList(requireArguments),
                NodeFlags.None));

        Node[] parameters = null;
        if (needSyncEval)
        {
            parameters = [
                Factory().NewParameterDeclaration(
                    null, /*modifiers*/
                    null, /*dotDotDotToken*/
                    Factory().NewIdentifier("s"),
                    null, /*questionToken*/
                    null, /*type*/
                    null /*initializer*/),
            ];
        }

        var function = Factory().NewArrowFunction(
            null, /*modifiers*/
            null, /*typeParameters*/
            Factory().NewNodeList(parameters),
            null, /*type*/
            null, /*fullSignature*/
            Factory().NewToken(Kind.EqualsGreaterThanToken), /*equalsGreaterThanToken*/
            requireCall);

        var downleveledImport = Factory().NewCallExpression(
            Factory().NewPropertyAccessExpression(
                promiseResolveCall,
                null, /*questionDotToken*/
                Factory().NewIdentifier("then"),
                NodeFlags.None),
            null, /*questionDotToken*/
            null, /*typeArguments*/
            Factory().NewNodeList([function]),
            NodeFlags.None);
        return downleveledImport;
    }

    internal Node shimOrRewriteImportOrRequireCall(CallExpression node)
    {
        var expression = Visitor().VisitNode(node.Expression);
        var argumentsList = node.Arguments;
        if (node.Arguments.Nodes.Length > 0)
        {
            var firstArgument = Visitor().VisitNode(node.Arguments.Nodes[0]);
            var firstArgumentChanged = false;
            if (AstUtil.IsStringLiteralLike(firstArgument))
            {
                var rewritten = ModuleTransformsUtil.rewriteModuleSpecifier(EmitContext(), firstArgument, compilerOptions, contentMapperExtensionRewrites, caseSensitivity, currentSourceFile, contentMapperExtensionForFileName);
                firstArgumentChanged = rewritten != firstArgument;
                firstArgument = rewritten;
            }
            else
            {
                firstArgument = Factory().NewRewriteRelativeImportExtensionsHelper(firstArgument, compilerOptions.Jsx == JsxEmit.Preserve, contentMapperExtensionRewrites, caseSensitivity);
                firstArgumentChanged = true;
            }

            var (rest, restChanged) = Visitor().VisitSlice(node.Arguments.Nodes[1..]);
            if (firstArgumentChanged || restChanged)
            {
                var arguments = new List<Node>();
                arguments.Add(firstArgument);
                arguments.AddRange(rest);
                argumentsList = Factory().NewNodeList(arguments.ToArray());
                argumentsList.Loc = node.Arguments.Loc;
            }
        }

        return Factory().UpdateCallExpression(
            node,
            expression,
            node.QuestionDotToken,
            null, /*typeArguments*/
            argumentsList,
            node.Flags);
    }

    /// <summary>Visits a tagged template expression that might reference an imported symbol and thus require an indirect call.</summary>
    internal Node visitTaggedTemplateExpression(TaggedTemplateExpression node)
    {
        if (AstUtil.IsIdentifier(node.Tag))
        {
            // given:
            //   import { f } from "mod";
            //   f``;
            // emits:
            //   const mod_1 = require("mod");
            //   (0, mod_1.f) ``;
            // note:
            //   the indirect call is applied by the printer by way of the `EFIndirectCall` emit flag.

            var expression = visitExpressionIdentifier(node.Tag);
            var updated = Factory().UpdateTaggedTemplateExpression(
                node,
                expression,
                null, /*questionDotToken*/
                null, /*typeArguments*/
                Visitor().VisitNode(node.Template),
                node.Flags);
            if (!AstUtil.IsIdentifier(expression) && !TransformersUtil.IsHelperName(EmitContext(), node.Tag))
            {
                EmitContext().AddEmitFlags(updated, EmitFlags.EFIndirectCall);
            }
            return updated;
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    /// <summary>Visits a shorthand property assignment that might reference an imported or exported symbol.</summary>
    internal Node visitShorthandPropertyAssignment(ShorthandPropertyAssignment node)
    {
        var name = node.Name();
        var exportedOrImportedName = visitExpressionIdentifier(name);
        if (exportedOrImportedName != name)
        {
            // A shorthand property with an assignment initializer is probably part of a
            // destructuring assignment
            var expression = exportedOrImportedName;
            if (node.ObjectAssignmentInitializer != null)
            {
                expression = Factory().NewAssignmentExpression(
                    expression,
                    Visitor().VisitNode(node.ObjectAssignmentInitializer));
            }
            var assignment = Factory().NewPropertyAssignment(null /*modifiers*/, name, null /*postfixToken*/, null /*typeNode*/, expression);
            assignment.Loc = node.Loc;
            EmitContext().AssignCommentAndSourceMapRanges(assignment, node.AsNode());
            return assignment;
        }
        return Factory().UpdateShorthandPropertyAssignment(
            node,
            null, /*modifiers*/
            exportedOrImportedName,
            null, /*postfixToken*/
            null, /*typeNode*/
            node.EqualsToken,
            Visitor().VisitNode(node.ObjectAssignmentInitializer));
    }

    /// <summary>Visits an identifier that, if it is in an expression position, might reference an imported or exported symbol.</summary>
    internal Node visitIdentifier(Node node)
    {
        if (TransformersUtil.IsIdentifierReference(node, parentNode))
        {
            return visitExpressionIdentifier(node);
        }
        return node;
    }

    /// <summary>Visits an identifier in an expression position that might reference an imported or exported symbol.</summary>
    internal Node visitExpressionIdentifier(Node node)
    {
        var info = EmitContext().GetAutoGenerateInfo(node);
        if (!(info != null && !info.Flags.HasAllowNameSubstitution()) &&
            !TransformersUtil.IsHelperName(EmitContext(), node) &&
            !TransformersUtil.IsLocalName(EmitContext(), node) &&
            !ModuleTransformsUtil.isDeclarationNameOfEnumOrNamespace(EmitContext(), node))
        {
            var exportContainer = resolver.GetReferencedExportContainer(EmitContext().MostOriginal(node), TransformersUtil.IsExportName(EmitContext(), node));
            if (exportContainer != null && AstUtil.IsSourceFile(exportContainer))
            {
                var reference = Factory().NewPropertyAccessExpression(
                    Factory().NewIdentifier("exports"),
                    null, /*questionDotToken*/
                    node.Clone(Factory()),
                    NodeFlags.None);
                EmitContext().AssignCommentAndSourceMapRanges(reference, node);
                reference.Loc = node.Loc;
                return reference;
            }

            var importDeclaration = resolver.GetReferencedImportDeclaration(EmitContext().MostOriginal(node));
            if (importDeclaration != null)
            {
                if (AstUtil.IsImportClause(importDeclaration))
                {
                    var reference = Factory().NewPropertyAccessExpression(
                        Factory().NewGeneratedNameForNode(importDeclaration.Parent),
                        null, /*questionDotToken*/
                        Factory().NewIdentifier("default"),
                        NodeFlags.None);
                    EmitContext().AssignCommentAndSourceMapRanges(reference, node);
                    reference.Loc = node.Loc;
                    return reference;
                }
                if (AstUtil.IsImportSpecifier(importDeclaration))
                {
                    var name = importDeclaration.AsImportSpecifier().PropertyNameOrName();
                    var decl = AstUtil.FindAncestor(importDeclaration, AstUtil.IsImportDeclaration);
                    var target = Factory().NewGeneratedNameForNode(CoreUtil.Coalesce(decl, importDeclaration));
                    Node reference;
                    if (AstUtil.IsStringLiteral(name))
                    {
                        reference = Factory().NewElementAccessExpression(
                            target,
                            null, /*questionDotToken*/
                            Factory().NewStringLiteralFromNode(name),
                            NodeFlags.None);
                    }
                    else
                    {
                        var referenceName = name.Clone(Factory());
                        EmitContext().AddEmitFlags(referenceName, EmitFlags.EFNoSourceMap | EmitFlags.EFNoComments);
                        reference = Factory().NewPropertyAccessExpression(
                            target,
                            null, /*questionDotToken*/
                            referenceName,
                            NodeFlags.None);
                    }
                    EmitContext().AssignCommentAndSourceMapRanges(reference, node);
                    reference.Loc = node.Loc;
                    return reference;
                }
            }
        }
        return node;
    }

    /// <summary>Gets the exported names of an identifier, if it is exported.</summary>
    internal List<Node> getExports(Node name)
    {
        if (!TransformersUtil.IsGeneratedIdentifier(EmitContext(), name))
        {
            var importDeclaration = resolver.GetReferencedImportDeclaration(EmitContext().MostOriginal(name));
            if (importDeclaration != null)
            {
                return currentModuleInfo.exportedBindings.Get(importDeclaration);
            }

            // An exported namespace or enum may merge with an ambient declaration, which won't show up in .js emit, so
            // we analyze all value exports of a symbol.
            var bindingsSet = new Set<Node>();
            List<Node> bindings = null;
            var declarations = resolver.GetReferencedValueDeclarations(EmitContext().MostOriginal(name));
            if (declarations != null)
            {
                foreach (var declaration in declarations)
                {
                    var exportedBindings = currentModuleInfo.exportedBindings.Get(declaration);
                    foreach (var binding in CoreUtil.AsSpan(exportedBindings))
                    {
                        if (!bindingsSet.Has(binding))
                        {
                            bindingsSet.Add(binding);
                            (bindings ??= new()).Add(binding);
                        }
                    }
                }
                return bindings;
            }
        }
        else if (ModuleTransformsUtil.isFileLevelReservedGeneratedIdentifier(EmitContext(), name))
        {
            var exportSpecifiers = currentModuleInfo.exportSpecifiers.Get(name.Text());
            if (exportSpecifiers != null)
            {
                List<Node> exportedNames = null;
                foreach (var exportSpecifier in exportSpecifiers)
                {
                    (exportedNames ??= new()).Add(exportSpecifier.Name());
                }
                return exportedNames;
            }
        }
        return null;
    }
}
