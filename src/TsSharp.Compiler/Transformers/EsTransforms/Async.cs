// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/async.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;

namespace TsSharp.Transformers.EsTransforms;

[Flags]
internal enum asyncContextFlags
{
    asyncContextNonTopLevel = 1 << 0,
    asyncContextHasLexicalThis = 1 << 1,
}

internal struct lexicalArgumentsInfo
{
    internal Node binding;
    internal bool used;
}

internal sealed partial class asyncTransformer : superAccessState
{
    internal asyncContextFlags contextFlags;

    internal Set<string> enclosingFunctionParameterNames;
    internal lexicalArgumentsInfo lexicalArguments;

    internal NodeVisitor asyncBodyVisitor;
    internal NodeVisitor fallbackNodeVisitor;
}

public static partial class EsTransformsUtil
{
    internal static Transformer newAsyncTransformer(TransformOptions opts)
    {
        var tx = new asyncTransformer();
        var result = tx.NewTransformer(tx.visit, opts.Context);
        tx.initSuperAccessVisitor(tx.EmitContext(), tx.Factory());
        tx.asyncBodyVisitor = tx.EmitContext().NewNodeVisitor(tx.visitAsyncBodyNode);
        tx.fallbackNodeVisitor = tx.EmitContext().NewNodeVisitor(tx.visitFallback);
        return result;
    }
}

internal sealed partial class asyncTransformer
{
    internal Node visitSourceFile(SourceFile node)
    {
        if (node.IsDeclarationFile)
        {
            return node.AsNode();
        }

        setContextFlag(asyncContextFlags.asyncContextNonTopLevel, false);
        setContextFlag(asyncContextFlags.asyncContextHasLexicalThis, false);
        var visited = Visitor().VisitEachChild(node.AsNode());
        EmitContext().AddEmitHelper(visited, EmitContext().ReadEmitHelpers());
        return visited;
    }

    internal void setContextFlag(asyncContextFlags flag, bool val)
    {
        if (val)
        {
            contextFlags |= flag;
        }
        else
        {
            contextFlags &= ~flag;
        }
    }

    internal bool inContext(asyncContextFlags flags) => (contextFlags & flags) != 0;

    internal bool inTopLevelContext() => !inContext(asyncContextFlags.asyncContextNonTopLevel);

    internal bool inHasLexicalThisContext() => inContext(asyncContextFlags.asyncContextHasLexicalThis);

    internal Node doWithContext(asyncContextFlags flags, Func<asyncTransformer, Node, Node> cb, Node node)
    {
        var flagsToSet = flags & ~contextFlags;
        if (flagsToSet != 0)
        {
            setContextFlag(flagsToSet, true);
            var result = cb(this, node);
            setContextFlag(flagsToSet, false);
            return result;
        }
        return cb(this, node);
    }

    internal Node visitDefault(Node node) => Visitor().VisitEachChild(node);

    internal Node fallbackVisitor(Node node)
    {
        if (capturedSuperProperties == null && lexicalArguments.binding == null)
        {
            return node;
        }
        trackSuperAccess(node);
        switch (node.Kind)
        {
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.Constructor:
                return node;
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.VariableDeclaration:
                // fall through to visitEachChild
                break;
            case Kind.Identifier:
                if (lexicalArguments.binding != null &&
                    node.Text() == "arguments" &&
                    !AstUtil.IsIdentifierName(node) &&
                    !AstUtil.IsLabelName(node))
                {
                    lexicalArguments.used = true;
                    return lexicalArguments.binding;
                }
                break;
        }
        return fallbackNodeVisitor.VisitEachChild(node);
    }

    internal Node visitFallback(Node node) => fallbackVisitor(node);

