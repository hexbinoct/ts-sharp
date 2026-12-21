// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go embeds `superAccessState` by value into asyncTransformer and forawaitTransformer next to the embedded
// `transformers.Transformer`. In C# it is an abstract class between Transformer and those two transformers, so the
// promoted fields and methods keep their Go names. Its `factory` field is the Transformer's own `factory`: Go's
// `initSuperAccessVisitor` is always passed `tx.Factory()`.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Printing;

namespace TsSharp.Transformers.EsTransforms;

public static partial class EsTransformsUtil
{
    internal static Node convertClassDeclarationToClassExpression(EmitContext emitContext, ClassDeclaration node)
    {
        var updated = emitContext.Factory.NewClassExpression(
            TransformersUtil.ExtractModifiers(emitContext, node.Modifiers(), ~ModifierFlags.ExportDefault),
            node.Name(),
            node.TypeParameters,
            node.HeritageClauses,
            node.Members);
        emitContext.SetOriginal(updated, node.AsNode());
        updated.Loc = node.Loc;
        return updated;
    }

    internal static Node createNotNullCondition(EmitContext emitContext, Node left, Node right, bool invert)
    {
        var token = Kind.ExclamationEqualsEqualsToken;
        var op = Kind.AmpersandAmpersandToken;
        if (invert)
        {
            token = Kind.EqualsEqualsEqualsToken;
            op = Kind.BarBarToken;
        }

        return emitContext.Factory.NewBinaryExpression(
            null,
            emitContext.Factory.NewBinaryExpression(
                null,
                left,
                null,
                emitContext.Factory.NewToken(token),
                emitContext.Factory.NewKeywordExpression(Kind.NullKeyword)),
            null,
            emitContext.Factory.NewToken(op),
            emitContext.Factory.NewBinaryExpression(
                null,
                right,
                null,
                emitContext.Factory.NewToken(token),
                emitContext.Factory.NewVoidZeroExpression()));
    }
}

/// <summary>
/// superAccessState tracks super property/element accesses and super property assignments
/// within async function or async generator bodies. It is embedded by both asyncTransformer
/// and forawaitTransformer to share the tracking logic.
/// </summary>
internal abstract class superAccessState : Transformer
{
    // Keeps track of property names accessed on super (`super.x`) within async functions.
    internal OrderedSet<string> capturedSuperProperties;
    // Whether the async function contains an element access on super (`super[x]`).
    internal bool hasSuperElementAccess;
    internal bool hasSuperPropertyAssignment;

    internal Node superBinding;
    internal Node superIndexBinding;
    internal NodeVisitor superAccessVisitor;

    internal void initSuperAccessVisitor(EmitContext emitContext, NodeFactory factory)
    {
        this.factory = factory;
        superAccessVisitor = emitContext.NewNodeVisitor(visitSuperAccessNode);
    }

