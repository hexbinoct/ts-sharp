// Ported from TypeScript v7.1.2: tsc/internal/pseudochecker/lookup.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using static TsSharp.PseudoChecking.PseudoCheckerUtil;

namespace TsSharp.PseudoChecking;

public sealed partial class PseudoChecker
{
    public PseudoType GetReturnTypeOfSignature(Node signatureNode)
    {
        switch (signatureNode.Kind)
        {
            case Kind.GetAccessor:
                return GetTypeOfAccessor(signatureNode);
            case Kind.MethodDeclaration:
            case Kind.FunctionDeclaration:
            case Kind.Constructor:
            case Kind.MethodSignature:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.SetAccessor:
            case Kind.IndexSignature:
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.JSDocSignature:
                return createReturnFromSignature(signatureNode);
            default:
                Debug.FailBadSyntaxKind(signatureNode, "Node needs to be an inferrable node");
                return null;
        }
    }

    public PseudoType GetTypeOfAccessor(Node accessor) => typeFromAccessor(accessor);

    public PseudoType GetTypeOfExpression(Node node) => typeFromExpression(node);

    public PseudoType GetTypeOfDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Parameter:
                return typeFromParameter(node.AsParameterDeclaration());
            case Kind.VariableDeclaration:
                return typeFromVariable(node.AsVariableDeclaration());
            case Kind.PropertySignature:
            case Kind.PropertyDeclaration:
            case Kind.JSDocPropertyTag:
                return typeFromProperty(node);
            case Kind.BindingElement:
                return NewPseudoTypeNoResult(node);
            case Kind.ExportAssignment:
                return typeFromExpression(node.AsExportAssignment().Expression);
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            case Kind.BinaryExpression:
                return typeFromExpandoProperty(node);
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
                return typeFromPropertyAssignment(node);
            case Kind.CallExpression:
                switch (AstUtil.GetAssignmentDeclarationKind(node))
                {
                    // TODO: How much of the checker's getTypeFromPropertyDescriptor is worth trying to emulate over ASTs?
                    case JSDeclarationKind.ObjectDefinePropertyValue:
                        {
                            // !!!
                        }
                        break;
                    case JSDeclarationKind.ObjectDefinePropertyExports:
                        {
                            // !!!
                        }
                        break;
                }
                return NewPseudoTypeNoResult(node);
            default:
                Debug.FailBadSyntaxKind(node, "node needs to be an inferrable node");
                return null;
        }
    }

    internal PseudoType typeFromPropertyAssignment(Node node)
    {
        var annotation = node.Type();
        if (annotation != null)
        {
            return NewPseudoTypeDirect(annotation);
        }
        if (node.Kind == Kind.PropertyAssignment)
        {
            var init = node.Initializer();
            if (init != null)
            {
                var expr = typeFromExpression(init);
                if (expr != null && (expr.Kind != PseudoTypeKind.Inferred || Len(expr.AsPseudoTypeInferred().ErrorNodes) > 0))
                {
                    return expr;
                }
                // fallback to NoResult if PseudoTypeKindInferred without error nodes
            }
        }
        return NewPseudoTypeNoResult(node);
    }

    // This is _not_ redundant with the reparser; see how expandoFunctionSymbolProperty.ts and similar behaves
    internal PseudoType typeFromExpandoProperty(Node node)
    {
        var declaredType = node.Type();
        if (declaredType != null)
        {
            return NewPseudoTypeDirect(declaredType);
        }
        // While `node` is an expression, as an expando, it should also always be a
        // declaration with a `.Symbol()` which requires declaration fallback handling
        return NewPseudoTypeNoResult(node);
    }

    internal PseudoType typeFromProperty(Node node)
    {
        var t = node.Type();
        if (t != null)
        {
            return NewPseudoTypeDirect(t);
        }
        if (AstUtil.IsPropertyDeclaration(node))
        {
            var init = node.Initializer();
            if (init != null && !isContextuallyTyped(node))
            {
                // explicit fail on readonly template literals to allow for literal freshness in the future
                if (AstUtil.HasModifier(node, ModifierFlags.Readonly) && AstUtil.IsTemplateExpression(init))
                {
                    return NewPseudoTypeNoResult(node);
                }
                var expr = typeFromExpression(init);
                if (expr != null && (expr.Kind != PseudoTypeKind.Inferred || Len(expr.AsPseudoTypeInferred().ErrorNodes) > 0))
                {
                    if (expr.Kind != PseudoTypeKind.Direct && node.AsPropertyDeclaration().PostfixToken != null && node.AsPropertyDeclaration().PostfixToken.Kind == Kind.QuestionToken)
                    {
                        // type comes from the initializer expression on a property with a `?` - add `| undefined` to the type
                        return addUndefinedIfDefinitelyRequired(expr);
                    }
                    return expr;
                }
                // fallback to NoResult if PseudoTypeKindInferred without error nodes
            }
        }
        return NewPseudoTypeNoResult(node);
    }

    internal PseudoType typeFromVariable(VariableDeclaration declaration)
    {
        var t = declaration.Type;
        if (t != null)
        {
            return NewPseudoTypeDirect(t);
        }
        var init = declaration.Initializer;
        if (init != null && declaration.Symbol != null && (Len(declaration.Symbol.Declarations()) == 1 || CoreUtil.CountWhere<Node>(declaration.Symbol.Declarations(), AstUtil.IsVariableDeclaration) == 1))
        {
            if (!isContextuallyTyped(declaration.AsNode()))
            { // TODO: also should bail on expando declarations; reuse syntactic expando check used in declaration emit
                // TODO: Strada forces an inference fallback on `const` variables with template expression initializers, to leave space for template literal freshness in the future
                if (AstUtil.IsVarConst(declaration.AsNode()) && AstUtil.IsTemplateExpression(init))
                {
                    return NewPseudoTypeNoResult(declaration.AsNode());
                }
                var expr = typeFromExpression(init);
                if (expr != null && (expr.Kind != PseudoTypeKind.Inferred || Len(expr.AsPseudoTypeInferred().ErrorNodes) > 0))
                {
                    return expr;
                }
                // fallback to NoResult if PseudoTypeKindInferred without error nodes
            }
        }
        return NewPseudoTypeNoResult(declaration.AsNode());
    }

    internal PseudoType typeFromAccessor(Node accessor)
    {
        var accessorDeclarations = AstUtil.GetAllAccessorDeclarationsForDeclaration(accessor, accessor.DeclarationData().Symbol.Declarations());
        var accessorType = getTypeAnnotationFromAllAccessorDeclarations(accessor, accessorDeclarations);
        if (accessorType != null && !AstUtil.IsTypePredicateNode(accessorType))
        {
            return NewPseudoTypeDirect(accessorType);
        }
        if (accessorDeclarations.GetAccessor != null)
        {
            var res = createReturnFromSignature(accessorDeclarations.GetAccessor.AsNode());
            if (res.Kind == PseudoTypeKind.Inferred && Len(res.AsPseudoTypeInferred().ErrorNodes) == 0)
            {
                var errorNodes = new List<Node> { accessorDeclarations.GetAccessor.AsNode() };
                if (accessorDeclarations.SetAccessor != null)
                {
                    errorNodes.Add(accessorDeclarations.SetAccessor.AsNode());
                }
                res = NewPseudoTypeInferredWithErrors(res.AsPseudoTypeInferred().Expression, res.AsPseudoTypeInferred().IsSignatureReturn, errorNodes.ToArray()); // Move error up to the accessor
            }
            return res;
        }
        return NewPseudoTypeNoResult(accessor);
    }

    internal Node getTypeAnnotationFromAllAccessorDeclarations(Node node, AllAccessorDeclarations accessors)
    {
        var accessorType = getTypeAnnotationFromAccessor(node);
        if (accessorType == null && node != accessors.FirstAccessor)
        {
            accessorType = getTypeAnnotationFromAccessor(accessors.FirstAccessor);
        }
        if (accessorType == null && accessors.SecondAccessor != null && node != accessors.SecondAccessor)
        {
            accessorType = getTypeAnnotationFromAccessor(accessors.SecondAccessor);
        }
        return accessorType;
    }

    internal Node getTypeAnnotationFromAccessor(Node node)
    {
        if (node == null)
        {
            return null;
        }
        // !!! TODO: support ripping return type off of .FullSignature
        if (node.Kind == Kind.GetAccessor)
        {
            return node.AsGetAccessorDeclaration().Type;
        }
        var set = node.AsSetAccessorDeclaration();
        if (set.Parameters == null || set.Parameters.Nodes.Length < 1)
        {
            return null;
        }
        var p = set.Parameters.Nodes[0];
        if (!AstUtil.IsParameterDeclaration(p))
        {
            return null;
        }
        return p.AsParameterDeclaration().Type;
    }

    // does not return `nil`, returns a `NoResult` pseudotype instead
    internal PseudoType createReturnFromSignature(Node fn)
    {
        if (AstUtil.IsFunctionLike(fn))
        {
            var d = fn.FunctionLikeData();
            // !!! TODO: support ripping return type off of .FullSignature
            var r = d.Type;
            if (r != null)
            {
                return NewPseudoTypeDirect(r);
            }
        }
        if (isValueSignatureDeclaration(fn))
        {
            return typeFromSingleReturnExpression(fn);
        }
        return NewPseudoTypeNoResult(fn);
    }

    internal PseudoType typeFromSingleReturnExpression(Node fn)
    {
        Node candidateExpr = null;
        if (fn != null && !AstUtil.NodeIsMissing(fn.Body()))
        {
            var flags = AstUtil.GetFunctionFlags(fn);
            if ((flags & FunctionFlags.AsyncGenerator) != 0)
            {
                return NewPseudoTypeInferred(fn, true);
            }

            var body = fn.Body();
            if (AstUtil.IsBlock(body))
            {
                AstUtil.ForEachReturnStatement(body, (Node stmt) =>
                {
                    if (stmt.Parent != body)
                    { // Why bail on nested return statements?
                        candidateExpr = null;
                        return true;
                    }
                    if (candidateExpr == null)
                    {
                        candidateExpr = stmt.AsReturnStatement().Expression;
                    }
                    else
                    {
                        candidateExpr = null;
                        return true;
                    }
                    return false;
                });
            }
            else
            {
                candidateExpr = body;
            }
        }
        if (candidateExpr != null)
        {
            if (isContextuallyTyped(candidateExpr))
            {
                Node t = null;
                if (candidateExpr.Kind == Kind.TypeAssertionExpression)
                {
                    t = candidateExpr.AsTypeAssertion().Type;
                }
                else if (candidateExpr.Kind == Kind.AsExpression)
                {
                    t = candidateExpr.AsAsExpression().Type;
                }
                if (t != null && !AstUtil.IsConstTypeReference(t))
                {
                    return NewPseudoTypeDirect(t);
                }
            }
            else
            {
                return typeFromExpression(candidateExpr);
            }
        }
        return NewPseudoTypeInferred(fn, true);
    }

    // This is basically `checkExpression` for pseudotypes
    internal PseudoType typeFromExpression(Node node)
    {
        switch (node.Kind)
        {
            case Kind.OmittedExpression:
                return PseudoTypeUndefined;
            case Kind.ParenthesizedExpression:
                // assertions transformed on reparse, just unwrap
                return typeFromExpression(node.AsParenthesizedExpression().Expression);
            case Kind.Identifier:
                // !!! TODO: in strada, this uses symbol information to ensure `node` refers to the global `undefined` symbol instead
                // we should probably import `resolveName` and use it here to check for the same; but we have to setup some barebones pseudoglobals for that to work!
                if (node.AsIdentifier().Text == "undefined")
                {
                    return PseudoTypeUndefined;
                }
                break;
            case Kind.NullKeyword:
                return PseudoTypeNull;
            case Kind.ArrowFunction:
            case Kind.FunctionExpression:
                return typeFromFunctionLikeExpression(node);
            case Kind.TypeAssertionExpression:
                return typeFromTypeAssertion(node.AsTypeAssertion().Expression, node.AsTypeAssertion().Type);
            case Kind.AsExpression:
                return typeFromTypeAssertion(node.AsAsExpression().Expression, node.AsAsExpression().Type);
            case Kind.PrefixUnaryExpression:
                if (AstUtil.IsPrimitiveLiteralValue(node, true))
                {
                    return typeFromPrimitiveLiteralPrefix(node.AsPrefixUnaryExpression());
                }
                break;
            case Kind.ArrayLiteralExpression:
                return typeFromArrayLiteral(node.AsArrayLiteralExpression());
            case Kind.ObjectLiteralExpression:
                return typeFromObjectLiteral(node.AsObjectLiteralExpression());
            case Kind.ClassExpression:
                return NewPseudoTypeInferredWithErrors(node, false, [node]); // No possible annotation/directly mappable syntax
            case Kind.TemplateExpression:
                // templateLitWithHoles as const, not supported
                if (IsInConstContext(node))
                {
                    return NewPseudoTypeInferred(node, false);
                }
                return NewPseudoTypeMaybeConstLocation(node, NewPseudoTypeInferred(node, false), PseudoTypeString);
            case Kind.NumericLiteral:
                return NewPseudoTypeMaybeConstLocation(node, NewPseudoTypeNumericLiteral(node), PseudoTypeNumber);
            case Kind.NoSubstitutionTemplateLiteral:
                return NewPseudoTypeMaybeConstLocation(node, NewPseudoTypeStringLiteral(node), PseudoTypeString);
            case Kind.StringLiteral:
                return NewPseudoTypeMaybeConstLocation(node, NewPseudoTypeStringLiteral(node), PseudoTypeString);
            case Kind.BigIntLiteral:
                return NewPseudoTypeMaybeConstLocation(node, NewPseudoTypeBigIntLiteral(node), PseudoTypeBigInt);
            case Kind.TrueKeyword:
                return NewPseudoTypeMaybeConstLocation(node, PseudoTypeTrue, PseudoTypeBoolean);
            case Kind.FalseKeyword:
                return NewPseudoTypeMaybeConstLocation(node, PseudoTypeFalse, PseudoTypeBoolean);
        }
        return NewPseudoTypeInferred(node, false);
    }

    internal PseudoType typeFromObjectLiteral(ObjectLiteralExpression node)
    {
        var errorNodes = canGetTypeFromObjectLiteral(node);
        if (errorNodes != null)
        {
            return NewPseudoTypeInferredWithErrors(node.AsNode(), false, errorNodes);
        }
        // we are in a const context producing an object literal type, there are no shorthand or spread assignments
        if (node.Properties == null || node.Properties.Nodes.Length == 0)
        {
            return NewPseudoTypeObjectLiteral(null);
        }
        var results = new List<PseudoObjectElement>(node.Properties.Nodes.Length);
        foreach (var e in node.Properties.Nodes)
        {
            switch (e.Kind)
            {
                case Kind.MethodDeclaration:
                {
                    var optional = e.AsMethodDeclaration().PostfixToken != null && e.AsMethodDeclaration().PostfixToken.Kind == Kind.QuestionToken;
                    if (e.FunctionLikeData().FullSignature != null)
                    {
                        results.Add(NewPseudoPropertyAssignment(
                            false,
                            e.Name(),
                            optional,
                            NewPseudoTypeDirect(e.FunctionLikeData().FullSignature)));
                    }
                    else
                    {
                        results.Add(NewPseudoObjectMethod(
                            e,
                            e.Name(),
                            optional,
                            cloneTypeParameters(e.AsMethodDeclaration().TypeParameters),
                            cloneParameters(e.ParameterList()),
                            createReturnFromSignature(e)));
                    }
                    break;
                }
                case Kind.PropertyAssignment:
                    results.Add(NewPseudoPropertyAssignment(
                        false,
                        e.Name(),
                        e.AsPropertyAssignment().PostfixToken != null && e.AsPropertyAssignment().PostfixToken.Kind == Kind.QuestionToken,
                        typeFromExpression(e.Initializer())));
                    break;
                case Kind.SetAccessor:
                case Kind.GetAccessor:
                {
                    var member = getAccessorMember(e, e.Name());
                    if (member != null)
                    {
                        results.Add(member);
                    }
                    break;
                }
            }
        }
        return NewPseudoTypeObjectLiteral(results.ToArray());
    }

    // roughly analogous to typeFromObjectLiteralAccessor in strada
    internal PseudoObjectElement getAccessorMember(Node accessor, Node name)
    {
        var allAccessors = AstUtil.GetAllAccessorDeclarationsForDeclaration(accessor, accessor.Symbol().Declarations()); // TODO: node preservation for late-bound accessor pairs?

        // TODO: handle pseudo-annotations from get accessor return positions?
        if (allAccessors.GetAccessor != null && allAccessors.GetAccessor.Type != null &&
            allAccessors.SetAccessor != null && allAccessors.SetAccessor.Parameters.Nodes.Length > 0 && allAccessors.SetAccessor.Parameters.Nodes[0].AsParameterDeclaration().Type != null)
        {
            // We have possible types for both accessors, we can't know if they are the same type so we keep both accessors

            if (AstUtil.IsGetAccessorDeclaration(accessor))
            {
                return NewPseudoGetAccessor(
                    accessor,
                    name,
                    false,
                    typeFromAccessor(accessor));
            }
            else
            {
                return NewPseudoSetAccessor(
                    accessor,
                    name,
                    false,
                    cloneParameters(accessor.AsSetAccessorDeclaration().Parameters)[0]);
            }
        }

        if (accessor == allAccessors.FirstAccessor)
        {
            // only one annotated accessor; output a property - `readonly` for a single `get` accessor

            var accessorType = typeFromAccessor(accessor);
            var @readonly = AstUtil.IsGetAccessorDeclaration(accessor) && allAccessors.SecondAccessor == null;
            return NewPseudoPropertyAssignment(
                @readonly,
                name,
                false,
                accessorType);
        }
        return null;
    }

    /// <summary>
    /// canGetTypeFromObjectLiteral checks whether an object literal can be typed by the pseudochecker.
    /// Returns nil if the object can be typed, or a slice of error nodes (shorthand/spread properties,
    /// non-literal computed names) that prevent typing.
    /// </summary>
    internal Node[] canGetTypeFromObjectLiteral(ObjectLiteralExpression node)
    {
        if (node.Properties == null || node.Properties.Nodes.Length == 0)
        {
            return null; // empty object, ok
        }
        List<Node> errorNodes = null;
        foreach (var e in node.Properties.Nodes)
        {
            if ((e.Flags & NodeFlags.ThisNodeHasError) != 0)
            {
                (errorNodes ??= new()).Add(e);
                continue;
            }
            if (e.Kind == Kind.ShorthandPropertyAssignment || e.Kind == Kind.SpreadAssignment)
            {
                (errorNodes ??= new()).Add(e);
                continue;
            }
            if ((e.Name().Flags & NodeFlags.ThisNodeHasError) != 0)
            {
                (errorNodes ??= new()).Add(e.Name());
                continue;
            }
            if (e.Name().Kind == Kind.PrivateIdentifier)
            {
                (errorNodes ??= new()).Add(e);
                continue;
            }
            if (e.Name().Kind == Kind.ComputedPropertyName)
            {
                var expression = e.Name().Expression();
                if (!AstUtil.IsPrimitiveLiteralValue(expression, false))
                {
                    (errorNodes ??= new()).Add(e.Name());
                }
            }
        }
        return errorNodes?.ToArray();
    }

    internal PseudoType typeFromArrayLiteral(ArrayLiteralExpression node)
    {
        var errorNodes = canGetTypeFromArrayLiteral(node);
        if (errorNodes != null)
        {
            return NewPseudoTypeInferredWithErrors(node.AsNode(), false, errorNodes);
        }
        if (IsInConstContext(node.AsNode()) && isContextuallyTyped(node.AsNode()))
        {
            return NewPseudoTypeInferred(node.AsNode(), false); // expr in an as const cast with a contextual type has variable readonly state, bail
        }
        // we are in a const context producing a tuple type, there are no spread elements
        var results = new PseudoType[node.Elements.Nodes.Length];
        for (var i = 0; i < node.Elements.Nodes.Length; i++)
        {
            results[i] = typeFromExpression(node.Elements.Nodes[i]);
        }
        return NewPseudoTypeTuple(results);
    }

    /// <summary>
    /// canGetTypeFromArrayLiteral checks whether an array literal can be typed by the pseudochecker.
    /// Returns nil if the array can be typed, or a slice of error nodes that prevent typing.
    /// For non-const arrays, the error node is the array expression itself.
    /// For const arrays with spreads, the error node is the spread element.
    /// </summary>
    internal Node[] canGetTypeFromArrayLiteral(ArrayLiteralExpression node)
    {
        if (!IsInConstContext(node.AsNode()))
        {
            return [node.AsNode()];
        }
        foreach (var e in node.Elements.Nodes)
        {
            if (e.Kind == Kind.SpreadElement)
            {
                return [e];
            }
        }
        return null;
    }

    internal PseudoType typeFromPrimitiveLiteralPrefix(PrefixUnaryExpression node)
    {
        var expr = node.AsNode();
        if (node.Operator == Kind.PlusToken)
        {
            expr = node.Operand;
        }
        var inner = node.Operand;
        if (inner.Kind == Kind.BigIntLiteral)
        {
            return NewPseudoTypeMaybeConstLocation(node.AsNode(), NewPseudoTypeBigIntLiteral(expr.AsNode()), PseudoTypeBigInt);
        }
        if (inner.Kind == Kind.NumericLiteral)
        {
            return NewPseudoTypeMaybeConstLocation(node.AsNode(), NewPseudoTypeNumericLiteral(expr.AsNode()), PseudoTypeNumber);
        }
        Debug.FailBadSyntaxKind(inner);
        return null;
    }

    internal PseudoType typeFromTypeAssertion(Node expression, Node typeNode)
    {
        if (AstUtil.IsConstTypeReference(typeNode))
        {
            return typeFromExpression(expression);
        }
        return NewPseudoTypeDirect(typeNode);
    }

    internal PseudoType typeFromFunctionLikeExpression(Node node)
    {
        if (node.FunctionLikeData().FullSignature != null)
        {
            return NewPseudoTypeDirect(node.FunctionLikeData().FullSignature);
        }
        var returnType = createReturnFromSignature(node);
        var typeParameters = cloneTypeParameters(node.FunctionLikeData().TypeParameters);
        var parameters = cloneParameters(node.FunctionLikeData().Parameters);
        return NewPseudoTypeSingleCallSignature(
            node,
            parameters,
            typeParameters,
            returnType);
    }

    internal TypeParameterDeclaration[] cloneTypeParameters(NodeList nodes)
    {
        if (nodes == null)
        {
            return null;
        }
        if (nodes.Nodes.Length == 0)
        {
            return null;
        }
        var result = new TypeParameterDeclaration[nodes.Nodes.Length];
        for (var i = 0; i < nodes.Nodes.Length; i++)
        {
            result[i] = nodes.Nodes[i].AsTypeParameterDeclaration();
        }
        return result;
    }

    internal PseudoType typeFromParameter(ParameterDeclaration node)
    {
        var parent = node.Parent;
        if (parent.Kind == Kind.SetAccessor)
        {
            return GetTypeOfAccessor(parent);
        }
        // Fast path: no initializer means we never need parameter position info.
        if (node.Initializer == null)
        {
            if (node.Type != null)
            {
                return NewPseudoTypeDirect(node.Type);
            }
            return NewPseudoTypeNoResult(node.AsNode());
        }
        var p = parent.Parameters();
        var selfIdx = Array.IndexOf(p, node.AsNode());
        var lastRequired = lastRequiredParamIndex(p);
        return typeFromParameterWorker(node, selfIdx, lastRequired);
    }

    internal PseudoType typeFromParameterWorker(ParameterDeclaration node, int selfIdx, int lastRequired)
    {
        var parent = node.Parent;
        if (parent.Kind == Kind.SetAccessor)
        {
            return GetTypeOfAccessor(parent);
        }
        var hasRequiredAfter = selfIdx < lastRequired - 1;
        var declaredType = node.Type;
        if (declaredType != null)
        {
            var result = NewPseudoTypeDirect(declaredType);
            // When the parameter has an initializer and strict null checks are enabled,
            // check if `| undefined` needs to be added because there are required parameters after this one.
            // This mirrors the checker's getTypeOfParameter which adds optionality for initialized parameters.
            if (strictNullChecks && node.Initializer != null && hasRequiredAfter)
            {
                return addUndefinedIfDefinitelyRequired(result);
            }
            return result;
        }
        if (node.Initializer != null && AstUtil.IsIdentifier(node.Name()) && !isContextuallyTyped(node.AsNode()))
        {
            var expr = typeFromExpression(node.Initializer);
            if (expr != null && (expr.Kind == PseudoTypeKind.Inferred && Len(expr.AsPseudoTypeInferred().ErrorNodes) == 0))
            {
                expr = NewPseudoTypeInferredWithErrors(expr.AsPseudoTypeInferred().Expression, false, [node.AsNode()]); // Move error up to the parameter
            }
            if (!strictNullChecks)
            {
                return expr;
            }
            if (!hasRequiredAfter)
            {
                return expr;
            }
            // if there is a non-optional parameter after this one, a `| undefined` will need to explicitly be emitted on this parameter, if it's not already there
            return addUndefinedIfDefinitelyRequired(expr);
        }
        // TODO: In strada, the ID checker doesn't infer a parameter type from binding pattern names, but the real checker _does_!
        // This means ID won't let you write, say, `({elem}) => false` without an annotation, even though it's trivially of type
        // `(p0: {elem: any}) => boolean` and error-free under `noImplicitAny: false`!
        // That limitation is retained here.
        return NewPseudoTypeNoResult(node.AsNode());
    }

    internal PseudoParameter[] cloneParameters(NodeList nodes)
    {
        if (nodes == null)
        {
            return null;
        }
        if (nodes.Nodes.Length == 0)
        {
            return null;
        }
        var lastRequired = lastRequiredParamIndex(nodes.Nodes);
        var result = new PseudoParameter[nodes.Nodes.Length];
        for (var i = 0; i < nodes.Nodes.Length; i++)
        {
            var e = nodes.Nodes[i];
            var p = e.AsParameterDeclaration();
            var optional = p.QuestionToken != null;
            if (!optional && p.Initializer != null)
            {
                // A parameter with an initializer is optional only if all subsequent
                // parameters are also optional/have initializers/are rest parameters.
                // This matches the checker's isOptionalParameter semantics.
                optional = i >= lastRequired - 1;
            }
            result[i] = NewPseudoParameter(
                p.DotDotDotToken != null,
                e.Name(),
                optional,
                typeFromParameterWorker(p, i, lastRequired));
        }
        return result;
    }
}