    internal Node visit(Node node)
    {
        var restoreHasLexicalThis = false;
        if ((EmitContext().EmitFlags(node) & EFNoLexicalThis) != 0 && inHasLexicalThisContext())
        {
            setContextFlag(asyncContextFlags.asyncContextHasLexicalThis, false);
            restoreHasLexicalThis = true; // Go: defer tx.setContextFlag(asyncContextHasLexicalThis, true)
        }
        try
        {
            if ((node.SubtreeFacts() & (SubtreeContainsAnyAwait | SubtreeContainsAwait)) == 0)
            {
                return fallbackVisitor(node);
            }
            trackSuperAccess(node);
            switch (node.Kind)
            {
                case Kind.AsyncKeyword:
                    // ES2017 async modifier should be elided for targets < ES2017
                    return null;
                case Kind.SourceFile:
                    return visitSourceFile(node.AsSourceFile());
                case Kind.AwaitExpression:
                    return visitAwaitExpression(node.AsAwaitExpression());
                case Kind.MethodDeclaration:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel | asyncContextFlags.asyncContextHasLexicalThis, static (tx, n) => tx.visitMethodDeclaration(n), node);
                case Kind.FunctionDeclaration:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel | asyncContextFlags.asyncContextHasLexicalThis, static (tx, n) => tx.visitFunctionDeclaration(n), node);
                case Kind.FunctionExpression:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel | asyncContextFlags.asyncContextHasLexicalThis, static (tx, n) => tx.visitFunctionExpression(n), node);
                case Kind.ArrowFunction:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel, static (tx, n) => tx.visitArrowFunction(n), node);
                case Kind.GetAccessor:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel | asyncContextFlags.asyncContextHasLexicalThis, static (tx, n) => tx.visitGetAccessorDeclaration(n), node);
                case Kind.SetAccessor:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel | asyncContextFlags.asyncContextHasLexicalThis, static (tx, n) => tx.visitSetAccessorDeclaration(n), node);
                case Kind.Constructor:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel | asyncContextFlags.asyncContextHasLexicalThis, static (tx, n) => tx.visitConstructorDeclaration(n), node);
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                    return doWithContext(asyncContextFlags.asyncContextNonTopLevel | asyncContextFlags.asyncContextHasLexicalThis, static (tx, n) => tx.visitDefault(n), node);
                default:
                    return Visitor().VisitEachChild(node);
            }
        }
        finally
        {
            if (restoreHasLexicalThis)
            {
                setContextFlag(asyncContextFlags.asyncContextHasLexicalThis, true);
            }
        }
    }

    internal Node visitAsyncBodyNode(Node node)
    {
        if (isNodeWithPossibleHoistedDeclaration(node))
        {
            switch (node.Kind)
            {
                case Kind.VariableStatement:
                    return visitVariableStatementInAsyncBody(node);
                case Kind.ForStatement:
                    return visitForStatementInAsyncBody(node.AsForStatement());
                case Kind.ForInStatement:
                    return visitForInStatementInAsyncBody(node.AsForInOrOfStatement());
                case Kind.ForOfStatement:
                    return visitForOfStatementInAsyncBody(node.AsForInOrOfStatement());
                case Kind.CatchClause:
                    return visitCatchClauseInAsyncBody(node.AsCatchClause());
                case Kind.Block:
                case Kind.SwitchStatement:
                case Kind.CaseBlock:
                case Kind.CaseClause:
                case Kind.DefaultClause:
                case Kind.TryStatement:
                case Kind.DoStatement:
                case Kind.WhileStatement:
                case Kind.IfStatement:
                case Kind.WithStatement:
                case Kind.LabeledStatement:
                    return asyncBodyVisitor.VisitEachChild(node);
            }
        }
        return visit(node);
    }

    internal Node visitCatchClauseInAsyncBody(CatchClause node)
    {
        var catchClauseNames = new Set<string>();
        if (node.VariableDeclaration != null)
        {
            recordDeclarationName(node.VariableDeclaration, catchClauseNames);
        }

        // names declared in a catch variable are block scoped
        Set<string> catchClauseUnshadowedNames = null;
        var keys = catchClauseNames.Keys();
        if (keys != null)
        {
            foreach (var escapedName in keys)
            {
                if (enclosingFunctionParameterNames != null && enclosingFunctionParameterNames.Has(escapedName))
                {
                    if (catchClauseUnshadowedNames == null)
                    {
                        catchClauseUnshadowedNames = enclosingFunctionParameterNames.Clone();
                    }
                    catchClauseUnshadowedNames.Delete(escapedName);
                }
            }
        }

        if (catchClauseUnshadowedNames != null)
        {
            var savedEnclosingFunctionParameterNames = enclosingFunctionParameterNames;
            enclosingFunctionParameterNames = catchClauseUnshadowedNames;
            var result = asyncBodyVisitor.VisitEachChild(node.AsNode());
            enclosingFunctionParameterNames = savedEnclosingFunctionParameterNames;
            return result;
        }
        return asyncBodyVisitor.VisitEachChild(node.AsNode());
    }

    internal Node visitVariableStatementInAsyncBody(Node node)
    {
        var declList = node.AsVariableStatement().DeclarationList;
        if (isVariableDeclarationListWithCollidingName(declList))
        {
            var expression = visitVariableDeclarationListWithCollidingNames(declList.AsVariableDeclarationList(), false);
            if (expression != null)
            {
                return Factory().NewExpressionStatement(expression);
            }
            return null;
        }
        return Visitor().VisitEachChild(node);
    }

    internal Node visitForInStatementInAsyncBody(ForInOrOfStatement node)
    {
        Node visitedInitializer;
        if (isVariableDeclarationListWithCollidingName(node.Initializer))
        {
            visitedInitializer = visitVariableDeclarationListWithCollidingNames(node.Initializer.AsVariableDeclarationList(), true);
        }
        else
        {
            visitedInitializer = Visitor().VisitNode(node.Initializer);
        }

        return Factory().UpdateForInOrOfStatement(
            node,
            null, /*awaitModifier*/
            visitedInitializer,
            Visitor().VisitNode(node.Expression),
            asyncBodyVisitor.VisitEmbeddedStatement(node.Statement));
    }

    internal Node visitForOfStatementInAsyncBody(ForInOrOfStatement node)
    {
        Node visitedInitializer;
        if (isVariableDeclarationListWithCollidingName(node.Initializer))
        {
            visitedInitializer = visitVariableDeclarationListWithCollidingNames(node.Initializer.AsVariableDeclarationList(), true);
        }
        else
        {
            visitedInitializer = Visitor().VisitNode(node.Initializer);
        }

        return Factory().UpdateForInOrOfStatement(
            node,
            Visitor().VisitNode(node.AwaitModifier),
            visitedInitializer,
            Visitor().VisitNode(node.Expression),
            asyncBodyVisitor.VisitEmbeddedStatement(node.Statement));
    }

    internal Node visitForStatementInAsyncBody(ForStatement node)
    {
        var initializer = node.Initializer;
        Node visitedInitializer;
        if (initializer != null && isVariableDeclarationListWithCollidingName(initializer))
        {
            visitedInitializer = visitVariableDeclarationListWithCollidingNames(initializer.AsVariableDeclarationList(), false);
        }
        else
        {
            visitedInitializer = Visitor().VisitNode(node.Initializer);
        }

        return Factory().UpdateForStatement(
            node,
            visitedInitializer,
            Visitor().VisitNode(node.Condition),
            Visitor().VisitNode(node.Incrementor),
            asyncBodyVisitor.VisitEmbeddedStatement(node.Statement));
    }

    /// <summary>
    /// visitAwaitExpression visits an AwaitExpression node.
    ///
    /// This function will be called any time a ES2017 await expression is encountered.
    /// </summary>
    internal Node visitAwaitExpression(AwaitExpression node)
    {
        // do not downlevel a top-level await as it is module syntax...
        if (inTopLevelContext())
        {
            return Visitor().VisitEachChild(node.AsNode());
        }
        var yieldExpr = Factory().NewYieldExpression(
            null, /*asteriskToken*/
            Visitor().VisitNode(node.Expression));
        yieldExpr.Loc = node.Loc;
        EmitContext().SetOriginal(yieldExpr, node.AsNode());
        return yieldExpr;
    }

    internal Node visitConstructorDeclaration(Node node)
    {
        var decl = node.AsConstructorDeclaration();
        var savedLexicalArguments = lexicalArguments;
        lexicalArguments = default;
        var updated = Factory().UpdateConstructorDeclaration(
            decl,
            Visitor().VisitModifiers(decl.Modifiers()),
            null, /*typeParameters*/
            EmitContext().VisitParameters(decl.Parameters, Visitor()),
            null, /*returnType*/
            null, /*fullSignature*/
            transformMethodBody(node));
        lexicalArguments = savedLexicalArguments;
        return updated;
    }

    /// <summary>
    /// visitMethodDeclaration visits a MethodDeclaration node.
    ///
    /// This function will be called when one of the following conditions are met:
    /// - The node is marked as async
    /// </summary>
    internal Node visitMethodDeclaration(Node node)
    {
        var decl = node.AsMethodDeclaration();
        var functionFlags = AstUtil.GetFunctionFlags(node);
        var savedLexicalArguments = lexicalArguments;
        lexicalArguments = default;

        NodeList parameters;
        Node body;
        if ((functionFlags & FunctionFlags.Async) != 0)
        {
            parameters = transformAsyncFunctionParameterList(node);
            body = transformAsyncFunctionBody(node, parameters);
        }
        else
        {
            parameters = EmitContext().VisitParameters(decl.Parameters, Visitor());
            body = transformMethodBody(node);
        }

        var updated = Factory().UpdateMethodDeclaration(
            decl,
            Visitor().VisitModifiers(decl.Modifiers()),
            decl.AsteriskToken,
            decl.Name(),
            null, /*postfixToken*/
            null, /*typeParameters*/
            parameters,
            null, /*returnType*/
            null, /*fullSignature*/
            body);
        lexicalArguments = savedLexicalArguments;
        return updated;
    }

    internal Node visitGetAccessorDeclaration(Node node)
    {
        var decl = node.AsGetAccessorDeclaration();
        var savedLexicalArguments = lexicalArguments;
        lexicalArguments = default;
        var updated = Factory().UpdateGetAccessorDeclaration(
            decl,
            Visitor().VisitModifiers(decl.Modifiers()),
            decl.Name(),
            null, /*typeParameters*/
            EmitContext().VisitParameters(decl.Parameters, Visitor()),
            null, /*returnType*/
            null, /*fullSignature*/
            transformMethodBody(node));
        lexicalArguments = savedLexicalArguments;
        return updated;
    }

    internal Node visitSetAccessorDeclaration(Node node)
    {
        var decl = node.AsSetAccessorDeclaration();
        var savedLexicalArguments = lexicalArguments;
        lexicalArguments = default;
        var updated = Factory().UpdateSetAccessorDeclaration(
            decl,
            Visitor().VisitModifiers(decl.Modifiers()),
            decl.Name(),
            null, /*typeParameters*/
            EmitContext().VisitParameters(decl.Parameters, Visitor()),
            null, /*returnType*/
            null, /*fullSignature*/
            transformMethodBody(node));
        lexicalArguments = savedLexicalArguments;
        return updated;
    }

    /// <summary>
    /// visitFunctionDeclaration visits a FunctionDeclaration node.
    ///
    /// This function will be called when one of the following conditions are met:
    /// - The node is marked async
    /// </summary>
    internal Node visitFunctionDeclaration(Node node)
    {
        var decl = node.AsFunctionDeclaration();
        var functionFlags = AstUtil.GetFunctionFlags(node);
        var savedLexicalArguments = lexicalArguments;
        lexicalArguments = default;

        NodeList parameters;
        Node body;
        if ((functionFlags & FunctionFlags.Async) != 0)
        {
            parameters = transformAsyncFunctionParameterList(node);
            body = transformAsyncFunctionBody(node, parameters);
        }
        else
        {
            parameters = EmitContext().VisitParameters(decl.Parameters, Visitor());
            body = EmitContext().VisitFunctionBody(decl.Body, Visitor());
        }

        var updated = Factory().UpdateFunctionDeclaration(
            decl,
            Visitor().VisitModifiers(decl.Modifiers()),
            decl.AsteriskToken,
            Visitor().VisitNode(decl.Name()),
            null, /*typeParameters*/
            parameters,
            null, /*returnType*/
            null, /*fullSignature*/
            body);
        lexicalArguments = savedLexicalArguments;
        return updated;
    }

    /// <summary>
    /// visitFunctionExpression visits a FunctionExpression node.
    ///
    /// This function will be called when one of the following conditions are met:
    /// - The node is marked async
    /// </summary>
    internal Node visitFunctionExpression(Node node)
    {
        var decl = node.AsFunctionExpression();
        var functionFlags = AstUtil.GetFunctionFlags(node);
        var savedLexicalArguments = lexicalArguments;
        lexicalArguments = default;

        NodeList parameters;
        Node body;
        if ((functionFlags & FunctionFlags.Async) != 0)
        {
            parameters = transformAsyncFunctionParameterList(node);
            body = transformAsyncFunctionBody(node, parameters);
        }
        else
        {
            parameters = EmitContext().VisitParameters(decl.Parameters, Visitor());
            body = EmitContext().VisitFunctionBody(decl.Body, Visitor());
        }

        var updated = Factory().UpdateFunctionExpression(
            decl,
            Visitor().VisitModifiers(decl.Modifiers()),
            decl.AsteriskToken,
            Visitor().VisitNode(decl.Name()),
            null, /*typeParameters*/
            parameters,
            null, /*returnType*/
            null, /*fullSignature*/
            body);
        lexicalArguments = savedLexicalArguments;
        return updated;
    }

    /// <summary>
    /// visitArrowFunction visits an ArrowFunction.
    ///
    /// This function will be called when one of the following conditions are met:
    /// - The node is marked async
    /// </summary>
    internal Node visitArrowFunction(Node node)
    {
        // `arguments` in class static blocks is always an error, but we preserve Strada's emit
        // behavior for baseline compatibility. In Strada, checker-based `isArgumentsLocalBinding`
        // returns false for `arguments` in static blocks (since the binding doesn't exist due to
        // the error), so the async transform leaves them untouched.
        var restoreLexicalArguments = false;
        var savedLexicalArguments = default(lexicalArgumentsInfo);
        if ((EmitContext().EmitFlags(node) & EFNoLexicalArguments) != 0)
        {
            savedLexicalArguments = lexicalArguments;
            lexicalArguments = default;
            restoreLexicalArguments = true; // Go: defer func() { tx.lexicalArguments = savedLexicalArguments }()
        }
        try
        {
            var decl = node.AsArrowFunction();
            var functionFlags = AstUtil.GetFunctionFlags(node);

            NodeList parameters;
            Node body;
            if ((functionFlags & FunctionFlags.Async) != 0)
            {
                parameters = transformAsyncFunctionParameterList(node);
                body = transformAsyncFunctionBody(node, parameters);
            }
            else
            {
                parameters = EmitContext().VisitParameters(decl.Parameters, Visitor());
                body = EmitContext().VisitFunctionBody(decl.Body, Visitor());
            }

            return Factory().UpdateArrowFunction(
                decl,
                Visitor().VisitModifiers(decl.Modifiers()),
                null, /*typeParameters*/
                parameters,
                null, /*returnType*/
                null, /*fullSignature*/
                decl.EqualsGreaterThanToken,
                body);
        }
        finally
        {
            if (restoreLexicalArguments)
            {
                lexicalArguments = savedLexicalArguments;
            }
        }
    }

    internal void recordDeclarationName(Node node, Set<string> names)
    {
        var name = node.Name();
        if (name == null)
        {
            return;
        }
        if (AstUtil.IsIdentifier(name))
        {
            names.Add(name.Text());
        }
        else if (AstUtil.IsBindingPattern(name))
        {
            foreach (var element in name.AsBindingPattern().Elements.Nodes)
            {
                if (!AstUtil.IsOmittedExpression(element))
                {
                    recordDeclarationName(element, names);
                }
            }
        }
    }

    internal bool isVariableDeclarationListWithCollidingName(Node node)
    {
        if (node == null || !AstUtil.IsVariableDeclarationList(node) || (node.Flags & NodeFlags.BlockScoped) != 0)
        {
            return false;
        }
        foreach (var decl in node.AsVariableDeclarationList().Declarations.Nodes)
        {
            if (collidesWithParameterName(decl))
            {
                return true;
            }
        }
        return false;
    }

    internal Node visitVariableDeclarationListWithCollidingNames(VariableDeclarationList node, bool hasReceiver)
    {
        hoistVariableDeclarationList(node);

        var variables = new List<Node>();
        foreach (var decl in node.Declarations.Nodes)
        {
            if (decl.AsVariableDeclaration().Initializer != null)
            {
                variables.Add(decl);
            }
        }

        if (variables.Count == 0)
        {
            if (hasReceiver)
            {
                var name = node.Declarations.Nodes[0].Name();
                Node target;
                if (AstUtil.IsBindingPattern(name))
                {
                    target = TransformersUtil.ConvertBindingPatternToAssignmentPattern(EmitContext(), name.AsBindingPattern());
                }
                else
                {
                    target = name;
                }
                return Visitor().VisitNode(target);
            }
            return null;
        }

        var expressions = new List<Node>();
        foreach (var variable in variables)
        {
            expressions.Add(transformInitializedVariable(variable.AsVariableDeclaration()));
        }
        return Factory().InlineExpressions(expressions.ToArray());
    }

    internal void hoistVariableDeclarationList(VariableDeclarationList node)
    {
        foreach (var decl in node.Declarations.Nodes)
        {
            hoistVariable(decl);
        }
    }

    internal void hoistVariable(Node node)
    {
        var name = node.Name();
        if (name == null)
        {
            return;
        }
        if (AstUtil.IsIdentifier(name))
        {
            EmitContext().AddVariableDeclaration(name);
        }
        else if (AstUtil.IsBindingPattern(name))
        {
            foreach (var element in name.AsBindingPattern().Elements.Nodes)
            {
                if (!AstUtil.IsOmittedExpression(element))
                {
                    hoistVariable(element);
                }
            }
        }
    }

    internal Node transformInitializedVariable(VariableDeclaration node)
    {
        Node target;
        if (AstUtil.IsBindingPattern(node.Name()))
        {
            target = TransformersUtil.ConvertBindingPatternToAssignmentPattern(EmitContext(), node.Name().AsBindingPattern());
        }
        else
        {
            target = node.Name();
        }
        var converted = Factory().NewAssignmentExpression(target, node.Initializer);
        EmitContext().SetSourceMapRange(converted, node.Loc);
        return Visitor().VisitNode(converted);
    }

    internal bool collidesWithParameterName(Node node)
    {
        var name = node.Name();
        if (name == null)
        {
            return false;
        }
        if (AstUtil.IsIdentifier(name))
        {
            return enclosingFunctionParameterNames != null && enclosingFunctionParameterNames.Has(name.Text());
        }
        if (AstUtil.IsBindingPattern(name))
        {
            foreach (var element in name.AsBindingPattern().Elements.Nodes)
            {
                if (!AstUtil.IsOmittedExpression(element) && collidesWithParameterName(element))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal Node transformMethodBody(Node node)
    {
        var savedCapturedSuperProperties = capturedSuperProperties;
        var savedHasSuperElementAccess = hasSuperElementAccess;
        var savedHasSuperPropertyAssignment = hasSuperPropertyAssignment;
        var savedSuperBinding = superBinding;
        var savedSuperIndexBinding = superIndexBinding;
        capturedSuperProperties = new OrderedSet<string>();
        hasSuperElementAccess = false;
        hasSuperPropertyAssignment = false;
        superBinding = Factory().NewUniqueNameEx("_super", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });
        superIndexBinding = Factory().NewUniqueNameEx("_superIndex", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });

        EmitContext().StartVariableEnvironment();
        var updated = EmitContext().VisitFunctionBody(node.Body(), Visitor());

        // Minor optimization, emit `_super` helper to capture `super` access in an arrow.
        var emitSuperHelpers = (capturedSuperProperties.Size() > 0 || hasSuperElementAccess) &&
            (AstUtil.GetFunctionFlags(getOriginalIfFunctionLike(node)) & FunctionFlags.AsyncGenerator) != FunctionFlags.AsyncGenerator;

        if (emitSuperHelpers)
        {
            if (capturedSuperProperties.Size() > 0)
            {
                EmitContext().AddInitializationStatement(createSuperAccessVariableStatement());
            }
        }

        var mergedStatements = EmitContext().EndAndMergeVariableEnvironmentList(updated.StatementList());
        if (emitSuperHelpers && hasSuperElementAccess && !updated.AsBlock().MultiLine)
        {
            var newBlock = Factory().NewBlock(mergedStatements, true);
            newBlock.Loc = updated.Loc;
            updated = newBlock;
        }
        else
        {
            updated = Factory().UpdateBlock(updated.AsBlock(), mergedStatements, updated.AsBlock().MultiLine);
        }

        if (emitSuperHelpers && hasSuperElementAccess)
        {
            if (hasSuperPropertyAssignment)
            {
                EmitContext().AddEmitHelper(updated, PrinterUtil.AdvancedAsyncSuperHelper);
            }
            else
            {
                EmitContext().AddEmitHelper(updated, PrinterUtil.AsyncSuperHelper);
            }
        }

        capturedSuperProperties = savedCapturedSuperProperties;
        hasSuperElementAccess = savedHasSuperElementAccess;
        hasSuperPropertyAssignment = savedHasSuperPropertyAssignment;
        superBinding = savedSuperBinding;
        superIndexBinding = savedSuperIndexBinding;
        return updated;
    }

    internal Node createCaptureArgumentsStatement()
    {
        var variable = Factory().NewVariableDeclaration(
            lexicalArguments.binding,
            null,
            null,
            Factory().NewIdentifier("arguments"));
        var declList = Factory().NewVariableDeclarationList(Factory().NewNodeList([variable]), NodeFlags.None);
        var statement = Factory().NewVariableStatement(null, declList);
        EmitContext().AddEmitFlags(statement, EFStartOnNewLine | EFCustomPrologue);
        return statement;
    }

    internal NodeList transformAsyncFunctionParameterList(Node node)
    {
        if (isSimpleParameterList(node.Parameters()))
        {
            return EmitContext().VisitParameters(node.ParameterList(), Visitor());
        }

        var newParameters = new List<Node>();
        foreach (var parameter in node.Parameters())
        {
            var param = parameter.AsParameterDeclaration();
            if (param.Initializer != null || param.DotDotDotToken != null)
            {
                // for an arrow function, capture the remaining arguments in a rest parameter.
                // for any other function/method this isn't necessary as we can just use `arguments`.
                if (node.Kind == Kind.ArrowFunction)
                {
                    var restParameter = Factory().NewParameterDeclaration(
                        null,
                        Factory().NewToken(Kind.DotDotDotToken),
                        Factory().NewUniqueNameEx("args", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.ReservedInNestedScopes }),
                        null,
                        null,
                        null);
                    newParameters.Add(restParameter);
                }
                break;
            }
            // for arrow functions we capture fixed parameters to forward to `__awaiter`. For all other functions
            // we add fixed parameters to preserve the function's `length` property.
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

    internal Node transformAsyncFunctionBody(Node node, NodeList outerParameters)
    {
        var isArrow = node.Kind == Kind.ArrowFunction;
        var savedCapturedSuperProperties = capturedSuperProperties;
        var savedHasSuperElementAccess = hasSuperElementAccess;
        var savedHasSuperPropertyAssignment = hasSuperPropertyAssignment;
        var savedSuperBinding = superBinding;
        var savedSuperIndexBinding = superIndexBinding;
        if (!isArrow)
        {
            capturedSuperProperties = new OrderedSet<string>();
            hasSuperElementAccess = false;
            hasSuperPropertyAssignment = false;
            superBinding = Factory().NewUniqueNameEx("_super", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });
            superIndexBinding = Factory().NewUniqueNameEx("_superIndex", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel });
        }

        NodeList innerParameters = null;
        if (!isSimpleParameterList(node.Parameters()))
        {
            innerParameters = EmitContext().VisitParameters(node.ParameterList(), Visitor());
        }

        var savedLexicalArguments = lexicalArguments;
        var captureLexicalArguments = lexicalArguments.binding == null;
        if (captureLexicalArguments)
        {
            lexicalArguments = new lexicalArgumentsInfo
            {
                binding = Factory().NewUniqueName("arguments"),
            };
        }

        Node argumentsExpression = null;
        if (innerParameters != null)
        {
            if (isArrow)
            {
                // `node` does not have a simple parameter list, so `outerParameters` refers to placeholders that are
                // forwarded to `innerParameters`, matching how they are introduced in `transformAsyncFunctionParameterList`.
                var parameterBindings = new List<Node>();
                var outerLen = outerParameters.Nodes.Length;
                var nodeParameters = node.Parameters();
                for (var i = 0; i < nodeParameters.Length; i++)
                {
                    var param = nodeParameters[i];
                    if (i >= outerLen)
                    {
                        break;
                    }
                    var originalParameter = param.AsParameterDeclaration();
                    var outerParameter = outerParameters.Nodes[i].AsParameterDeclaration();
                    if (originalParameter.Initializer != null || originalParameter.DotDotDotToken != null)
                    {
                        parameterBindings.Add(Factory().NewSpreadElement(outerParameter.Name()));
                        break;
                    }
                    parameterBindings.Add(outerParameter.Name());
                }
                argumentsExpression = Factory().NewArrayLiteralExpression(Factory().NewNodeList(parameterBindings.ToArray()), false);
            }
            else
            {
                argumentsExpression = Factory().NewIdentifier("arguments");
            }
        }

        // An async function is emit as an outer function that calls an inner
        // generator function. To preserve lexical bindings, we pass the current
        // `this` and `arguments` objects to `__awaiter`. The generator function
        // passed to `__awaiter` is executed inside of the callback to the
        // promise constructor.

        var savedEnclosingFunctionParameterNames = enclosingFunctionParameterNames;
        enclosingFunctionParameterNames = new Set<string>();
        foreach (var parameter in node.Parameters())
        {
            recordDeclarationName(parameter, enclosingFunctionParameterNames);
        }

        var hasLexicalThis = inHasLexicalThisContext();

        var asyncBody = transformAsyncFunctionBodyWorker(node.Body());
        asyncBody = Factory().UpdateBlock(
            asyncBody.AsBlock(),
            EmitContext().EndAndMergeVariableEnvironmentList(asyncBody.StatementList()),
            asyncBody.AsBlock().MultiLine);

        // Substitute super property accesses with _super/_superIndex helpers
        var emitSuperHelpers = capturedSuperProperties != null &&
            (capturedSuperProperties.Size() > 0 || hasSuperElementAccess);
        if (emitSuperHelpers)
        {
            innerParameters = superAccessVisitor.VisitNodes(innerParameters);
            asyncBody = substituteSuperAccessesInBody(asyncBody);
        }

        Node result;
        if (!isArrow)
        {
            EmitContext().StartVariableEnvironment();

            // Minor optimization, emit `_super` helper to capture `super` access in an arrow.
            if (emitSuperHelpers)
            {
                if (capturedSuperProperties.Size() > 0)
                {
                    EmitContext().AddInitializationStatement(createSuperAccessVariableStatement());
                }
            }

            if (captureLexicalArguments && lexicalArguments.used)
            {
                EmitContext().AddInitializationStatement(createCaptureArgumentsStatement());
            }

            Node[] statements =
            [
                Factory().NewReturnStatement(
                    Factory().NewAwaiterHelper(
                        hasLexicalThis,
                        argumentsExpression,
                        innerParameters,
                        asyncBody)),
            ];

            var block = Factory().NewBlock(
                EmitContext().EndAndMergeVariableEnvironmentList(Factory().NewNodeList(statements)),
                true);
            block.Loc = node.Body().Loc;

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

            result = block;
        }
        else
        {
            result = Factory().NewAwaiterHelper(
                hasLexicalThis,
                argumentsExpression,
                innerParameters,
                asyncBody);

            if (captureLexicalArguments && lexicalArguments.used)
            {
                var block = EmitContext().ConvertToFunctionBlock(result, true /*multiLine*/);
                if (!AstUtil.IsBlock(result))
                {
                    EmitContext().SetOriginal(block.StatementList().Nodes[0], result);
                }
                result = Factory().UpdateBlock(
                    block.AsBlock(),
                    EmitContext().MergeEnvironmentList(block.StatementList(), [createCaptureArgumentsStatement()]),
                    block.AsBlock().MultiLine);
            }
        }

        enclosingFunctionParameterNames = savedEnclosingFunctionParameterNames;
        if (!isArrow)
        {
            capturedSuperProperties = savedCapturedSuperProperties;
            hasSuperElementAccess = savedHasSuperElementAccess;
            hasSuperPropertyAssignment = savedHasSuperPropertyAssignment;
            superBinding = savedSuperBinding;
            superIndexBinding = savedSuperIndexBinding;
            lexicalArguments = savedLexicalArguments;
        }
        else if (captureLexicalArguments && !lexicalArguments.used)
        {
            // If we created a new binding but it wasn't used, restore the previous state.
            // If it was used, keep the binding alive so sibling arrows can reuse it
            // (the `var` declaration hoists to the enclosing function scope).
            lexicalArguments = savedLexicalArguments;
        }
        else if (captureLexicalArguments)
        {
            // Keep the binding but clear the used flag so siblings don't re-emit the capture statement.
            lexicalArguments.used = false;
        }
        return result;
    }

    internal Node transformAsyncFunctionBodyWorker(Node body)
    {
        if (AstUtil.IsBlock(body))
        {
            return Factory().UpdateBlock(
                body.AsBlock(),
                asyncBodyVisitor.VisitNodes(body.StatementList()),
                body.AsBlock().MultiLine);
        }
        // Convert expression body to block body with return statement
        var visited = asyncBodyVisitor.VisitNode(body);
        var ret = Factory().NewReturnStatement(visited);
        ret.Loc = body.Loc;
        var list = Factory().NewNodeList([ret]);
        list.Loc = body.Loc;
        var block = Factory().NewBlock(list, false /*multiLine*/);
        block.Loc = body.Loc;
        return block;
    }
}

