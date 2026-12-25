// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/using.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Transformers.EsTransforms.EsTransformsUtil;
using Debug = TsSharp.Core.Debug;

namespace TsSharp.Transformers.EsTransforms;

internal sealed partial class usingDeclarationTransformer : Transformer
{
    internal Dictionary<string, Node> exportBindings;
    internal List<string> exportBindingNames;
    internal List<Node> exportVars;
    internal Node defaultExportBinding;
    internal Node exportEqualsBinding;
}

public static partial class EsTransformsUtil
{
    internal static Transformer newUsingDeclarationTransformer(TransformOptions opts)
    {
        var tx = new usingDeclarationTransformer();
        return tx.NewTransformer(tx.visit, opts.Context);
    }
}

internal enum usingKind : uint
{
    usingKindNone = 0,
    usingKindSync = 1,
    usingKindAsync = 2,
}

internal sealed partial class usingDeclarationTransformer
{
    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsUsing) == 0)
        {
            return node;
        }

        switch (node.Kind)
        {
            case Kind.SourceFile:
                node = visitSourceFile(node.AsSourceFile());
                break;
            case Kind.Block:
                node = visitBlock(node.AsBlock());
                break;
            case Kind.ForStatement:
                node = visitForStatement(node.AsForStatement());
                break;
            case Kind.ForOfStatement:
                node = visitForOfStatement(node.AsForInOrOfStatement());
                break;
            default:
                node = Visitor().VisitEachChild(node);
                break;
        }
        return node;
    }

    internal Node visitSourceFile(SourceFile node)
    {
        if (node.IsDeclarationFile)
        {
            return node.AsNode();
        }

        Node visited;
        var usingKind = getUsingKindOfStatements(node.Statements.Nodes);
        if (usingKind != usingKind.usingKindNone)
        {
            // Imports and exports must stay at the top level. This means we must hoist all imports, exports, and
            // top-level function declarations and bindings out of the `try` statements we generate. For example:
            //
            // given:
            //
            //  import { w } from "mod";
            //  const x = expr1;
            //  using y = expr2;
            //  const z = expr3;
            //  export function f() {
            //    console.log(z);
            //  }
            //
            // produces:
            //
            //  import { x } from "mod";        // <-- preserved
            //  const x = expr1;                // <-- preserved
            //  var y, z;                       // <-- hoisted
            //  export function f() {           // <-- hoisted
            //    console.log(z);
            //  }
            //  const env_1 = { stack: [], error: void 0, hasError: false };
            //  try {
            //    y = __addDisposableResource(env_1, expr2, false);
            //    z = expr3;
            //  }
            //  catch (e_1) {
            //    env_1.error = e_1;
            //    env_1.hasError = true;
            //  }
            //  finally {
            //    __disposeResource(env_1);
            //  }
            //
            // In this transformation, we hoist `y`, `z`, and `f` to a new outer statement list while moving all other
            // statements in the source file into the `try` block, which is the same approach we use for System module
            // emit. Unlike System module emit, we attempt to preserve all statements prior to the first top-level
            // `using` to isolate the complexity of the transformed output to only where it is necessary.
            EmitContext().StartVariableEnvironment();

            exportBindings = new Dictionary<string, Node>();
            exportVars = null;

            var (prologue, rest) = Factory().SplitStandardPrologue(node.Statements.Nodes);
            var topLevelStatements = new List<Node>();
            topLevelStatements.AddRange(Visitor().VisitSlice(prologue).result);

            // Collect and transform any leading statements up to the first `using` or `await using`. This preserves
            // the original statement order much as is possible.

            var pos = 0;
            while (pos < rest.Length)
            {
                var statement = rest[pos];
                if (getUsingKind(statement) != usingKind.usingKindNone)
                {
                    if (pos > 0)
                    {
                        topLevelStatements.AddRange(Visitor().VisitSlice(rest[..pos]).result);
                    }
                    break;
                }
                pos++;
            }

            if (pos >= rest.Length)
            {
                throw new InvalidOperationException("Should have encountered at least one 'using' statement.");
            }

            // transform the rest of the body
            var envBinding = createEnvBinding();
            var bodyStatements = transformUsingDeclarations(rest[pos..], envBinding, topLevelStatements);

            // add `export {}` declarations for any hoisted bindings.
            if (exportBindings.Count > 0)
            {
                var exportSpecifiers = new List<Node>(exportBindingNames?.Count ?? 0);
                if (exportBindingNames != null)
                {
                    foreach (var name in exportBindingNames)
                    {
                        exportBindings.TryGetValue(name, out var specifier);
                        Debug.Assert(specifier != null, "Missing export binding for hoisted export name");
                        exportSpecifiers.Add(specifier);
                    }
                }
                topLevelStatements.Add(
                    Factory().NewExportDeclaration(
                        null, /*modifiers*/
                        false, /*isTypeOnly*/
                        Factory().NewNamedExports(
                            Factory().NewNodeList(
                                exportSpecifiers.ToArray())),
                        null, /*moduleSpecifier*/
                        null /*attributes*/));
            }

            var endedEnvironment = EmitContext().EndVariableEnvironment();
            if (endedEnvironment != null)
            {
                topLevelStatements.AddRange(endedEnvironment);
            }
            if (exportVars != null && exportVars.Count > 0)
            {
                topLevelStatements.Add(Factory().NewVariableStatement(
                    Factory().NewModifierList([
                        Factory().NewModifier(Kind.ExportKeyword),
                    ]),
                    Factory().NewVariableDeclarationList(
                        Factory().NewNodeList(exportVars.ToArray()),
                        NodeFlags.Let)));
            }
            topLevelStatements.AddRange(createDownlevelUsingStatements(bodyStatements, envBinding, usingKind == usingKind.usingKindAsync));

            if (exportEqualsBinding != null)
            {
                topLevelStatements.Add(Factory().NewExportAssignment(
                    null, /*modifiers*/
                    true, /*isExportEquals*/
                    null, /*typeNode*/
                    exportEqualsBinding));
            }

            visited = Factory().UpdateSourceFile(node, Factory().NewNodeList(topLevelStatements.ToArray()), node.EndOfFileToken);
        }
        else
        {
            visited = Visitor().VisitEachChild(node.AsNode());
        }
        EmitContext().AddEmitHelper(visited, EmitContext().ReadEmitHelpers());
        exportVars = null;
        exportBindings = null;
        exportBindingNames = null;
        defaultExportBinding = null;
        exportEqualsBinding = null;
        return visited;
    }

    internal Node visitBlock(Block node)
    {
        var usingKind = getUsingKindOfStatements(node.Statements.Nodes);
        if (usingKind != usingKind.usingKindNone)
        {
            var (prologue, rest) = Factory().SplitStandardPrologue(node.Statements.Nodes);
            var envBinding = createEnvBinding();
            var statements = new List<Node>(prologue.Length + 2);
            statements.AddRange(Visitor().VisitSlice(prologue).result);
            statements.AddRange(createDownlevelUsingStatements(
                transformUsingDeclarations(rest, envBinding, null /*topLevelStatements*/),
                envBinding,
                usingKind == usingKind.usingKindAsync));
            var statementList = Factory().NewNodeList(statements.ToArray());
            statementList.Loc = node.Statements.Loc;
            return Factory().UpdateBlock(node, statementList, node.MultiLine);
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitForStatement(ForStatement node)
    {
        if (node.Initializer != null && isUsingVariableDeclarationList(node.Initializer))
        {
            // given:
            //
            //  for (using x = expr; cond; incr) { ... }
            //
            // produces a shallow transformation to:
            //
            //  {
            //    using x = expr;
            //    for (; cond; incr) { ... }
            //  }
            //
            // before handing the shallow transformation back to the visitor for an in-depth transformation.
            return Visitor().VisitNode(
                Factory().NewBlock(Factory().NewNodeList([
                    Factory().NewVariableStatement(null /*modifiers*/, node.Initializer),
                    Factory().UpdateForStatement(
                        node,
                        null, /*initializer*/
                        node.Condition,
                        node.Incrementor,
                        node.Statement),
                ]), false /*multiLine*/));
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node visitForOfStatement(ForInOrOfStatement node)
    {
        if (isUsingVariableDeclarationList(node.Initializer))
        {
            // given:
            //
            //  for (using x of y) { ... }
            //
            // produces a shallow transformation to:
            //
            //  for (const x_1 of y) {
            //    using x = x;
            //    ...
            //  }
            //
            // before handing the shallow transformation back to the visitor for an in-depth transformation.
            var forInitializer = node.Initializer.AsVariableDeclarationList();
            var forDecl = CoreUtil.FirstOrNil(forInitializer.Declarations.Nodes);
            if (forDecl == null)
            {
                forDecl = Factory().NewVariableDeclaration(Factory().NewTempVariable(), null, null, null);
            }

            var isAwaitUsing = getUsingKindOfVariableDeclarationList(forInitializer) == usingKind.usingKindAsync;
            var temp = Factory().NewGeneratedNameForNode(forDecl.Name());
            var usingVar = Factory().UpdateVariableDeclaration(forDecl.AsVariableDeclaration(), forDecl.Name(), null /*exclamationToken*/, null /*type*/, temp);
            var usingVarList = Factory().NewVariableDeclarationList(
                Factory().NewNodeList([usingVar]),
                isAwaitUsing ? NodeFlags.AwaitUsing : NodeFlags.Using);
            var usingVarStatement = Factory().NewVariableStatement(null /*modifiers*/, usingVarList);
            Node statement;
            if (AstUtil.IsBlock(node.Statement))
            {
                var statements = new List<Node>(node.Statement.Statements().Length + 1);
                statements.Add(usingVarStatement);
                statements.AddRange(node.Statement.Statements());
                statement = Factory().UpdateBlock(
                    node.Statement.AsBlock(),
                    Factory().NewNodeList(statements.ToArray()),
                    node.Statement.AsBlock().MultiLine);
            }
            else
            {
                statement = Factory().NewBlock(
                    Factory().NewNodeList([
                        usingVarStatement,
                        node.Statement,
                    ]),
                    true /*multiLine*/);
            }
            return Visitor().VisitNode(
                Factory().UpdateForInOrOfStatement(
                    node,
                    node.AwaitModifier,
                    Factory().NewVariableDeclarationList(
                        Factory().NewNodeList([
                            Factory().NewVariableDeclaration(temp, null /*exclamationToken*/, null /*type*/, null),
                        ]),
                        NodeFlags.Const),
                    node.Expression,
                    statement));
        }
        return Visitor().VisitEachChild(node.AsNode());
    }

    internal Node[] transformUsingDeclarations(NodeSlice statementsIn, Node envBinding, List<Node> topLevelStatements)
    {
        var statements = new List<Node>();

        Node hoist(Node node)
        {
            if (topLevelStatements == null)
            {
                return node;
            }

            switch (node.Kind)
            {
                case Kind.ImportDeclaration:
                case Kind.ImportEqualsDeclaration:
                case Kind.ExportDeclaration:
                case Kind.FunctionDeclaration:
                    hoistImportOrExportOrHoistedDeclaration(node, topLevelStatements);
                    return null;
                case Kind.ExportAssignment:
                    return hoistExportAssignment(node.AsExportAssignment());
                case Kind.ClassDeclaration:
                    return hoistClassDeclaration(node.AsClassDeclaration());
                case Kind.VariableStatement:
                    return hoistVariableStatement(node.AsVariableStatement());
            }

            return node;
        }

        void hoistOrAppendNode(Node node)
        {
            node = hoist(node);
            if (node != null)
            {
                statements.Add(node);
            }
        }

        foreach (var statement in statementsIn)
        {
            var usingKind = getUsingKind(statement);
            if (usingKind != usingKind.usingKindNone)
            {
                var varStatement = statement.AsVariableStatement();
                var declarationList = varStatement.DeclarationList;
                List<Node> declarations = null;
                foreach (var declaration0 in declarationList.AsVariableDeclarationList().Declarations.Nodes)
                {
                    var declaration = declaration0;
                    if (!AstUtil.IsIdentifier(declaration.Name()))
                    {
                        // Since binding patterns are a grammar error, we reset `declarations` so we don't process this as a `using`.
                        declarations = null;
                        break;
                    }

                    // perform a shallow transform for any named evaluation
                    if (isNamedEvaluation(EmitContext(), declaration))
                    {
                        declaration = transformNamedEvaluation(EmitContext(), declaration, false /*ignoreEmptyStringLiteral*/, "" /*assignedName*/);
                    }

                    var initializer = Visitor().VisitNode(declaration.Initializer());
                    if (initializer == null)
                    {
                        initializer = Factory().NewVoidZeroExpression();
                    }
                    declarations ??= new List<Node>();
                    declarations.Add(Factory().UpdateVariableDeclaration(
                        declaration.AsVariableDeclaration(),
                        declaration.Name(),
                        null, /*exclamationToken*/
                        null, /*type*/
                        Factory().NewAddDisposableResourceHelper(
                            envBinding,
                            initializer,
                            usingKind == usingKind.usingKindAsync)));
                }

                // Only replace the statement if it was valid.
                if (declarations != null && declarations.Count > 0)
                {
                    var varList = Factory().NewVariableDeclarationList(Factory().NewNodeList(declarations.ToArray()), NodeFlags.Const);
                    EmitContext().SetOriginal(varList, declarationList);
                    varList.Loc = declarationList.Loc;
                    hoistOrAppendNode(Factory().UpdateVariableStatement(varStatement, null /*modifiers*/, varList));
                    continue;
                }
            }

            var result = visit(statement);
            if (result != null)
            {
                if (result.Kind == Kind.SyntaxList)
                {
                    foreach (var node in result.AsSyntaxList().Children)
                    {
                        hoistOrAppendNode(node);
                    }
                }
                else
                {
                    hoistOrAppendNode(result);
                }
            }
        }
        return statements.ToArray();
    }

    internal void hoistImportOrExportOrHoistedDeclaration(Node node, List<Node> topLevelStatements)
    {
        // NOTE: `node` has already been visited
        topLevelStatements.Add(node);
    }

    internal Node hoistExportAssignment(ExportAssignment node)
    {
        if (node.IsExportEquals)
        {
            return hoistExportEquals(node);
        }
        else
        {
            return hoistExportDefault(node);
        }
    }

    internal Node hoistExportDefault(ExportAssignment node)
    {
        // NOTE: `node` has already been visited
        if (defaultExportBinding != null)
        {
            // invalid case of multiple `export default` declarations. Don't assert here, just pass it through
            return node.AsNode();
        }

        // given:
        //
        //   export default expr;
        //
        // produces:
        //
        //   // top level
        //   var default_1;
        //   export { default_1 as default };
        //
        //   // body
        //   default_1 = expr;

        defaultExportBinding = Factory().NewUniqueNameEx("_default", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.ReservedInNestedScopes | GeneratedIdentifierFlags.FileLevel | GeneratedIdentifierFlags.Optimistic });
        hoistBindingIdentifier(defaultExportBinding /*isExport*/, true, Factory().NewIdentifier("default"), node.AsNode());

        // give a class or function expression an assigned name, if needed.
        var expression = node.Expression;
        var innerExpression = AstUtil.SkipOuterExpressions(expression, OuterExpressionKinds.OEKAll);
        if (isNamedEvaluation(EmitContext(), innerExpression))
        {
            innerExpression = transformNamedEvaluation(EmitContext(), innerExpression /*ignoreEmptyStringLiteral*/, false, "default");
            expression = Factory().RestoreOuterExpressions(expression, innerExpression, OuterExpressionKinds.OEKAll);
        }

        var assignment = Factory().NewAssignmentExpression(defaultExportBinding, expression);
        return Factory().NewExpressionStatement(assignment);
    }

    internal Node hoistExportEquals(ExportAssignment node)
    {
        // NOTE: `node` has already been visited
        if (exportEqualsBinding != null)
        {
            // invalid case of multiple `export default` declarations. Don't assert here, just pass it through
            return node.AsNode();
        }

        // given:
        //
        //   export = expr;
        //
        // produces:
        //
        //   // top level
        //   var default_1;
        //
        //   try {
        //       // body
        //       default_1 = expr;
        //   } ...
        //
        //   // top level suffix
        //   export = default_1;

        exportEqualsBinding = Factory().NewUniqueNameEx("_default", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.ReservedInNestedScopes | GeneratedIdentifierFlags.FileLevel | GeneratedIdentifierFlags.Optimistic });
        EmitContext().AddVariableDeclaration(exportEqualsBinding);

        // give a class or function expression an assigned name, if needed.
        var assignment = Factory().NewAssignmentExpression(exportEqualsBinding, node.Expression);
        return Factory().NewExpressionStatement(assignment);
    }

    internal Node hoistClassDeclaration(ClassDeclaration node)
    {
        // NOTE: `node` has already been visited
        if (node.Name() == null && defaultExportBinding != null)
        {
            // invalid case of multiple `export default` declarations. Don't assert here, just pass it through
            return node.AsNode();
        }

        var isExported = AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export);
        var isDefault = AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Default);

        // When hoisting a class declaration at the top level of a file containing a top-level `using` statement, we
        // must first convert it to a class expression so that we can hoist the binding outside of the `try`.
        var expression = convertClassDeclarationToClassExpression(EmitContext(), node);
        if (node.Name() != null)
        {
            // given:
            //
            //  using x = expr;
            //  class C {}
            //
            // produces:
            //
            //  var x, C;
            //  const env_1 = { ... };
            //  try {
            //    x = __addDisposableResource(env_1, expr, false);
            //    C = class {};
            //  }
            //  catch (e_1) {
            //    env_1.error = e_1;
            //    env_1.hasError = true;
            //  }
            //  finally {
            //    __disposeResources(env_1);
            //  }
            //
            // If the class is exported, we also produce an `export { C };`
            hoistBindingIdentifier(Factory().GetLocalName(node.AsNode()), isExported && !isDefault, null /*exportAlias*/, node.AsNode());
            expression = Factory().NewAssignmentExpression(Factory().GetDeclarationName(node.AsNode()), expression);
            EmitContext().SetOriginal(expression, node.AsNode());
            EmitContext().SetSourceMapRange(expression, node.Loc);
            EmitContext().SetCommentRange(expression, node.Loc);
            if (isNamedEvaluation(EmitContext(), expression))
            {
                expression = transformNamedEvaluation(EmitContext(), expression, false /*ignoreEmptyStringLiteral*/, "" /*assignedName*/);
            }
        }

        if (isDefault && defaultExportBinding == null)
        {
            // In the case of a default export, we create a temporary variable that we export as the default and then
            // assign to that variable.
            //
            // given:
            //
            //  using x = expr;
            //  export default class C {}
            //
            // produces:
            //
            //  export { default_1 as default };
            //  var x, C, default_1;
            //  const env_1 = { ... };
            //  try {
            //    x = __addDisposableResource(env_1, expr, false);
            //    default_1 = C = class {};
            //  }
            //  catch (e_1) {
            //    env_1.error = e_1;
            //    env_1.hasError = true;
            //  }
            //  finally {
            //    __disposeResources(env_1);
            //  }
            //
            // Though we will never reassign `default_1`, this most closely matches the specified runtime semantics.
            defaultExportBinding = Factory().NewUniqueNameEx("_default", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.ReservedInNestedScopes | GeneratedIdentifierFlags.FileLevel | GeneratedIdentifierFlags.Optimistic });
            hoistBindingIdentifier(defaultExportBinding /*isExport*/, true, Factory().NewIdentifier("default"), node.AsNode());
            expression = Factory().NewAssignmentExpression(defaultExportBinding, expression);
            EmitContext().SetOriginal(expression, node.AsNode());
            if (isNamedEvaluation(EmitContext(), expression))
            {
                expression = transformNamedEvaluation(EmitContext(), expression /*ignoreEmptyStringLiteral*/, false, "default");
            }
        }

        return Factory().NewExpressionStatement(expression);
    }

    internal Node hoistVariableStatement(VariableStatement node)
    {
        // NOTE: `node` has already been visited
        var expressions = new List<Node>();
        var isExported = AstUtil.HasSyntacticModifier(node.AsNode(), ModifierFlags.Export);
        foreach (var variable in node.DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
        {
            hoistBindingElement(variable, isExported, variable);
            if (variable.Initializer() != null)
            {
                expressions.Add(hoistInitializedVariable(variable.AsVariableDeclaration()));
            }
        }
        if (expressions.Count > 0)
        {
            var statement = Factory().NewExpressionStatement(Factory().InlineExpressions(expressions.ToArray()));
            EmitContext().SetOriginal(statement, node.AsNode());
            EmitContext().SetCommentRange(statement, node.Loc);
            EmitContext().SetSourceMapRange(statement, node.Loc);
            return statement;
        }
        return null;
    }

    internal Node hoistInitializedVariable(VariableDeclaration node)
    {
        // NOTE: `node` has already been visited
        if (node.Initializer == null)
        {
            throw new InvalidOperationException("Expected initializer");
        }
        Node target;
        if (AstUtil.IsIdentifier(node.Name()))
        {
            target = node.Name().Clone(Factory());
            EmitContext().SetEmitFlags(target, EmitContext().EmitFlags(target) & ~(EFLocalName | EFExportName));
        }
        else
        {
            target = TransformersUtil.ConvertBindingPatternToAssignmentPattern(EmitContext(), node.Name().AsBindingPattern());
        }

        var assignment = Factory().NewAssignmentExpression(target, node.Initializer);
        EmitContext().SetOriginal(assignment, node.AsNode());
        EmitContext().SetCommentRange(assignment, node.Loc);
        EmitContext().SetSourceMapRange(assignment, node.Loc);
        return assignment;
    }

    internal void hoistBindingElement(Node node /*VariableDeclaration|BindingElement*/, bool isExportedDeclaration, Node original)
    {
        // NOTE: `node` has already been visited
        if (AstUtil.IsBindingPattern(node.Name()))
        {
            foreach (var element in node.Name().Elements())
            {
                if (element.Name() != null)
                {
                    hoistBindingElement(element, isExportedDeclaration, original);
                }
            }
        }
        else
        {
            hoistBindingIdentifier(node.Name(), isExportedDeclaration, null /*exportAlias*/, original);
        }
    }

    internal void hoistBindingIdentifier(Node node, bool isExport, Node exportAlias, Node original)
    {
        // NOTE: `node` has already been visited
        var name = node;
        if (!TransformersUtil.IsGeneratedIdentifier(EmitContext(), node))
        {
            name = name.Clone(Factory());
        }
        if (isExport)
        {
            if (exportAlias == null && !TransformersUtil.IsLocalName(EmitContext(), name))
            {
                var varDecl = Factory().NewVariableDeclaration(name, null /*exclamationToken*/, null /*type*/, null /*initializer*/);
                if (original != null)
                {
                    EmitContext().SetOriginal(varDecl, original);
                }
                exportVars ??= new List<Node>();
                exportVars.Add(varDecl);
                return;
            }

            Node localName = null;
            Node exportName;
            if (exportAlias != null)
            {
                localName = name;
                exportName = exportAlias;
            }
            else
            {
                exportName = name;
            }
            var specifier = Factory().NewExportSpecifier(/*isTypeOnly*/ false, localName, exportName);
            if (original != null)
            {
                EmitContext().SetOriginal(specifier, original);
            }
            if (exportBindings == null)
            {
                exportBindings = new Dictionary<string, Node>();
            }
            if (!exportBindings.ContainsKey(name.Text()))
            {
                exportBindingNames ??= new List<string>();
                exportBindingNames.Add(name.Text());
            }
            exportBindings[name.Text()] = specifier;
        }
        EmitContext().AddVariableDeclaration(name);
    }

    internal Node createEnvBinding() => Factory().NewUniqueName("env");

    internal Node[] createDownlevelUsingStatements(NodeSlice bodyStatements, Node envBinding, bool async)
    {
        var statements = new List<Node>(2);

        // produces:
        //
        //  const env_1 = { stack: [], error: void 0, hasError: false };
        //
        var envObject = Factory().NewObjectLiteralExpression(Factory().NewNodeList([
            Factory().NewPropertyAssignment(null /*modifiers*/, Factory().NewIdentifier("stack"), null /*postfixToken*/, null /*typeNode*/, Factory().NewArrayLiteralExpression(null, false /*multiLine*/)),
            Factory().NewPropertyAssignment(null /*modifiers*/, Factory().NewIdentifier("error"), null /*postfixToken*/, null /*typeNode*/, Factory().NewVoidZeroExpression()),
            Factory().NewPropertyAssignment(null /*modifiers*/, Factory().NewIdentifier("hasError"), null /*postfixToken*/, null /*typeNode*/, Factory().NewFalseExpression()),
        ]), false /*multiLine*/);
        var envVar = Factory().NewVariableDeclaration(envBinding, null /*exclamationToken*/, null /*typeNode*/, envObject);
        var envVarList = Factory().NewVariableDeclarationList(Factory().NewNodeList([envVar]), NodeFlags.Const);
        var envVarStatement = Factory().NewVariableStatement(null /*modifiers*/, envVarList);
        statements.Add(envVarStatement);

        // when `async` is `false`, produces:
        //
        //  try {
        //    <bodyStatements>
        //  }
        //  catch (e_1) {
        //      env_1.error = e_1;
        //      env_1.hasError = true;
        //  }
        //  finally {
        //    __disposeResources(env_1);
        //  }

        // when `async` is `true`, produces:
        //
        //  try {
        //    <bodyStatements>
        //  }
        //  catch (e_1) {
        //      env_1.error = e_1;
        //      env_1.hasError = true;
        //  }
        //  finally {
        //    const result_1 = __disposeResources(env_1);
        //    if (result_1) {
        //      await result_1;
        //    }
        //  }

        // Unfortunately, it is necessary to use two properties to indicate an error because `throw undefined` is legal
        // JavaScript.
        var tryBlock = Factory().NewBlock(Factory().NewNodeList(bodyStatements), true /*multiLine*/);
        var bodyCatchBinding = Factory().NewUniqueName("e");
        var catchClause = Factory().NewCatchClause(
            Factory().NewVariableDeclaration(
                bodyCatchBinding,
                null, /*exclamationToken*/
                null, /*type*/
                null /*initializer*/),
            Factory().NewBlock(Factory().NewNodeList([
                Factory().NewExpressionStatement(
                    Factory().NewAssignmentExpression(
                        Factory().NewPropertyAccessExpression(envBinding, null, Factory().NewIdentifier("error"), NodeFlags.None),
                        bodyCatchBinding)),
                Factory().NewExpressionStatement(
                    Factory().NewAssignmentExpression(
                        Factory().NewPropertyAccessExpression(envBinding, null, Factory().NewIdentifier("hasError"), NodeFlags.None),
                        Factory().NewTrueExpression())),
            ]), true /*multiLine*/));

        Node finallyBlock;
        if (async)
        {
            var result = Factory().NewUniqueName("result");
            finallyBlock = Factory().NewBlock(Factory().NewNodeList([
                Factory().NewVariableStatement(
                    null, /*modifiers*/
                    Factory().NewVariableDeclarationList(Factory().NewNodeList([
                        Factory().NewVariableDeclaration(
                            result,
                            null, /*exclamationToken*/
                            null, /*type*/
                            Factory().NewDisposeResourcesHelper(envBinding)),
                    ]), NodeFlags.Const)),
                Factory().NewIfStatement(result, Factory().NewExpressionStatement(Factory().NewAwaitExpression(result)), null /*elseStatement*/),
            ]), true /*multiLine*/);
        }
        else
        {
            finallyBlock = Factory().NewBlock(Factory().NewNodeList([
                Factory().NewExpressionStatement(
                    Factory().NewDisposeResourcesHelper(envBinding)),
            ]), true /*multiLine*/);
        }

        var tryStatement = Factory().NewTryStatement(tryBlock, catchClause, finallyBlock);
        statements.Add(tryStatement);
        return statements.ToArray();
    }
}