    /// <summary>
    /// visitSuperAccessNode walks the async/generator body and replaces super property/element
    /// accesses with _super/_superIndex references. This is necessary because the async body
    /// ends up inside a generator function where `super` is not valid.
    /// </summary>
    internal Node visitSuperAccessNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.CallExpression:
                var call = node.AsCallExpression();
                if (AstUtil.IsSuperProperty(call.Expression))
                {
                    return substituteCallExpressionWithSuperAccess(call, superAccessVisitor);
                }
                return superAccessVisitor.VisitEachChild(node);
            case Kind.PropertyAccessExpression:
                if (node.Expression().Kind == Kind.SuperKeyword)
                {
                    // super.x → _super.x
                    return factory.NewPropertyAccessExpression(
                        superBinding, null, node.Name(), NodeFlags.None);
                }
                return superAccessVisitor.VisitEachChild(node);
            case Kind.ElementAccessExpression:
                if (node.Expression().Kind == Kind.SuperKeyword)
                {
                    // super[x] → _superIndex(x) or _superIndex(x).value
                    return createSuperElementAccessInAsyncMethod(
                        node.AsElementAccessExpression().ArgumentExpression);
                }
                return superAccessVisitor.VisitEachChild(node);
            // Don't recurse into non-arrow function scopes or classes
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.Constructor:
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return node;
            default:
                return superAccessVisitor.VisitEachChild(node);
        }
    }

    internal Node substituteSuperAccessesInBody(Node body) => superAccessVisitor.VisitNode(body);

    /// <summary>substituteCallExpressionWithSuperAccess handles super.x(args) and super[x](args).</summary>
    internal Node substituteCallExpressionWithSuperAccess(CallExpression call, NodeVisitor visitor)
    {
        var expression = call.Expression;
        Node target;

        if (AstUtil.IsPropertyAccessExpression(expression))
        {
            // super.x(args) → _super.x.call(this, args)
            target = factory.NewPropertyAccessExpression(
                superBinding, null,
                expression.AsPropertyAccessExpression().Name(), NodeFlags.None);
        }
        else if (AstUtil.IsElementAccessExpression(expression))
        {
            // super[x](args) → _superIndex(x).call(this, args) or _superIndex(x).value.call(this, args)
            target = createSuperElementAccessInAsyncMethod(
                expression.AsElementAccessExpression().ArgumentExpression);
        }
        else
        {
            return visitor.VisitEachChild(call.AsNode());
        }

        var callTarget = factory.NewPropertyAccessExpression(
            target, null,
            factory.NewIdentifier("call"), NodeFlags.None);

        var allArgs = new List<Node>();
        allArgs.Add(factory.NewThisExpression());
        if (call.Arguments != null)
        {
            var visitedArgs = visitor.VisitNodes(call.Arguments);
            if (visitedArgs != null)
            {
                allArgs.AddRange(visitedArgs.Nodes);
            }
        }

        var result = factory.NewCallExpression(
            callTarget, null, null,
            factory.NewNodeList(allArgs.ToArray()), NodeFlags.None);
        result.Loc = call.Loc;
        return result;
    }

    /// <summary>createSuperElementAccessInAsyncMethod creates _superIndex(x) or _superIndex(x).value.</summary>
    internal Node createSuperElementAccessInAsyncMethod(Node argumentExpression)
    {
        var superIndexCall = factory.NewCallExpression(
            superIndexBinding, null, null,
            factory.NewNodeList([argumentExpression]),
            NodeFlags.None);
        if (hasSuperPropertyAssignment)
        {
            return factory.NewPropertyAccessExpression(
                superIndexCall, null,
                factory.NewIdentifier("value"), NodeFlags.None);
        }
        return superIndexCall;
    }

    /// <summary>
    /// createSuperAccessVariableStatement creates a variable named `_super` with accessor
    /// properties for the given property names.
    ///
    /// Create a variable declaration with a getter/setter (if binding) definition for each name:
    ///
    ///	const _super = Object.create(null, {
    ///	    x: { get: () => super.x },                           // read-only
    ///	    x: { get: () => super.x, set: (v) => super.x = v }, // read-write
    ///	});
    /// </summary>
    internal Node createSuperAccessVariableStatement()
    {
        var f = factory;
        var accessors = new List<Node>();

        foreach (var name in capturedSuperProperties.Values())
        {
            var descriptorProperties = new List<Node>();

            // getter: get: () => super.name
            var getterBody = f.NewPropertyAccessExpression(
                f.NewKeywordExpression(Kind.SuperKeyword), null,
                f.NewIdentifier(name), NodeFlags.None);
            var getterArrow = f.NewArrowFunction(
                null, null,
                f.NewNodeList([]),
                null, null,
                f.NewToken(Kind.EqualsGreaterThanToken),
                getterBody);
            var getter = f.NewPropertyAssignment(null, f.NewIdentifier("get"), null, null, getterArrow);
            descriptorProperties.Add(getter);

            if (hasSuperPropertyAssignment)
            {
                // setter: set: v => super.name = v
                var vParam = f.NewParameterDeclaration(null, null, f.NewIdentifier("v"), null, null, null);
                var superProp = f.NewPropertyAccessExpression(
                    f.NewKeywordExpression(Kind.SuperKeyword), null,
                    f.NewIdentifier(name), NodeFlags.None);
                var assignExpr = f.NewAssignmentExpression(superProp, f.NewIdentifier("v"));
                var setterArrow = f.NewArrowFunction(
                    null, null,
                    f.NewNodeList([vParam]),
                    null, null,
                    f.NewToken(Kind.EqualsGreaterThanToken),
                    assignExpr);
                var setter = f.NewPropertyAssignment(null, f.NewIdentifier("set"), null, null, setterArrow);
                descriptorProperties.Add(setter);
            }

            var descriptor = f.NewObjectLiteralExpression(f.NewNodeList(descriptorProperties.ToArray()), false);
            var accessor = f.NewPropertyAssignment(null, f.NewIdentifier(name), null, null, descriptor);
            accessors.Add(accessor);
        }

        var descriptorsObject = f.NewObjectLiteralExpression(f.NewNodeList(accessors.ToArray()), true);

        var objectCreateCall = f.NewCallExpression(
            f.NewPropertyAccessExpression(
                f.NewIdentifier("Object"), null,
                f.NewIdentifier("create"), NodeFlags.None), null, null,
            f.NewNodeList([
                f.NewKeywordExpression(Kind.NullKeyword),
                descriptorsObject,
            ]),
            NodeFlags.None);

        var decl = f.NewVariableDeclaration(superBinding, null, null, objectCreateCall);
        var declList = f.NewVariableDeclarationList(f.NewNodeList([decl]), NodeFlags.Const);
        return f.NewVariableStatement(null, declList);
    }

    /// <summary>
    /// trackSuperAccess records super property/element accesses and super property assignments
    /// for the enclosing async method body. Called from both the main visitor and auxiliary
    /// visitors to ensure super accesses are tracked regardless of whether the node has
    /// transform flags.
    /// </summary>
    internal void trackSuperAccess(Node node)
    {
        if (capturedSuperProperties == null)
        {
            return;
        }
        switch (node.Kind)
        {
            case Kind.PropertyAccessExpression:
                if (node.Expression().Kind == Kind.SuperKeyword)
                {
                    capturedSuperProperties.Add(node.Name().Text());
                }
                break;
            case Kind.ElementAccessExpression:
                if (node.Expression().Kind == Kind.SuperKeyword)
                {
                    hasSuperElementAccess = true;
                }
                break;
            case Kind.BinaryExpression:
                if (AstUtil.IsAssignmentOperator(node.AsBinaryExpression().OperatorToken.Kind) && EsTransformsUtil.assignmentTargetContainsSuperProperty(node.AsBinaryExpression().Left))
                {
                    hasSuperPropertyAssignment = true;
                }
                break;
            case Kind.PrefixUnaryExpression:
                if (EsTransformsUtil.isUpdateExpression(node) && EsTransformsUtil.assignmentTargetContainsSuperProperty(node.AsPrefixUnaryExpression().Operand))
                {
                    hasSuperPropertyAssignment = true;
                }
                break;
            case Kind.PostfixUnaryExpression:
                if (EsTransformsUtil.isUpdateExpression(node) && EsTransformsUtil.assignmentTargetContainsSuperProperty(node.AsPostfixUnaryExpression().Operand))
                {
                    hasSuperPropertyAssignment = true;
                }
                break;
        }
    }
}

public static partial class EsTransformsUtil
{
    /// <summary>createAccessorPropertyBackingField creates a private backing field for an `accessor` PropertyDeclaration.</summary>
    internal static Node createAccessorPropertyBackingField(NodeFactory f, PropertyDeclaration node, ModifierList modifiers, Node initializer) =>
        f.UpdatePropertyDeclaration(
            node,
            modifiers,
            f.NewGeneratedPrivateNameForNodeEx(node.Name(), new AutoGenerateOptions { Suffix = "_accessor_storage" }),
            null, /*postfixToken*/
            null, /*typeNode*/
            initializer);
}