public static partial class EsTransformsUtil
{
    /// <summary>
    /// assignmentTargetContainsSuperProperty checks top-down whether an assignment target
    /// expression contains a super property or element access (super.x or super[x]).
    /// This avoids relying on parent pointers (IsAssignmentTarget) which may not be set
    /// on synthesized AST nodes from prior transforms.
    /// </summary>
    internal static bool assignmentTargetContainsSuperProperty(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                return node.Expression().Kind == Kind.SuperKeyword;
            case Kind.ParenthesizedExpression:
                return assignmentTargetContainsSuperProperty(node.AsParenthesizedExpression().Expression);
            case Kind.ArrayLiteralExpression:
                foreach (var element in node.AsArrayLiteralExpression().Elements.Nodes)
                {
                    if (assignmentTargetContainsSuperProperty(element))
                    {
                        return true;
                    }
                }
                return false;
            case Kind.ObjectLiteralExpression:
                foreach (var prop in node.AsObjectLiteralExpression().Properties.Nodes)
                {
                    switch (prop.Kind)
                    {
                        case Kind.PropertyAssignment:
                            if (assignmentTargetContainsSuperProperty(prop.AsPropertyAssignment().Initializer))
                            {
                                return true;
                            }
                            break;
                        case Kind.ShorthandPropertyAssignment:
                            if (assignmentTargetContainsSuperProperty(prop.AsShorthandPropertyAssignment().Name()))
                            {
                                return true;
                            }
                            break;
                        case Kind.SpreadAssignment:
                            if (assignmentTargetContainsSuperProperty(prop.AsSpreadAssignment().Expression))
                            {
                                return true;
                            }
                            break;
                    }
                }
                break;
            case Kind.SpreadElement:
                return assignmentTargetContainsSuperProperty(node.AsSpreadElement().Expression);
        }
        return false;
    }

    /// <summary>isUpdateExpression checks if a prefix/postfix unary expression is ++ or --.</summary>
    internal static bool isUpdateExpression(Node node)
    {
        if (AstUtil.IsPrefixUnaryExpression(node))
        {
            var op = node.AsPrefixUnaryExpression().Operator;
            return op == Kind.PlusPlusToken || op == Kind.MinusMinusToken;
        }
        if (AstUtil.IsPostfixUnaryExpression(node))
        {
            var op = node.AsPostfixUnaryExpression().Operator;
            return op == Kind.PlusPlusToken || op == Kind.MinusMinusToken;
        }
        return false;
    }
}