public static partial class EsTransformsUtil
{
    internal static bool isUsingVariableDeclarationList(Node node) =>
        AstUtil.IsVariableDeclarationList(node) && getUsingKindOfVariableDeclarationList(node.AsVariableDeclarationList()) != usingKind.usingKindNone;

    internal static usingKind getUsingKindOfVariableDeclarationList(VariableDeclarationList node)
    {
        switch (node.Flags & NodeFlags.BlockScoped)
        {
            case NodeFlags.AwaitUsing:
                return usingKind.usingKindAsync;
            case NodeFlags.Using:
                return usingKind.usingKindSync;
            default:
                return usingKind.usingKindNone;
        }
    }

    internal static usingKind getUsingKindOfVariableStatement(VariableStatement node) =>
        getUsingKindOfVariableDeclarationList(node.DeclarationList.AsVariableDeclarationList());

    internal static usingKind getUsingKind(Node statement)
    {
        if (AstUtil.IsVariableStatement(statement))
        {
            return getUsingKindOfVariableStatement(statement.AsVariableStatement());
        }
        return usingKind.usingKindNone;
    }

    internal static usingKind getUsingKindOfStatements(NodeSlice statements)
    {
        var result = usingKind.usingKindNone;
        foreach (var statement in statements)
        {
            var usingKind = getUsingKind(statement);
            if (usingKind == usingKind.usingKindAsync)
            {
                return usingKind.usingKindAsync;
            }
            if (usingKind > result)
            {
                result = usingKind;
            }
        }
        return result;
    }
}