public static partial class PseudoCheckerUtil
{
    internal static int Len(NodeSlice a) => a.Length;

    internal static int Len<T>(T[] a) => a == null ? 0 : a.Length;

    internal static bool isValueSignatureDeclaration(Node node) =>
        AstUtil.IsFunctionExpression(node) || AstUtil.IsArrowFunction(node) || AstUtil.IsMethodDeclaration(node) || AstUtil.IsAccessor(node) || AstUtil.IsFunctionDeclaration(node) || AstUtil.IsConstructorDeclaration(node);

    // See `isConstContext` in `checker.go` - this is basically any node kind mentioned in that
    internal static bool isConstContextPropagatingKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.ArrayLiteralExpression:
            case Kind.ObjectLiteralExpression:
            case Kind.ParenthesizedExpression:
            case Kind.SpreadElement:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.TemplateSpan:
            case Kind.PrefixUnaryExpression:
                return true;
        }
        return false;
    }

    /// <summary>
    /// IsInConstContext traverses up the parent chain to determine if the node is within a const context without needing any
    /// persistent traversal scope tracking (which could be unreliable in the presence of `typeof` queries anyway!)
    /// </summary>
    public static bool IsInConstContext(Node node)
    {
        // An expression is in a const context if an ancestor is a const type maybeAssertion expression
        var maybeAssertion = AstUtil.FindAncestor(
            node.Parent,
            // stop traversing at assertions or anything not an array/object literal, since only those create or transfer const-ness
            static (Node n) => AstUtil.IsAssertionExpression(n) || !isConstContextPropagatingKind(n.Kind));
        return AstUtil.IsConstAssertion(maybeAssertion);
    }

    internal static bool isUndefinedPseudoType(PseudoType t) =>
        t.Kind == PseudoTypeKind.Undefined || (t.Kind == PseudoTypeKind.MaybeConstLocation && isUndefinedPseudoType(t.AsPseudoTypeMaybeConstLocation().ConstType));

    internal static bool typeNodeCouldReferToUndefined(Node node)
    {
        while (node.Kind == Kind.ParenthesizedType)
        {
            node = node.AsParenthesizedTypeNode().Type;
        }
        switch (node.Kind)
        {
            // these types require symbolic/type resolution to know if they definitely do or do not refer to `undefined`, so might (or definitely do)
            case Kind.TypeReference:
            case Kind.IndexedAccessType:
            case Kind.TypeQuery:
            case Kind.OptionalType:
            case Kind.RestType:
            case Kind.ImportType:
                return true;
            case Kind.IntersectionType:
                return CoreUtil.Every<Node>(node.AsIntersectionTypeNode().Types.Nodes, typeNodeCouldReferToUndefined);
            case Kind.UnionType:
                return CoreUtil.Some<Node>(node.AsUnionTypeNode().Types.Nodes, typeNodeCouldReferToUndefined);
            case Kind.ConditionalType: // suspect - should be treated as a union of both branches instead, likely a bug persisted from strada
                return true;
            case Kind.TypeOperator: // suspect - always refers to a subset of `string | number | symbol` for `keyof` or `symbol` for `unique`
                return true;
            case Kind.TypePredicate: // suspect - always refers to `never` or `boolean`, depending on kind - considered possibly-`undefined` referencing for strada compat
                return true;
            case Kind.UndefinedKeyword:
                return true;
            default: // all other keywords, literal types, function-y types, array/tuple types, type literals, template types, this types
                return false;
        }
    }

    // see this as the inverse of `canAddUndefined` in `expressionToTypeNode` in strada
    public static bool CouldAlreadyReferToUndefinedType(PseudoType t)
    {
        if (t.Kind == PseudoTypeKind.NoResult || t.Kind == PseudoTypeKind.Inferred || isUndefinedPseudoType(t))
        {
            return true;
        }
        if (t.Kind == PseudoTypeKind.MaybeConstLocation)
        {
            var mc = t.AsPseudoTypeMaybeConstLocation();
            return CouldAlreadyReferToUndefinedType(mc.RegularType); // if we're even asking this question, it's not a `const` location
        }
        if (t.Kind == PseudoTypeKind.Direct)
        {
            // inspect the direct type node
            var node = t.AsPseudoTypeDirect().TypeNode;
            return typeNodeCouldReferToUndefined(node);
        }
        if (t.Kind == PseudoTypeKind.Union)
        {
            return CoreUtil.Some<PseudoType>(t.AsPseudoTypeUnion().Types, CouldAlreadyReferToUndefinedType);
        }
        return false;
    }

    internal static bool isOptionalInitializedOrRestParameter(Node node)
    {
        var p = node.AsParameterDeclaration();
        if (p.DotDotDotToken != null || p.Initializer != null || p.QuestionToken != null)
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// lastRequiredParamIndex returns the index just past the last required parameter
    /// in the list. A parameter is "required" if it has no question token, no initializer,
    /// and no rest token. This is computed in a single reverse pass so callers can
    /// determine "has required parameter after index i" with `i+1 &lt; lastRequired`
    /// (equivalently, `i &lt; lastRequired-1`) in O(1).
    /// </summary>
    internal static int lastRequiredParamIndex(Node[] @params)
    {
        for (var i = @params.Length - 1; i >= 0; i--)
        {
            if (!isOptionalInitializedOrRestParameter(@params[i]))
            {
                return i + 1;
            }
        }
        return 0;
    }

    internal static PseudoType addUndefinedIfDefinitelyRequired(PseudoType expr)
    {
        // If `expr` doesn't already contain `| undefined` or a direct/inferred type that may contain `undefined`, add `| undefined`
        // in Strada, this reached into the checker to see if `undefined` was necessary, using `isRequiredOptionalParameter` from the emit resolver,
        // but that's not required on top of the syntactic checks to get the same behavior. (If we get the type wrong, it'll mismatch later and be discarded
        // for an inference error since corsa actually validates that pseudotypes semantically match the inferred type the checker produces)
        if (CouldAlreadyReferToUndefinedType(expr))
        {
            return expr; // will just error later, more like than not, unless the `undefined` is explicit in the pseudo
        }
        // Explicitly add an `| undefined`
        return NewPseudoTypeUnion([expr, PseudoTypeUndefined]);
    }

    internal static bool isContextuallyTyped(Node node) =>
        AstUtil.FindAncestor(node.Parent, static (Node n) =>
        {
            // Functions calls or parent type annotations (but not the return type of a function expression) may impact the inferred type and local inference is unreliable
            if (AstUtil.IsCallExpression(n))
            {
                return true;
            }
            if (AstUtil.IsSatisfiesExpression(n))
            {
                return true;
            }
            if ((AstUtil.IsVariableParameterOrProperty(n) || AstUtil.IsAssertionExpression(n)) && n.Type() != null && !AstUtil.IsConstAssertion(n))
            {
                return true;
            }
            return AstUtil.IsJsxElement(n) || AstUtil.IsJsxExpression(n);
        }) != null;
}
