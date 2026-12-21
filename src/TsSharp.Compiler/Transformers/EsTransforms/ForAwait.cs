// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/forawait.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;
using static TsSharp.Transformers.EsTransforms.forAwaitHierarchyFacts;

namespace TsSharp.Transformers.EsTransforms;

/// <summary>Facts we track as we traverse the tree</summary>
[Flags]
internal enum forAwaitHierarchyFacts
{
    forAwaitHierarchyFactsNone = 0,

    //
    // Ancestor facts
    //

    forAwaitHierarchyFactsHasLexicalThis = 1 << 0,
    forAwaitHierarchyFactsIterationContainer = 1 << 1,

    //
    // Ancestor masks
    //

    forAwaitHierarchyFactsAncestorFactsMask = (1 << 2) - 1,

    forAwaitHierarchyFactsSourceFileExcludes = forAwaitHierarchyFactsIterationContainer,
    forAwaitHierarchyFactsStrictModeSourceFileIncludes = forAwaitHierarchyFactsNone,

    forAwaitHierarchyFactsClassOrFunctionIncludes = forAwaitHierarchyFactsHasLexicalThis,
    forAwaitHierarchyFactsClassOrFunctionExcludes = forAwaitHierarchyFactsIterationContainer,

    forAwaitHierarchyFactsArrowFunctionIncludes = forAwaitHierarchyFactsNone,
    forAwaitHierarchyFactsArrowFunctionExcludes = forAwaitHierarchyFactsClassOrFunctionExcludes,

    forAwaitHierarchyFactsIterationStatementIncludes = forAwaitHierarchyFactsIterationContainer,
    forAwaitHierarchyFactsIterationStatementExcludes = forAwaitHierarchyFactsNone,
}

internal sealed partial class forawaitTransformer : superAccessState
{
    internal CompilerOptions compilerOptions;

    internal FunctionFlags enclosingFunctionFlags;
    internal forAwaitHierarchyFacts forAwaitHierarchyFacts;
    internal bool exportedVariableStatement;

    internal NodeVisitor fallbackNodeVisitor;
    internal NodeVisitor noAsyncModifierVisitor;
}

public static partial class EsTransformsUtil
{
    internal static Transformer newforawaitTransformer(TransformOptions opts)
    {
        var tx = new forawaitTransformer
        {
            compilerOptions = opts.CompilerOptions,
        };
        var result = tx.NewTransformer(tx.visit, opts.Context);
        tx.initSuperAccessVisitor(tx.EmitContext(), tx.Factory());
        tx.fallbackNodeVisitor = tx.EmitContext().NewNodeVisitor(tx.visitFallback);
        tx.noAsyncModifierVisitor = tx.EmitContext().NewNodeVisitor(static node =>
        {
            if (node.Kind == Kind.AsyncKeyword)
            {
                return null;
            }
            return node;
        });
        return result;
    }
}

internal sealed partial class forawaitTransformer
{
    internal bool affectsSubtree(forAwaitHierarchyFacts excludeFacts, forAwaitHierarchyFacts includeFacts) =>
        forAwaitHierarchyFacts != ((forAwaitHierarchyFacts & ~excludeFacts) | includeFacts);

    /// <summary>
    /// enterSubtree sets the HierarchyFacts for this node prior to visiting this node's subtree,
    /// returning the facts set prior to modification.
    /// </summary>
    internal forAwaitHierarchyFacts enterSubtree(forAwaitHierarchyFacts excludeFacts, forAwaitHierarchyFacts includeFacts)
    {
        var ancestorFacts = forAwaitHierarchyFacts;
        forAwaitHierarchyFacts = ((forAwaitHierarchyFacts & ~excludeFacts) | includeFacts) & forAwaitHierarchyFactsAncestorFactsMask;
        return ancestorFacts;
    }

    /// <summary>
    /// exitSubtree restores the HierarchyFacts for this node's ancestor after visiting this node's
    /// subtree.
    /// </summary>
    internal void exitSubtree(forAwaitHierarchyFacts ancestorFacts) => forAwaitHierarchyFacts = ancestorFacts;