internal sealed partial class asyncTransformer
{
    internal Node getOriginalIfFunctionLike(Node node)
    {
        var original = EmitContext().MostOriginal(node);
        if (original != null && AstUtil.IsFunctionLikeDeclaration(original))
        {
            return original;
        }
        return node;
    }
}

public static partial class EsTransformsUtil
{
    /// <summary>isSimpleParameterList checks if every parameter has no initializer and an Identifier name.</summary>
    internal static bool isSimpleParameterList(Node[] @params)
    {
        foreach (var param in @params)
        {
            var p = param.AsParameterDeclaration();
            if (p.Initializer != null || !AstUtil.IsIdentifier(p.Name()))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>isNodeWithPossibleHoistedDeclaration checks if a node could contain hoisted declarations.</summary>
    internal static bool isNodeWithPossibleHoistedDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Block:
            case Kind.VariableStatement:
            case Kind.WithStatement:
            case Kind.IfStatement:
            case Kind.SwitchStatement:
            case Kind.CaseBlock:
            case Kind.CaseClause:
            case Kind.DefaultClause:
            case Kind.LabeledStatement:
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.DoStatement:
            case Kind.WhileStatement:
            case Kind.TryStatement:
            case Kind.CatchClause:
                return true;
        }
        return false;
    }
}
