// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/objectrestspread.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Printing;
using TsSharp.Core;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Transformers.EsTransforms;

internal sealed class objectRestSpreadTransformer : Transformer
{
    internal CompilerOptions compilerOptions;

    internal bool inExportedVariableStatement;
    internal bool expressionResultIsUnused;

    internal HashSet<Node> parametersWithPrecedingObjectRestOrSpread;

    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsESObjectRestOrSpread) == 0 && parametersWithPrecedingObjectRestOrSpread == null)
        {
            return node;
        }
        // Save the expressionResultIsUnused flag set by the parent for this node,
        // then reset to false for children (the default). Specific cases below override as needed.
        var expressionResultIsUnused = this.expressionResultIsUnused;
        this.expressionResultIsUnused = false;
        try
        {
            switch (node.Kind)
            {
                case Kind.SourceFile:
                    return visitSourceFile(node.AsSourceFile());
                case Kind.ObjectLiteralExpression:
                    return visitObjectLiteralExpression(node.AsObjectLiteralExpression());
                case Kind.BinaryExpression:
                    return visitBinaryExpression(node.AsBinaryExpression(), expressionResultIsUnused);
                case Kind.ExpressionStatement:
                    this.expressionResultIsUnused = true;
                    return Visitor().VisitEachChild(node);
                case Kind.ParenthesizedExpression:
                    this.expressionResultIsUnused = expressionResultIsUnused;
                    return Visitor().VisitEachChild(node);
                case Kind.ForOfStatement:
                    return visitForOftatement(node.AsForInOrOfStatement());
                case Kind.VariableStatement:
                    return visitVariableStatement(node.AsVariableStatement());
                case Kind.VariableDeclaration:
                    return visitVariableDeclaration(node.AsVariableDeclaration());
                case Kind.CatchClause:
                    return visitCatchClause(node.AsCatchClause());
                case Kind.Parameter:
                    return visitParameter(node.AsParameterDeclaration());
                case Kind.Constructor:
                    return visitContructorDeclaration(node.AsConstructorDeclaration());
                case Kind.GetAccessor:
                    return visitGetAccessorDeclaration(node.AsGetAccessorDeclaration());
                case Kind.SetAccessor:
                    return visitSetAccessorDeclaration(node.AsSetAccessorDeclaration());
                case Kind.MethodDeclaration:
                    return visitMethodDeclaration(node.AsMethodDeclaration());
                case Kind.FunctionDeclaration:
                    return visitFunctionDeclaration(node.AsFunctionDeclaration());
                case Kind.ArrowFunction:
                    return visitArrowFunction(node.AsArrowFunction());
                case Kind.FunctionExpression:
                    return visitFunctionExpression(node.AsFunctionExpression());
                default:
                    return Visitor().VisitEachChild(node);
            }
        }
        finally
        {
            this.expressionResultIsUnused = expressionResultIsUnused;
        }
    }

    internal Node visitSourceFile(SourceFile node)
    {
        var visited = Visitor().VisitEachChild(node.AsNode());
        EmitContext().AddEmitHelper(visited.AsNode(), EmitContext().ReadEmitHelpers());
        return visited;
    }

    internal Node visitParameter(ParameterDeclaration node)
    {
        if (parametersWithPrecedingObjectRestOrSpread != null)
        {
            if (parametersWithPrecedingObjectRestOrSpread.Contains(node.AsNode()))
            {
                var name = node.Name();
                if (AstUtil.IsBindingPattern(name))
                {
                    name = Factory().NewGeneratedNameForNode(node.AsNode());
                }
                return Factory().UpdateParameterDeclaration(
                    node,
                    null,
                    node.DotDotDotToken,
                    name,
                    null,
                    null,
                    null);
            }
        }
        if ((node.SubtreeFacts() & SubtreeContainsObjectRestOrSpread) != 0)
        {
            // Binding patterns are converted into a generated name and are
            // evaluated inside the function body.
            return Factory().UpdateParameterDeclaration(
                node,
                null,
                node.DotDotDotToken,
                Factory().NewGeneratedNameForNode(node.AsNode()),
                null,
                null,
                Visitor().VisitNode(node.Initializer));
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal HashSet<Node> collectParametersWithPrecedingObjectRestOrSpread(Node node)
    {
        HashSet<Node> result = null;
        foreach (var parameter in node.Parameters())
        {
            if (result != null)
            {
                result.Add(parameter);
            }
            else if ((parameter.SubtreeFacts() & SubtreeContainsObjectRestOrSpread) != 0)
            {
                result = new HashSet<Node>();
            }
        }
        return result;
    }

    // type oldParamScope map[*ast.Node]struct{}

    internal HashSet<Node> enterParameterListContext(Node node)
    {
        var old = parametersWithPrecedingObjectRestOrSpread;
        parametersWithPrecedingObjectRestOrSpread = collectParametersWithPrecedingObjectRestOrSpread(node);
        return old;
    }

    internal void exitParameterListContext(HashSet<Node> scope) => parametersWithPrecedingObjectRestOrSpread = scope;

    internal Node visitContructorDeclaration(ConstructorDeclaration node)
    {
        var old = enterParameterListContext(node.AsNode());
        try
        {
            return Factory().UpdateConstructorDeclaration(
                node,
                node.Modifiers(),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                transformFunctionBody(node.AsNode()));
        }
        finally
        {
            exitParameterListContext(old);
        }
    }

    internal Node visitGetAccessorDeclaration(GetAccessorDeclaration node)
    {
        var old = enterParameterListContext(node.AsNode());
        try
        {
            return Factory().UpdateGetAccessorDeclaration(
                node,
                node.Modifiers(),
                Visitor().VisitNode(node.Name()),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                transformFunctionBody(node.AsNode()));
        }
        finally
        {
            exitParameterListContext(old);
        }
    }

    internal Node visitSetAccessorDeclaration(SetAccessorDeclaration node)
    {
        var old = enterParameterListContext(node.AsNode());
        try
        {
            return Factory().UpdateSetAccessorDeclaration(
                node,
                node.Modifiers(),
                Visitor().VisitNode(node.Name()),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                transformFunctionBody(node.AsNode()));
        }
        finally
        {
            exitParameterListContext(old);
        }
    }

    internal Node visitMethodDeclaration(MethodDeclaration node)
    {
        var old = enterParameterListContext(node.AsNode());
        try
        {
            return Factory().UpdateMethodDeclaration(
                node,
                node.Modifiers(),
                node.AsteriskToken,
                Visitor().VisitNode(node.Name()),
                node.PostfixToken,
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                transformFunctionBody(node.AsNode()));
        }
        finally
        {
            exitParameterListContext(old);
        }
    }

    internal Node visitFunctionDeclaration(FunctionDeclaration node)
    {
        var old = enterParameterListContext(node.AsNode());
        try
        {
            return Factory().UpdateFunctionDeclaration(
                node,
                node.Modifiers(),
                node.AsteriskToken,
                Visitor().VisitNode(node.Name()),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                transformFunctionBody(node.AsNode()));
        }
        finally
        {
            exitParameterListContext(old);
        }
    }

    internal Node visitArrowFunction(ArrowFunction node)
    {
        var old = enterParameterListContext(node.AsNode());
        try
        {
            return Factory().UpdateArrowFunction(
                node,
                node.Modifiers(),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                node.EqualsGreaterThanToken,
                transformFunctionBody(node.AsNode()));
        }
        finally
        {
            exitParameterListContext(old);
        }
    }

    internal Node visitFunctionExpression(FunctionExpression node)
    {
        var old = enterParameterListContext(node.AsNode());
        try
        {
            return Factory().UpdateFunctionExpression(
                node,
                node.Modifiers(),
                node.AsteriskToken,
                Visitor().VisitNode(node.Name()),
                null,
                Visitor().VisitNodes(node.Parameters),
                null,
                null,
                transformFunctionBody(node.AsNode()));
        }
        finally
        {
            exitParameterListContext(old);
        }
    }

    internal Node transformFunctionBody(Node node)
    {
        // EmitContext().VisitFunctionBody is not used here because this transformer needs to inject
        // object rest assignments between visiting the body and merging the variable environment.
        EmitContext().StartVariableEnvironment();
        var body = Visitor().VisitNode(node.Body());
        var extras = EmitContext().EndVariableEnvironment();
        EmitContext().StartVariableEnvironment();
        var newStatements = collectObjectRestAssignments(node);
        extras = EmitContext().EndAndMergeVariableEnvironment(extras);
        if (newStatements.Count == 0 && (extras == null || extras.Length == 0))
        {
            return body;
        }

        if (body == null)
        {
            body = Factory().NewBlock(Factory().NewNodeList([]), true);
        }
        var prefix = new List<Node>();
        var suffix = new List<Node>();
        if (AstUtil.IsBlock(body))
        {
            var custom = false;
            var bodyStatements = body.Statements();
            for (var i = 0; i < bodyStatements.Length; i++)
            {
                var statement = bodyStatements[i];
                if (!custom && AstUtil.IsPrologueDirective(statement))
                {
                    prefix.Add(statement);
                }
                else if ((EmitContext().EmitFlags(statement) & EFCustomPrologue) != 0)
                {
                    custom = true;
                    prefix.Add(statement);
                }
                else
                {
                    suffix.AddRange(bodyStatements.AsSpan().Slice(i));
                    break;
                }
            }
        }
        else
        {
            var ret = Factory().NewReturnStatement(body);
            ret.Loc = body.Loc;
            var list = Factory().NewNodeList([]);
            list.Loc = body.Loc;
            body = Factory().NewBlock(list, true);
            suffix.Add(ret);
        }

        var all = prefix;
        if (extras != null)
        {
            all.AddRange(extras);
        }
        all.AddRange(newStatements);
        all.AddRange(suffix);
        var newStatementList = Factory().NewNodeList(all.ToArray());
        newStatementList.Loc = body.StatementList().Loc;
        return Factory().UpdateBlock(body.AsBlock(), newStatementList, body.AsBlock().MultiLine);
    }

    internal List<Node> collectObjectRestAssignments(Node node)
    {
        var containsPrecedingObjectRestOrSpread = false;
        var results = new List<Node>();
        foreach (var parameter in node.Parameters())
        {
            if (containsPrecedingObjectRestOrSpread)
            {
                if (AstUtil.IsBindingPattern(parameter.Name()))
                {
                    // In cases where a binding pattern is simply '[]' or '{}',
                    // we usually don't want to emit a var declaration; however, in the presence
                    // of an initializer, we must emit that expression to preserve side effects.
                    if (parameter.Name().Elements().Length > 0)
                    {
                        var declarations = TransformersUtil.FlattenDestructuringBinding(
                            this,
                            parameter, Factory().NewGeneratedNameForNode(parameter),
                            FlattenLevel.All, false, false);
                        if (declarations != null)
                        {
                            var declarationList = Factory().NewVariableDeclarationList(Factory().NewNodeList([]), NodeFlags.None);
                            Node[] decls = [declarations];
                            if (declarations.Kind == Kind.SyntaxList)
                            {
                                decls = declarations.AsSyntaxList().Children;
                            }
                            declarationList.AsVariableDeclarationList().Declarations.Nodes = [.. declarationList.AsVariableDeclarationList().Declarations.Nodes, .. decls];
                            var statement = Factory().NewVariableStatement(null, declarationList);
                            EmitContext().AddEmitFlags(statement, EFCustomPrologue);
                            results.Add(statement);
                        }
                    }
                    else if (parameter.Initializer() != null)
                    {
                        var name = Factory().NewGeneratedNameForNode(parameter);
                        var initializer = Visitor().VisitNode(parameter.Initializer());
                        var assignment = Factory().NewAssignmentExpression(name, initializer);
                        var statement = Factory().NewExpressionStatement(assignment);
                        EmitContext().AddEmitFlags(statement, EFCustomPrologue);
                        results.Add(statement);

                    }
                }
                else if (parameter.Initializer() != null)
                {
                    // Converts a parameter initializer into a function body statement, i.e.:
                    //
                    //  function f(x = 1) { }
                    //
                    // becomes
                    //
                    //  function f(x) {
                    //    if (typeof x === "undefined") { x = 1; }
                    //  }
                    var name = parameter.Name().Clone(Factory());
                    name.Loc = parameter.Name().Loc;
                    EmitContext().AddEmitFlags(name, EFNoSourceMap);

                    var initializer = Visitor().VisitNode(parameter.Initializer());
                    EmitContext().AddEmitFlags(initializer, EFNoSourceMap | EFNoComments);

                    var assignment = Factory().NewAssignmentExpression(name, initializer);
                    assignment.Loc = parameter.Loc;
                    EmitContext().AddEmitFlags(assignment, EFNoComments);

                    var block = Factory().NewBlock(Factory().NewNodeList([Factory().NewExpressionStatement(assignment)]), false);
                    block.Loc = parameter.Loc;
                    EmitContext().AddEmitFlags(block, EFSingleLine | EFNoTrailingSourceMap | EFNoTokenSourceMaps | EFNoComments);

                    var typeCheck = Factory().NewTypeCheck(name.Clone(Factory()), "undefined");
                    var statement = Factory().NewIfStatement(typeCheck, block, null);
                    statement.Loc = parameter.Loc;
                    EmitContext().AddEmitFlags(statement, EFNoTokenSourceMaps | EFNoTrailingSourceMap | EFCustomPrologue | EFNoComments | EFStartOnNewLine);
                    results.Add(statement);
                }
            }
            else if ((parameter.SubtreeFacts() & SubtreeContainsObjectRestOrSpread) != 0)
            {
                containsPrecedingObjectRestOrSpread = true;
                var declarations = TransformersUtil.FlattenDestructuringBinding(
                    this,
                    parameter, Factory().NewGeneratedNameForNode(parameter),
                    FlattenLevel.ObjectRest, false, true);
                if (declarations != null)
                {
                    var declarationList = Factory().NewVariableDeclarationList(Factory().NewNodeList([]), NodeFlags.None);
                    Node[] decls = [declarations];
                    if (declarations.Kind == Kind.SyntaxList)
                    {
                        decls = declarations.AsSyntaxList().Children;
                    }
                    declarationList.AsVariableDeclarationList().Declarations.Nodes = [.. declarationList.AsVariableDeclarationList().Declarations.Nodes, .. decls];
                    var statement = Factory().NewVariableStatement(null, declarationList);
                    EmitContext().AddEmitFlags(statement, EFCustomPrologue);
                    results.Add(statement);
                }
            }
        }

        return results;
    }

    internal Node visitCatchClause(CatchClause node)
    {
        if (node.VariableDeclaration != null && AstUtil.IsBindingPattern(node.VariableDeclaration.Name()) && (node.VariableDeclaration.Name().SubtreeFacts() & SubtreeContainsObjectRestOrSpread) != 0)
        {
            var name = Factory().NewGeneratedNameForNode(node.VariableDeclaration.Name());
            var updatedDecl = Factory().UpdateVariableDeclaration(node.VariableDeclaration.AsVariableDeclaration(), node.VariableDeclaration.Name(), null, null, name);
            var visitedBindings = TransformersUtil.FlattenDestructuringBinding(
                this,
                updatedDecl, null,
                FlattenLevel.ObjectRest, false, false);
            var block = Visitor().VisitNode(node.Block);
            if (visitedBindings != null)
            {
                Node[] decls;
                if (visitedBindings.Kind == Kind.SyntaxList)
                {
                    decls = visitedBindings.AsSyntaxList().Children;
                }
                else
                {
                    decls = [visitedBindings];
                }
                var newStatement = Factory().NewVariableStatement(null, Factory().NewVariableDeclarationList(Factory().NewNodeList(decls), NodeFlags.None));
                var statements = new List<Node> { newStatement };
                statements.AddRange(block.Statements());
                var statementList = Factory().NewNodeList(statements.ToArray());
                statementList.Loc = block.StatementList().Loc;

                block = Factory().UpdateBlock(block.AsBlock(), statementList, block.AsBlock().MultiLine);
            }
            return Factory().UpdateCatchClause(
                node,
                Factory().UpdateVariableDeclaration(node.VariableDeclaration.AsVariableDeclaration(), name, null, null, null),
                block);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitVariableStatement(VariableStatement node)
    {
        if (AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export))
        {
            var oldInExportedVariableStatement = inExportedVariableStatement;
            inExportedVariableStatement = true;
            var result = Visitor().VisitEachChild(node.AsNode());
            inExportedVariableStatement = oldInExportedVariableStatement;
            return result;
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitVariableDeclaration(VariableDeclaration node)
    {
        if (inExportedVariableStatement)
        {
            inExportedVariableStatement = false;
            var result = visitVariableDeclarationWorker(node, true);
            inExportedVariableStatement = true;
            return result;
        }
        return visitVariableDeclarationWorker(node, false);
    }

    internal Node visitVariableDeclarationWorker(VariableDeclaration node, bool exported)
    {
        // If we are here it is because the name contains a binding pattern with a rest somewhere in it.
        if (AstUtil.IsBindingPattern(node.Name()) && (node.SubtreeFacts() & SubtreeContainsObjectRestOrSpread) != 0)
        {
            return TransformersUtil.FlattenDestructuringBinding(
                this,
                node.AsNode(), null,
                FlattenLevel.ObjectRest, exported, false);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitForOftatement(ForInOrOfStatement node)
    {
        if ((node.Initializer.SubtreeFacts() & SubtreeContainsObjectRestOrSpread) != 0 || (AstUtil.IsAssignmentPattern(node.Initializer) && AstUtil.ContainsObjectRestOrSpread(node.Initializer)))
        {
            var initializerWithoutParens = AstUtil.SkipParentheses(node.Initializer);
            if (AstUtil.IsVariableDeclarationList(initializerWithoutParens) || AstUtil.IsAssignmentPattern(initializerWithoutParens))
            {
                TextRange bodyLocation = default;
                TextRange statementsLocation = default;
                var temp = Factory().NewTempVariable();
                var res = Visitor().VisitNode(Factory().CreateForOfBindingStatement(initializerWithoutParens, temp));
                var statements = new List<Node>(1);
                if (res != null)
                {
                    statements.Add(res);
                }
                if (AstUtil.IsBlock(node.Statement))
                {
                    foreach (var statement in node.Statement.Statements())
                    {
                        var visited = Visitor().VisitEachChild(statement);
                        if (visited != null)
                        {
                            statements.Add(visited);
                        }
                    }
                    bodyLocation = node.Statement.Loc;
                    statementsLocation = node.Statement.StatementList().Loc;
                }
                else if (node.Statement != null)
                {
                    statements.Add(Visitor().VisitEachChild(node.Statement));
                    bodyLocation = node.Statement.Loc;
                    statementsLocation = node.Statement.Loc;
                }

                var list = Factory().NewVariableDeclarationList(
                    Factory().NewNodeList([Factory().NewVariableDeclaration(temp, null, null, null)]),
                    NodeFlags.Let);
                list.Loc = node.Initializer.Loc;

                var expr = Visitor().VisitEachChild(node.Expression);

                var statementsList = Factory().NewNodeList(statements.ToArray());
                statementsList.Loc = statementsLocation;

                var block = Factory().NewBlock(statementsList, true);
                block.Loc = bodyLocation;

                return Factory().UpdateForInOrOfStatement(
                    node,
                    node.AwaitModifier,
                    list,
                    expr,
                    block);
            }
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitBinaryExpression(BinaryExpression node, bool expressionResultIsUnused)
    {
        if (AstUtil.IsDestructuringAssignment(node.AsNode()) && AstUtil.ContainsObjectRestOrSpread(node.Left))
        {
            return TransformersUtil.FlattenDestructuringAssignment(
                this,
                node.AsNode(), !expressionResultIsUnused,
                FlattenLevel.ObjectRest, null);
        }
        if (node.OperatorToken.Kind == Kind.CommaToken)
        {
            this.expressionResultIsUnused = true;
            var left = Visitor().VisitNode(node.Left);
            this.expressionResultIsUnused = expressionResultIsUnused;
            var right = Visitor().VisitNode(node.Right);
            return Factory().UpdateBinaryExpression(node, null, left, null, node.OperatorToken, right);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitObjectLiteralExpression(ObjectLiteralExpression node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsObjectRestOrSpread) == 0)
        {
            return Visitor().VisitEachChild(node.AsNode());
        }
        // spread elements emit like so:
        // non-spread elements are chunked together into object literals, and then all are passed to __assign:
        //     { a, ...o, b } => __assign(__assign({a}, o), {b});
        // If the first element is a spread element, then the first argument to __assign is {}:
        //     { ...o, a, b, ...o2 } => __assign(__assign(__assign({}, o), {a, b}), o2)
        //
        // We cannot call __assign with more than two elements, since any element could cause side effects. For
        // example:
        //      var k = { a: 1, b: 2 };
        //      var o = { a: 3, ...k, b: k.a++ };
        //      // expected: { a: 1, b: 1 }
        // If we translate the above to `__assign({ a: 3 }, k, { b: k.a++ })`, the `k.a++` will evaluate before
        // `k` is spread and we end up with `{ a: 2, b: 1 }`.
        //
        // This also occurs for spread elements, not just property assignments:
        //      var k = { a: 1, get b() { l = { z: 9 }; return 2; } };
        //      var l = { c: 3 };
        //      var o = { ...k, ...l };
        //      // expected: { a: 1, b: 2, z: 9 }
        // If we translate the above to `__assign({}, k, l)`, the `l` will evaluate before `k` is spread and we
        // end up with `{ a: 1, b: 2, c: 3 }`

        var objects = chunkObjectLiteralElements(node.Properties);
        if (objects.Count > 0 && objects[0].Kind != Kind.ObjectLiteralExpression)
        {
            objects.Insert(0, Factory().NewObjectLiteralExpression(Factory().NewNodeList(null), false));
        }
        var expression = objects[0];
        if (objects.Count > 1)
        {
            for (var i = 0; i < objects.Count; i++)
            {
                var obj = objects[i];
                if (i == 0)
                {
                    continue;
                }
                expression = Factory().NewAssignHelper([expression, obj], compilerOptions.GetEmitScriptTarget());
            }
            return expression;
        }
        return Factory().NewAssignHelper(objects.ToArray(), compilerOptions.GetEmitScriptTarget());
    }

    internal List<Node> chunkObjectLiteralElements(NodeList list)
    {
        if (list == null || list.Nodes.Length == 0)
        {
            return new List<Node>();
        }
        var elements = list.Nodes;
        List<Node> chunkObject = null;
        var objects = new List<Node>(1);
        foreach (var e in elements)
        {
            if (e.Kind == Kind.SpreadAssignment)
            {
                if (chunkObject != null && chunkObject.Count > 0)
                {
                    objects.Add(Factory().NewObjectLiteralExpression(Factory().NewNodeList(chunkObject.ToArray()), false));
                    chunkObject = null;
                }
                var target = e.Expression();
                objects.Add(Visitor().VisitNode(target));
            }
            else
            {
                Node elem;
                if (e.Kind == Kind.PropertyAssignment)
                {
                    elem = Factory().NewPropertyAssignment(null, e.Name(), null, null, Visitor().VisitNode(e.Initializer()));
                }
                else
                {
                    elem = Visitor().VisitNode(e);
                }
                chunkObject ??= new List<Node>();
                chunkObject.Add(elem);
            }
        }
        if (chunkObject != null && chunkObject.Count > 0)
        {
            objects.Add(Factory().NewObjectLiteralExpression(Factory().NewNodeList(chunkObject.ToArray()), false));
        }
        return objects;
    }
}

public static partial class EsTransformsUtil
{
    internal static Transformer newObjectRestSpreadTransformer(TransformOptions opts)
    {
        var tx = new objectRestSpreadTransformer { compilerOptions = opts.CompilerOptions };
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}