    internal ModifierList visitModifiersNoAsync(ModifierList modifiers) => noAsyncModifierVisitor.VisitModifiers(modifiers);

    internal Node doWithHierarchyFacts(Func<forawaitTransformer, Node, Node> cb, Node node, forAwaitHierarchyFacts excludeFacts, forAwaitHierarchyFacts includeFacts)
    {
        if (affectsSubtree(excludeFacts, includeFacts))
        {
            var ancestorFacts = enterSubtree(excludeFacts, includeFacts);
            var result = cb(this, node);
            exitSubtree(ancestorFacts);
            return result;
        }
        return cb(this, node);
    }

    internal Node visitDefault(Node node) => Visitor().VisitEachChild(node);

    internal Node fallbackVisitor(Node node)
    {
        if (capturedSuperProperties == null)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.Constructor:
                return node;
        }
        trackSuperAccess(node);
        return fallbackNodeVisitor.VisitEachChild(node);
    }

    internal Node visitFallback(Node node) => fallbackVisitor(node);

    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsForAwaitOrAsyncGenerator) == 0)
        {
            return fallbackVisitor(node);
        }
        trackSuperAccess(node);
        switch (node.Kind)
        {
            case Kind.SourceFile:
                return visitSourceFile(node.AsSourceFile());
            case Kind.AwaitExpression:
                return visitAwaitExpression(node.AsAwaitExpression());
            case Kind.YieldExpression:
                return visitYieldExpression(node.AsYieldExpression());
            case Kind.ReturnStatement:
                return visitReturnStatement(node.AsReturnStatement());
            case Kind.LabeledStatement:
                return visitLabeledStatement(node.AsLabeledStatement());
            case Kind.DoStatement:
            case Kind.WhileStatement:
            case Kind.ForInStatement:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitDefault(n),
                    node,
                    forAwaitHierarchyFactsIterationStatementExcludes,
                    forAwaitHierarchyFactsIterationStatementIncludes);
            case Kind.ForOfStatement:
                return visitForOfStatement(node.AsForInOrOfStatement(), null);
            case Kind.ForStatement:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitDefault(n),
                    node,
                    forAwaitHierarchyFactsIterationStatementExcludes,
                    forAwaitHierarchyFactsIterationStatementIncludes);
            case Kind.Constructor:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitConstructorDeclaration(n),
                    node,
                    forAwaitHierarchyFactsClassOrFunctionExcludes,
                    forAwaitHierarchyFactsClassOrFunctionIncludes);
            case Kind.MethodDeclaration:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitMethodDeclaration(n),
                    node,
                    forAwaitHierarchyFactsClassOrFunctionExcludes,
                    forAwaitHierarchyFactsClassOrFunctionIncludes);
            case Kind.GetAccessor:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitGetAccessorDeclaration(n),
                    node,
                    forAwaitHierarchyFactsClassOrFunctionExcludes,
                    forAwaitHierarchyFactsClassOrFunctionIncludes);
            case Kind.SetAccessor:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitSetAccessorDeclaration(n),
                    node,
                    forAwaitHierarchyFactsClassOrFunctionExcludes,
                    forAwaitHierarchyFactsClassOrFunctionIncludes);
            case Kind.FunctionDeclaration:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitFunctionDeclaration(n),
                    node,
                    forAwaitHierarchyFactsClassOrFunctionExcludes,
                    forAwaitHierarchyFactsClassOrFunctionIncludes);
            case Kind.FunctionExpression:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitFunctionExpression(n),
                    node,
                    forAwaitHierarchyFactsClassOrFunctionExcludes,
                    forAwaitHierarchyFactsClassOrFunctionIncludes);
            case Kind.ArrowFunction:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitArrowFunction(n),
                    node,
                    forAwaitHierarchyFactsArrowFunctionExcludes,
                    forAwaitHierarchyFactsArrowFunctionIncludes);
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return doWithHierarchyFacts(
                    static (tx, n) => tx.visitDefault(n),
                    node,
                    forAwaitHierarchyFactsClassOrFunctionExcludes,
                    forAwaitHierarchyFactsClassOrFunctionIncludes);
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal Node visitAwaitExpression(AwaitExpression node)
    {
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0 && (enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            var result = Factory().NewYieldExpression(
                null, /*asteriskToken*/
                Factory().NewAwaitHelper(Visitor().VisitNode(node.Expression)));
            result.Loc = node.Loc;
            EmitContext().SetOriginal(result, node.AsNode());
            return result;
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitYieldExpression(YieldExpression node)
    {
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0 && (enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            if (node.AsteriskToken != null)
            {
                var expression = Visitor().VisitNode(node.Expression);

                var asyncValuesResult = Factory().NewAsyncValuesHelper(expression);
                asyncValuesResult.Loc = expression.Loc;

                var asyncDelegatorResult = Factory().NewAsyncDelegatorHelper(asyncValuesResult);
                asyncDelegatorResult.Loc = expression.Loc;

                var innerYield = Factory().UpdateYieldExpression(
                    node,
                    node.AsteriskToken,
                    asyncDelegatorResult);

                var awaitedYield = Factory().NewAwaitHelper(innerYield);

                var result1 = Factory().NewYieldExpression(
                    null, /*asteriskToken*/
                    awaitedYield);
                result1.Loc = node.Loc;
                EmitContext().SetOriginal(result1, node.AsNode());
                return result1;
            }

            Node innerExpression;
            if (node.Expression != null)
            {
                innerExpression = Visitor().VisitNode(node.Expression);
            }
            else
            {
                innerExpression = Factory().NewVoidZeroExpression();
            }

            var result = Factory().NewYieldExpression(
                null, /*asteriskToken*/
                createDownlevelAwait(innerExpression));
            result.Loc = node.Loc;
            EmitContext().SetOriginal(result, node.AsNode());
            return result;
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitReturnStatement(ReturnStatement node)
    {
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0 && (enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            Node expression;
            if (node.Expression != null)
            {
                expression = Visitor().VisitNode(node.Expression);
            }
            else
            {
                expression = Factory().NewVoidZeroExpression();
            }
            return Factory().UpdateReturnStatement(
                node,
                createDownlevelAwait(expression));
        }

        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitLabeledStatement(LabeledStatement node)
    {
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0)
        {
            var statement = unwrapInnermostStatementOfLabel(node);
            if (statement.Kind == Kind.ForOfStatement && statement.AsForInOrOfStatement().AwaitModifier != null)
            {
                return visitForOfStatement(statement.AsForInOrOfStatement(), node);
            }
            return Factory().RestoreEnclosingLabel(Visitor().VisitNode(statement), node);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }
}

public static partial class EsTransformsUtil
{
    /// <summary>unwrapInnermostStatementOfLabel follows LabeledStatement chains to find the innermost statement.</summary>
    internal static Node unwrapInnermostStatementOfLabel(LabeledStatement node)
    {
        while (true)
        {
            if (node.Statement.Kind != Kind.LabeledStatement)
            {
                return node.Statement;
            }
            node = node.Statement.AsLabeledStatement();
        }
    }
}

internal sealed partial class forawaitTransformer
{
    internal Node visitSourceFile(SourceFile node)
    {
        var ancestorFacts = enterSubtree(
            forAwaitHierarchyFactsSourceFileExcludes,
            forAwaitHierarchyFactsStrictModeSourceFileIncludes);
        exportedVariableStatement = false;
        var visited = Visitor().VisitEachChild(node.AsNode());
        EmitContext().AddEmitHelper(visited, EmitContext().ReadEmitHelpers());
        exitSubtree(ancestorFacts);
        return visited;
    }

    /// <summary>visitForOfStatement visits a ForOfStatement and converts it into a ES2015-compatible ForOfStatement.</summary>
    internal Node visitForOfStatement(ForInOrOfStatement node, LabeledStatement outermostLabeledStatement)
    {
        var ancestorFacts = enterSubtree(forAwaitHierarchyFactsIterationStatementExcludes, forAwaitHierarchyFactsIterationStatementIncludes);
        Node result;
        if (node.AwaitModifier != null)
        {
            result = transformForAwaitOfStatement(node, outermostLabeledStatement, ancestorFacts);
        }
        else
        {
            result = Factory().RestoreEnclosingLabel(Visitor().VisitEachChild(node.AsNode()), outermostLabeledStatement);
        }
        exitSubtree(ancestorFacts);
        return result;
    }

    internal Node convertForOfStatementHead(ForInOrOfStatement node, Node boundValue, Node nonUserCode)
    {
        var f = Factory();
        var value = f.NewTempVariable();
        EmitContext().AddVariableDeclaration(value);
        var iteratorValueExpression = f.NewAssignmentExpression(value, boundValue);
        var iteratorValueStatement = f.NewExpressionStatement(iteratorValueExpression);
        EmitContext().SetSourceMapRange(iteratorValueStatement, node.Expression.Loc);

        var exitNonUserCodeExpression = f.NewAssignmentExpression(nonUserCode, f.NewKeywordExpression(Kind.FalseKeyword));
        var exitNonUserCodeStatement = f.NewExpressionStatement(exitNonUserCodeExpression);
        EmitContext().SetSourceMapRange(exitNonUserCodeStatement, node.Expression.Loc);

        var statements = new List<Node> { iteratorValueStatement, exitNonUserCodeStatement };
        var binding = Factory().CreateForOfBindingStatement(node.Initializer, value);
        statements.Add(Visitor().VisitNode(binding));

        TextRange bodyLocation = default;
        TextRange statementsLocation = default;
        var statement = Visitor().VisitEmbeddedStatement(node.Statement);
        if (AstUtil.IsBlock(statement))
        {
            statements.AddRange(statement.Statements());
            bodyLocation = statement.Loc;
            statementsLocation = statement.StatementList().Loc;
        }
        else
        {
            statements.Add(statement);
        }

        var stmtList = f.NewNodeList(statements.ToArray());
        stmtList.Loc = statementsLocation;
        var block = f.NewBlock(stmtList, true);
        block.Loc = bodyLocation;
        return block;
    }

    internal Node createDownlevelAwait(Node expression)
    {
        if ((enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            return Factory().NewYieldExpression(
                null, /*asteriskToken*/
                Factory().NewAwaitHelper(expression));
        }
        return Factory().NewAwaitExpression(expression);
    }

    internal Node transformForAwaitOfStatement(ForInOrOfStatement node, LabeledStatement outermostLabeledStatement, forAwaitHierarchyFacts ancestorFacts)
    {
        var f = Factory();
        var expression = Visitor().VisitNode(node.Expression);

        Node iterator;
        if (AstUtil.IsIdentifier(expression))
        {
            iterator = f.NewGeneratedNameForNode(expression);
        }
        else
        {
            iterator = f.NewTempVariable();
        }

        Node result;
        if (AstUtil.IsIdentifier(expression))
        {
            result = f.NewGeneratedNameForNode(iterator);
        }
        else
        {
            result = f.NewTempVariable();
        }

        var nonUserCode = f.NewTempVariable();
        var done = f.NewTempVariable();
        EmitContext().AddVariableDeclaration(done);
        var errorRecord = f.NewUniqueName("e");
        var catchVariable = f.NewGeneratedNameForNode(errorRecord);
        var returnMethod = f.NewTempVariable();
        var callValues = f.NewAsyncValuesHelper(expression);
        callValues.Loc = node.Expression.Loc;
        var callNext = f.NewCallExpression(
            f.NewPropertyAccessExpression(iterator, null, f.NewIdentifier("next"), NodeFlags.None),
            null, null,
            f.NewNodeList([]),
            NodeFlags.None);
        var getDone = f.NewPropertyAccessExpression(result, null, f.NewIdentifier("done"), NodeFlags.None);
        var getValue = f.NewPropertyAccessExpression(result, null, f.NewIdentifier("value"), NodeFlags.None);
        var callReturn = f.NewFunctionCallCall(returnMethod, iterator, []);

        EmitContext().AddVariableDeclaration(errorRecord);
        EmitContext().AddVariableDeclaration(returnMethod);

        // if we are enclosed in an outer loop ensure we reset 'errorRecord' per each iteration
        Node initializer;
        if ((ancestorFacts & forAwaitHierarchyFactsIterationContainer) != 0)
        {
            initializer = f.InlineExpressions([
                f.NewAssignmentExpression(errorRecord, f.NewVoidZeroExpression()),
                callValues,
            ]);
        }
        else
        {
            initializer = callValues;
        }

        // Build the for statement
        var iteratorDecl = f.NewVariableDeclaration(iterator, null, null, initializer);
        iteratorDecl.Loc = node.Expression.Loc;
        var varDeclList = f.NewVariableDeclarationList(f.NewNodeList([
            f.NewVariableDeclaration(nonUserCode, null, null, f.NewKeywordExpression(Kind.TrueKeyword)),
            iteratorDecl,
            f.NewVariableDeclaration(result, null, null, null),
        ]), NodeFlags.None);
        varDeclList.Loc = node.Expression.Loc;

        var condition = f.InlineExpressions([
            f.NewAssignmentExpression(result, createDownlevelAwait(callNext)),
            f.NewAssignmentExpression(done, getDone),
            f.NewPrefixUnaryExpression(Kind.ExclamationToken, done),
        ]);

        var incrementor = f.NewAssignmentExpression(nonUserCode, f.NewKeywordExpression(Kind.TrueKeyword));

        var forStatement = f.NewForStatement(
            varDeclList,
            condition,
            incrementor,
            convertForOfStatementHead(node, getValue, nonUserCode));
        forStatement.Loc = node.Loc;
        EmitContext().AddEmitFlags(forStatement, EFNoTokenTrailingSourceMaps);
        EmitContext().SetOriginal(forStatement, node.AsNode());

        // Build the try/catch/finally
        var tryBlock = f.NewBlock(f.NewNodeList([
            f.RestoreEnclosingLabel(forStatement, outermostLabeledStatement),
        ]), true);

        // catch clause: { e_1 = { error: e_2 }; }
        var catchBody = f.NewBlock(f.NewNodeList([
            f.NewExpressionStatement(
                f.NewAssignmentExpression(
                    errorRecord,
                    f.NewObjectLiteralExpression(f.NewNodeList([
                        f.NewPropertyAssignment(null, f.NewIdentifier("error"), null, null, catchVariable),
                    ]), false))),
        ]), false);
        EmitContext().AddEmitFlags(catchBody, EFSingleLine);
        var catchClause = f.NewCatchClause(
            f.NewVariableDeclaration(catchVariable, null, null, null),
            catchBody);

        // finally block
        // inner try: if (!nonUserCode && !done && (returnMethod = iterator.return)) await returnMethod.call(iterator);
        var innerIfCondition = f.NewBinaryExpression(
            null,
            f.NewBinaryExpression(
                null,
                f.NewPrefixUnaryExpression(Kind.ExclamationToken, nonUserCode),
                null,
                f.NewToken(Kind.AmpersandAmpersandToken),
                f.NewPrefixUnaryExpression(Kind.ExclamationToken, done)),
            null,
            f.NewToken(Kind.AmpersandAmpersandToken),
            f.NewAssignmentExpression(
                returnMethod,
                f.NewPropertyAccessExpression(iterator, null, f.NewIdentifier("return"), NodeFlags.None)));
        var innerIfStatement = f.NewIfStatement(
            innerIfCondition,
            f.NewExpressionStatement(createDownlevelAwait(callReturn)),
            null);
        EmitContext().AddEmitFlags(innerIfStatement, EFSingleLine);

        var innerTryBlock = f.NewBlock(f.NewNodeList([innerIfStatement]), false);

        // inner finally: if (errorRecord) throw errorRecord.error;
        var innerFinallyIf = f.NewIfStatement(
            errorRecord,
            f.NewThrowStatement(
                f.NewPropertyAccessExpression(errorRecord, null, f.NewIdentifier("error"), NodeFlags.None)),
            null);
        EmitContext().AddEmitFlags(innerFinallyIf, EFSingleLine);
        var innerFinallyBlock = f.NewBlock(f.NewNodeList([innerFinallyIf]), false);
        EmitContext().AddEmitFlags(innerFinallyBlock, EFSingleLine);

        var innerTryStatement = f.NewTryStatement(innerTryBlock, null, innerFinallyBlock);
        var finallyBlock = f.NewBlock(f.NewNodeList([innerTryStatement]), true);

        return f.NewTryStatement(tryBlock, catchClause, finallyBlock);
    }

    internal Node visitConstructorDeclaration(Node node)
    {
        var decl = node.AsConstructorDeclaration();
        var savedEnclosingFunctionFlags = enclosingFunctionFlags;
        enclosingFunctionFlags = AstUtil.GetFunctionFlags(node);
        var updated = Factory().UpdateConstructorDeclaration(
            decl,
            decl.Modifiers(),
            null, /*typeParameters*/
            EmitContext().VisitParameters(decl.Parameters, Visitor()),
            null, /*returnType*/
            null, /*fullSignature*/
            EmitContext().VisitFunctionBody(node.Body(), Visitor()));
        enclosingFunctionFlags = savedEnclosingFunctionFlags;
        return updated;
    }

    internal Node visitGetAccessorDeclaration(Node node)
    {
        var decl = node.AsGetAccessorDeclaration();
        var savedEnclosingFunctionFlags = enclosingFunctionFlags;
        enclosingFunctionFlags = AstUtil.GetFunctionFlags(node);
        var updated = Factory().UpdateGetAccessorDeclaration(
            decl,
            decl.Modifiers(),
            Visitor().VisitNode(decl.Name()),
            null, /*typeParameters*/
            EmitContext().VisitParameters(decl.Parameters, Visitor()),
            null, /*returnType*/
            null, /*fullSignature*/
            EmitContext().VisitFunctionBody(node.Body(), Visitor()));
        enclosingFunctionFlags = savedEnclosingFunctionFlags;
        return updated;
    }

    internal Node visitSetAccessorDeclaration(Node node)
    {
        var decl = node.AsSetAccessorDeclaration();
        var savedEnclosingFunctionFlags = enclosingFunctionFlags;
        enclosingFunctionFlags = AstUtil.GetFunctionFlags(node);
        var updated = Factory().UpdateSetAccessorDeclaration(
            decl,
            decl.Modifiers(),
            Visitor().VisitNode(decl.Name()),
            null, /*typeParameters*/
            EmitContext().VisitParameters(decl.Parameters, Visitor()),
            null, /*returnType*/
            null, /*fullSignature*/
            EmitContext().VisitFunctionBody(node.Body(), Visitor()));
        enclosingFunctionFlags = savedEnclosingFunctionFlags;
        return updated;
    }

    internal Node visitMethodDeclaration(Node node)
    {
        var decl = node.AsMethodDeclaration();
        var savedEnclosingFunctionFlags = enclosingFunctionFlags;
        enclosingFunctionFlags = AstUtil.GetFunctionFlags(node);

        ModifierList modifiers;
        if ((enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            modifiers = visitModifiersNoAsync(decl.Modifiers());
        }
        else
        {
            modifiers = decl.Modifiers();
        }

        Node asteriskToken;
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0)
        {
            asteriskToken = null;
        }
        else
        {
            asteriskToken = decl.AsteriskToken;
        }

        NodeList parameters;
        Node body;
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0 && (enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            parameters = transformAsyncGeneratorFunctionParameterList(node);
            body = transformAsyncGeneratorFunctionBody(node);
        }
        else
        {
            parameters = EmitContext().VisitParameters(decl.Parameters, Visitor());
            body = EmitContext().VisitFunctionBody(node.Body(), Visitor());
        }

        var updated = Factory().UpdateMethodDeclaration(
            decl,
            modifiers,
            asteriskToken,
            Visitor().VisitNode(decl.Name()),
            null, /*postfixToken*/
            null, /*typeParameters*/
            parameters,
            null, /*returnType*/
            null, /*fullSignature*/
            body);
        enclosingFunctionFlags = savedEnclosingFunctionFlags;
        return updated;
    }

    internal Node visitFunctionDeclaration(Node node)
    {
        var decl = node.AsFunctionDeclaration();
        var savedEnclosingFunctionFlags = enclosingFunctionFlags;
        enclosingFunctionFlags = AstUtil.GetFunctionFlags(node);

        ModifierList modifiers;
        if ((enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            modifiers = visitModifiersNoAsync(decl.Modifiers());
        }
        else
        {
            modifiers = decl.Modifiers();
        }

        Node asteriskToken;
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0)
        {
            asteriskToken = null;
        }
        else
        {
            asteriskToken = decl.AsteriskToken;
        }

        NodeList parameters;
        Node body;
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0 && (enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            parameters = transformAsyncGeneratorFunctionParameterList(node);
            body = transformAsyncGeneratorFunctionBody(node);
        }
        else
        {
            parameters = EmitContext().VisitParameters(decl.Parameters, Visitor());
            body = EmitContext().VisitFunctionBody(node.Body(), Visitor());
        }

        var updated = Factory().UpdateFunctionDeclaration(
            decl,
            modifiers,
            asteriskToken,
            decl.Name(),
            null, /*typeParameters*/
            parameters,
            null, /*returnType*/
            null, /*fullSignature*/
            body);
        enclosingFunctionFlags = savedEnclosingFunctionFlags;
        return updated;
    }

    internal Node visitArrowFunction(Node node)
    {
        var decl = node.AsArrowFunction();
        var savedEnclosingFunctionFlags = enclosingFunctionFlags;
        enclosingFunctionFlags = AstUtil.GetFunctionFlags(node);
        var updated = Factory().UpdateArrowFunction(
            decl,
            decl.Modifiers(),
            null, /*typeParameters*/
            EmitContext().VisitParameters(decl.Parameters, Visitor()),
            null, /*returnType*/
            null, /*fullSignature*/
            decl.EqualsGreaterThanToken,
            EmitContext().VisitFunctionBody(node.Body(), Visitor()));
        enclosingFunctionFlags = savedEnclosingFunctionFlags;
        return updated;
    }

    internal Node visitFunctionExpression(Node node)
    {
        var decl = node.AsFunctionExpression();
        var savedEnclosingFunctionFlags = enclosingFunctionFlags;
        enclosingFunctionFlags = AstUtil.GetFunctionFlags(node);

        ModifierList modifiers;
        if ((enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            modifiers = visitModifiersNoAsync(decl.Modifiers());
        }
        else
        {
            modifiers = decl.Modifiers();
        }

        Node asteriskToken;
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0)
        {
            asteriskToken = null;
        }
        else
        {
            asteriskToken = decl.AsteriskToken;
        }

        NodeList parameters;
        Node body;
        if ((enclosingFunctionFlags & FunctionFlags.Async) != 0 && (enclosingFunctionFlags & FunctionFlags.Generator) != 0)
        {
            parameters = transformAsyncGeneratorFunctionParameterList(node);
            body = transformAsyncGeneratorFunctionBody(node);
        }
        else
        {
            parameters = EmitContext().VisitParameters(decl.Parameters, Visitor());
            body = EmitContext().VisitFunctionBody(node.Body(), Visitor());
        }

        var updated = Factory().UpdateFunctionExpression(
            decl,
            modifiers,
            asteriskToken,
            decl.Name(),
            null, /*typeParameters*/
            parameters,
            null, /*returnType*/
            null, /*fullSignature*/
            body);
        enclosingFunctionFlags = savedEnclosingFunctionFlags;
        return updated;
    }

    internal NodeList transformAsyncGeneratorFunctionParameterList(Node node)
    {
        if (isSimpleParameterList(node.Parameters()))
        {
            return EmitContext().VisitParameters(node.ParameterList(), Visitor());
        }
        // Add fixed parameters to preserve the function's `length` property.
        var newParameters = new List<Node>();
        foreach (var parameter in node.Parameters())
        {
            var param = parameter.AsParameterDeclaration();
            if (param.Initializer != null || param.DotDotDotToken != null)
            {
                break;
            }
            var newParameter = Factory().NewParameterDeclaration(
                null,
                null,
                Factory().NewGeneratedNameForNodeEx(param.Name(), new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.ReservedInNestedScopes }),
                null,
                null,
                null);
            newParameters.Add(newParameter);
        }
        var newParametersArray = Factory().NewNodeList(newParameters.ToArray());
        newParametersArray.Loc = node.ParameterList().Loc;
        return newParametersArray;
    }

    internal Node transformAsyncGeneratorFunctionBody(Node node)
    {
        var f = Factory();
        NodeList innerParameters = null;
        if (!isSimpleParameterList(node.Parameters()))
        {
            innerParameters = EmitContext().VisitParameters(node.ParameterList(), Visitor());
        }

        var savedCapturedSuperProperties = capturedSuperProperties;
        var savedHasSuperElementAccess = hasSuperElementAccess;
        var savedHasSuperPropertyAssignment = hasSuperPropertyAssignment;
        var savedSuperBinding = superBinding;
        var savedSuperIndexBinding = superIndexBinding;
        capturedSuperProperties = new OrderedSet<string>();
        hasSuperElementAccess = false;
        hasSuperPropertyAssignment = false;
        superBinding = f.NewUniqueNameEx("_super", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });
        superIndexBinding = f.NewUniqueNameEx("_superIndex", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });

        var asyncBody = f.UpdateBlock(
            node.Body().AsBlock(),
            Visitor().VisitNodes(node.Body().StatementList()),
            node.Body().AsBlock().MultiLine);
        asyncBody = f.UpdateBlock(
            asyncBody.AsBlock(),
            EmitContext().EndAndMergeVariableEnvironmentList(asyncBody.StatementList()),
            asyncBody.AsBlock().MultiLine);

        // Substitute super property accesses with _super/_superIndex helpers
        var emitSuperHelpers = capturedSuperProperties.Size() > 0 || hasSuperElementAccess;
        if (emitSuperHelpers)
        {
            asyncBody = substituteSuperAccessesInBody(asyncBody);
        }

        NodeList innerParams;
        if (innerParameters != null)
        {
            innerParams = innerParameters;
        }
        else
        {
            innerParams = f.NewNodeList([]);
        }

        Node name = null;
        if (node.Name() != null)
        {
            name = f.NewGeneratedNameForNode(node.Name());
        }

        var generatorFunc = f.NewFunctionExpression(
            null, /*modifiers*/
            f.NewToken(Kind.AsteriskToken),
            name,
            null, /*typeParameters*/
            innerParams,
            null, /*returnType*/
            null, /*fullSignature*/
            asyncBody);

        var returnStatement = f.NewReturnStatement(
            f.NewAsyncGeneratorHelper(
                generatorFunc,
                (forAwaitHierarchyFacts & forAwaitHierarchyFactsHasLexicalThis) != 0));

        EmitContext().StartVariableEnvironment();
        if (emitSuperHelpers)
        {
            if (capturedSuperProperties.Size() > 0)
            {
                EmitContext().AddInitializationStatement(createSuperAccessVariableStatement());
            }
        }

        Node[] outerStatements = [returnStatement];

        var block = f.UpdateBlock(
            node.Body().AsBlock(),
            EmitContext().EndAndMergeVariableEnvironmentList(f.NewNodeList(outerStatements)),
            node.Body().AsBlock().MultiLine);

        if (emitSuperHelpers && hasSuperElementAccess)
        {
            if (hasSuperPropertyAssignment)
            {
                EmitContext().AddEmitHelper(block, PrinterUtil.AdvancedAsyncSuperHelper);
            }
            else
            {
                EmitContext().AddEmitHelper(block, PrinterUtil.AsyncSuperHelper);
            }
        }

        capturedSuperProperties = savedCapturedSuperProperties;
        hasSuperElementAccess = savedHasSuperElementAccess;
        hasSuperPropertyAssignment = savedHasSuperPropertyAssignment;
        superBinding = savedSuperBinding;
        superIndexBinding = savedSuperIndexBinding;

        return block;
    }
}
