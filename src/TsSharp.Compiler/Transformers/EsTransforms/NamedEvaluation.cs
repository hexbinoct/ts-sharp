// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/namedevaluation.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Printing;
using Debug = TsSharp.Core.Debug;

namespace TsSharp.Transformers.EsTransforms;

public static partial class EsTransformsUtil
{
    /// <summary>
    /// Gets whether a node is a `static {}` block containing only a single call to the `__setFunctionName` helper where that
    /// call's second argument is the value stored in the `assignedName` property of the block's `EmitNode`.
    /// </summary>
    internal static bool isClassNamedEvaluationHelperBlock(EmitContext emitContext, Node node)
    {
        if (!AstUtil.IsClassStaticBlockDeclaration(node) || node.AsClassStaticBlockDeclaration().Body.Statements().Length != 1)
        {
            return false;
        }

        var statement = node.AsClassStaticBlockDeclaration().Body.Statements()[0];
        if (AstUtil.IsExpressionStatement(statement))
        {
            var expression = statement.Expression();
            if (emitContext.IsCallToHelper(expression, "__setFunctionName"))
            {
                var arguments = expression.AsCallExpression().Arguments;
                return arguments.Nodes.Length >= 2 &&
                    arguments.Nodes[1] == emitContext.AssignedName(node.AsNode());
            }
        }
        return false;
    }

    /// <summary>
    /// Gets whether a `ClassLikeDeclaration` has a `static {}` block containing only a single call to the
    /// `__setFunctionName` helper.
    /// </summary>
    internal static bool classHasExplicitlyAssignedName(EmitContext emitContext, Node node)
    {
        var assignedName = emitContext.AssignedName(node);
        if (assignedName != null)
        {
            foreach (var member in node.Members())
            {
                if (isClassNamedEvaluationHelperBlock(emitContext, member))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Gets whether a `ClassLikeDeclaration` has a declared name or contains a `static {}` block containing only a single
    /// call to the `__setFunctionName` helper.
    /// </summary>
    internal static bool classHasDeclaredOrExplicitlyAssignedName(EmitContext emitContext, Node node) =>
        node.Name() != null || classHasExplicitlyAssignedName(emitContext, node);

    // type anonymousFunctionDefinition = ast.Node // ClassExpression | FunctionExpression | ArrowFunction

    /// <summary>
    /// Indicates whether an expression is an anonymous function definition.
    ///
    /// See https://tc39.es/ecma262/#sec-isanonymousfunctiondefinition
    /// </summary>
    internal static bool isAnonymousFunctionDefinition(EmitContext emitContext, Node node, Func<Node, bool> cb)
    {
        node = AstUtil.SkipOuterExpressions(node, OuterExpressionKinds.OEKAll);
        switch (node.Kind)
        {
            case Kind.ClassExpression:
                if (classHasDeclaredOrExplicitlyAssignedName(emitContext, node))
                {
                    return false;
                }
                break;
            case Kind.FunctionExpression:
                if (node.AsFunctionExpression().Name() != null)
                {
                    return false;
                }
                break;
            case Kind.ArrowFunction:
                // arrow functions are always anonymous
                break;
            default:
                return false;
        }
        if (cb != null)
        {
            return cb(node);
        }
        return true;
    }

    internal static bool isNamedEvaluation(EmitContext emitContext, Node node) => isNamedEvaluationAnd(emitContext, node, null);

    internal static bool isNamedEvaluationAnd(EmitContext emitContext, Node node, Func<Node, bool> cb)
    {
        if (!AstUtil.IsNamedEvaluationSource(node))
        {
            return false;
        }
        switch (node.Kind)
        {
            case Kind.ShorthandPropertyAssignment:
                return isAnonymousFunctionDefinition(emitContext, node.AsShorthandPropertyAssignment().ObjectAssignmentInitializer, cb);
            case Kind.PropertyAssignment:
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.PropertyDeclaration:
                return isAnonymousFunctionDefinition(emitContext, node.Initializer(), cb);
            case Kind.BinaryExpression:
                return isAnonymousFunctionDefinition(emitContext, node.AsBinaryExpression().Right, cb);
            case Kind.ExportAssignment:
                return isAnonymousFunctionDefinition(emitContext, node.Expression(), cb);
            default:
                Debug.Fail("Unhandled case in isNamedEvaluation");
                return false;
        }
    }

    /// <summary>Gets a string literal to use as the assigned name of an anonymous class or function declaration.</summary>
    internal static Node getAssignedNameOfIdentifier(EmitContext emitContext, Node name, Node expression /*WrappedExpression<AnonymousFunctionDefinition>*/)
    {
        var original = emitContext.MostOriginal(AstUtil.SkipOuterExpressions(expression, OuterExpressionKinds.OEKAll));
        if ((AstUtil.IsClassDeclaration(original) || AstUtil.IsFunctionDeclaration(original)) &&
            original.Name() == null && AstUtil.HasSyntacticModifier(original, ModifierFlags.Default))
        {
            return emitContext.Factory.NewStringLiteral("default", TokenFlags.None);
        }
        return emitContext.Factory.NewStringLiteralFromNode(name);
    }

    internal static (Node assignedName, Node updatedName) getAssignedNameOfPropertyName(EmitContext emitContext, Node name, string assignedNameText)
    {
        var factory = emitContext.Factory;
        if (assignedNameText.Length > 0)
        {
            var assignedName1 = factory.NewStringLiteral(assignedNameText, TokenFlags.None);
            return (assignedName1, name);
        }

        if (AstUtil.IsPropertyNameLiteral(name) || AstUtil.IsPrivateIdentifier(name))
        {
            var assignedName2 = factory.NewStringLiteralFromNode(name);
            return (assignedName2, name);
        }

        var expression = name.Expression();
        if (AstUtil.IsPropertyNameLiteral(expression) && !AstUtil.IsIdentifier(expression))
        {
            var assignedName3 = factory.NewStringLiteralFromNode(expression);
            return (assignedName3, name);
        }

        Debug.Assert(AstUtil.IsComputedPropertyName(name), "Expected computed property name");

        var assignedName = factory.NewGeneratedNameForNode(name);
        emitContext.AddVariableDeclaration(assignedName);

        var key = factory.NewPropKeyHelper(expression);
        var assignment = factory.NewAssignmentExpression(assignedName, key);
        var updatedName = factory.UpdateComputedPropertyName(name.AsComputedPropertyName(), assignment);
        return (assignedName, updatedName);
    }

    /// <summary>
    /// Creates a class `static {}` block used to dynamically set the name of a class.
    ///
    /// The assignedName parameter is the expression used to resolve the assigned name at runtime. This expression should not produce
    /// side effects.
    /// The thisExpression parameter overrides the expression to use for the actual `this` reference. This can be used to provide an
    /// expression that has already had its `EmitFlags` set or may have been tracked to prevent substitution.
    /// </summary>
    internal static Node createClassNamedEvaluationHelperBlock(EmitContext emitContext, Node assignedName, Node thisExpression)
    {
        // produces:
        //
        //  static { __setFunctionName(this, "C"); }
        //

        if (thisExpression == null)
        {
            thisExpression = emitContext.Factory.NewThisExpression();
        }

        var factory = emitContext.Factory;
        var expression = factory.NewSetFunctionNameHelper(thisExpression, assignedName, "" /*prefix*/);
        var statement = factory.NewExpressionStatement(expression);
        var body = factory.NewBlock(factory.NewNodeList([statement]), false /*multiLine*/);
        var block = factory.NewClassStaticBlockDeclaration(null /*modifiers*/, body);

        // We use `emitNode.assignedName` to indicate this is a NamedEvaluation helper block
        // and to stash the expression used to resolve the assigned name.
        emitContext.SetAssignedName(block, assignedName);
        return block.AsNode();
    }

    /// <summary>Injects a class `static {}` block used to dynamically set the name of a class, if one does not already exist.</summary>
    internal static Node injectClassNamedEvaluationHelperBlockIfMissing(
        EmitContext emitContext,
        Node node,
        Node assignedName,
        Node thisExpression)
    {
        // given:
        //
        //  let C = class {
        //  };
        //
        // produces:
        //
        //  let C = class {
        //      static { __setFunctionName(this, "C"); }
        //  };

        // NOTE: If the class has a `_classThis` assignment block, this helper will be injected after that block.

        if (classHasExplicitlyAssignedName(emitContext, node))
        {
            return node;
        }

        var factory = emitContext.Factory;
        var namedEvaluationBlock = createClassNamedEvaluationHelperBlock(emitContext, assignedName, thisExpression);
        if (node.Name() != null)
        {
            emitContext.SetSourceMapRange(namedEvaluationBlock.Body().Statements()[0], node.Name().Loc);
        }

        var nodeMembers = node.Members();
        var insertionIndex = -1;
        for (var i = 0; i < nodeMembers.Length; i++)
        {
            if (isClassThisAssignmentBlock(emitContext, nodeMembers[i]))
            {
                insertionIndex = i;
                break;
            }
        }
        insertionIndex++;

        var members = new List<Node>(nodeMembers.Length + 1);
        members.AddRange(nodeMembers.AsSpan().Slice(0, insertionIndex));
        members.Add(namedEvaluationBlock);
        members.AddRange(nodeMembers.AsSpan().Slice(insertionIndex));
        var membersList = factory.NewNodeList(members.ToArray());
        membersList.Loc = node.MemberList().Loc;

        var oldNode = node;
        if (AstUtil.IsClassDeclaration(node))
        {
            node = factory.UpdateClassDeclaration(
                node.AsClassDeclaration(),
                node.Modifiers(),
                node.Name(),
                node.TypeParameterList(),
                node.AsClassDeclaration().HeritageClauses,
                membersList);
        }
        else
        {
            node = factory.UpdateClassExpression(
                node.AsClassExpression(),
                node.Modifiers(),
                node.Name(),
                node.TypeParameterList(),
                node.AsClassExpression().HeritageClauses,
                membersList);
        }

        emitContext.SetAssignedName(node, assignedName);

        // Transfer ClassThis from old to new node, since UpdateClassExpression creates
        // a new node that won't have ClassThis set on it.
        var ct = emitContext.ClassThis(oldNode);
        if (ct != null)
        {
            emitContext.SetClassThis(node, ct);
        }

        return node;
    }

    internal static Node finishTransformNamedEvaluation(
        EmitContext emitContext,
        Node expression, // WrappedExpression<AnonymousFunctionDefinition>,
        Node assignedName,
        bool ignoreEmptyStringLiteral)
    {
        if (ignoreEmptyStringLiteral && AstUtil.IsStringLiteral(assignedName) && assignedName.Text().Length == 0)
        {
            return expression;
        }

        var factory = emitContext.Factory;
        var innerExpression = AstUtil.SkipOuterExpressions(expression, OuterExpressionKinds.OEKAll);

        Node updatedExpression;
        if (AstUtil.IsClassExpression(innerExpression))
        {
            updatedExpression = injectClassNamedEvaluationHelperBlockIfMissing(emitContext, innerExpression, assignedName, null /*thisExpression*/);
        }
        else
        {
            updatedExpression = factory.NewSetFunctionNameHelper(innerExpression, assignedName, "" /*prefix*/);
        }

        return factory.RestoreOuterExpressions(expression, updatedExpression, OuterExpressionKinds.OEKAll);
    }

    internal static Node transformNamedEvaluationOfPropertyAssignment(EmitContext context, PropertyAssignment node /*NamedEvaluation & PropertyAssignment*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 13.2.5.5 RS: PropertyDefinitionEvaluation
        //   PropertyAssignment : PropertyName `:` AssignmentExpression
        //     ...
        //     5. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and _isProtoSetter_ is *false*, then
        //        a. Let _popValue_ be ? NamedEvaluation of |AssignmentExpression| with argument _propKey_.
        //     ...

        var factory = context.Factory;
        var (assignedName, name) = getAssignedNameOfPropertyName(context, node.Name(), assignedNameText);
        var initializer = finishTransformNamedEvaluation(context, node.Initializer, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdatePropertyAssignment(node, null /*modifiers*/, name, null /*postfixToken*/, null /*typeNode*/, initializer);
    }

    internal static Node transformNamedEvaluationOfShorthandAssignmentProperty(EmitContext emitContext, ShorthandPropertyAssignment node /*NamedEvaluation & ShorthandPropertyAssignment*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 13.15.5.3 RS: PropertyDestructuringAssignmentEvaluation
        //   AssignmentProperty : IdentifierReference Initializer?
        //     ...
        //     4. If |Initializer?| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _P_.
        //     ...

        var factory = emitContext.Factory;
        Node assignedName;
        if (assignedNameText.Length > 0)
        {
            assignedName = factory.NewStringLiteral(assignedNameText, TokenFlags.None);
        }
        else
        {
            assignedName = getAssignedNameOfIdentifier(emitContext, node.Name(), node.ObjectAssignmentInitializer);
        }
        var objectAssignmentInitializer = finishTransformNamedEvaluation(emitContext, node.ObjectAssignmentInitializer, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdateShorthandPropertyAssignment(
            node,
            null, /*modifiers*/
            node.Name(),
            null, /*postfixToken*/
            null, /*typeNode*/
            node.EqualsToken,
            objectAssignmentInitializer);
    }

    internal static Node transformNamedEvaluationOfVariableDeclaration(EmitContext emitContext, VariableDeclaration node /*NamedEvaluation & VariableDeclaration*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 14.3.1.2 RS: Evaluation
        //   LexicalBinding : BindingIdentifier Initializer
        //     ...
        //     3. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...
        //
        // 14.3.2.1 RS: Evaluation
        //   VariableDeclaration : BindingIdentifier Initializer
        //     ...
        //     3. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...

        var factory = emitContext.Factory;
        Node assignedName;
        if (assignedNameText.Length > 0)
        {
            assignedName = factory.NewStringLiteral(assignedNameText, TokenFlags.None);
        }
        else
        {
            assignedName = getAssignedNameOfIdentifier(emitContext, node.Name(), node.Initializer);
        }
        var initializer = finishTransformNamedEvaluation(emitContext, node.Initializer, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdateVariableDeclaration(
            node,
            node.Name(),
            null, /*exclamationToken*/
            null, /*typeNode*/
            initializer);
    }

    internal static Node transformNamedEvaluationOfParameterDeclaration(EmitContext emitContext, ParameterDeclaration node /*NamedEvaluation & ParameterDeclaration*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 8.6.3 RS: IteratorBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     5. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...
        //
        // 14.3.3.3 RS: KeyedBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     4. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...

        var factory = emitContext.Factory;
        Node assignedName;
        if (assignedNameText.Length > 0)
        {
            assignedName = factory.NewStringLiteral(assignedNameText, TokenFlags.None);
        }
        else
        {
            assignedName = getAssignedNameOfIdentifier(emitContext, node.Name(), node.Initializer);
        }
        var initializer = finishTransformNamedEvaluation(emitContext, node.Initializer, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdateParameterDeclaration(
            node,
            null, /*modifiers*/
            node.DotDotDotToken,
            node.Name(),
            null, /*questionToken*/
            null, /*typeNode*/
            initializer);
    }

    internal static Node transformNamedEvaluationOfBindingElement(EmitContext emitContext, BindingElement node /*NamedEvaluation & BindingElement*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 8.6.3 RS: IteratorBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     5. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...
        //
        // 14.3.3.3 RS: KeyedBindingInitialization
        //   SingleNameBinding : BindingIdentifier Initializer?
        //     ...
        //     4. If |Initializer| is present and _v_ is *undefined*, then
        //        a. If IsAnonymousFunctionDefinition(|Initializer|) is *true*, then
        //           i. Set _v_ to ? NamedEvaluation of |Initializer| with argument _bindingId_.
        //     ...

        var factory = emitContext.Factory;
        Node assignedName;
        if (assignedNameText.Length > 0)
        {
            assignedName = factory.NewStringLiteral(assignedNameText, TokenFlags.None);
        }
        else
        {
            assignedName = getAssignedNameOfIdentifier(emitContext, node.Name(), node.Initializer);
        }
        var initializer = finishTransformNamedEvaluation(emitContext, node.Initializer, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdateBindingElement(
            node,
            node.DotDotDotToken,
            node.PropertyName,
            node.Name(),
            initializer);
    }

    internal static Node transformNamedEvaluationOfPropertyDeclaration(EmitContext emitContext, PropertyDeclaration node /*NamedEvaluation & PropertyDeclaration*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 10.2.1.3 RS: EvaluateBody
        //   Initializer : `=` AssignmentExpression
        //     ...
        //     3. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |Initializer| with argument _functionObject_.[[ClassFieldInitializerName]].
        //     ...

        var factory = emitContext.Factory;
        var (assignedName, name) = getAssignedNameOfPropertyName(emitContext, node.Name(), assignedNameText);
        var initializer = finishTransformNamedEvaluation(emitContext, node.Initializer, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdatePropertyDeclaration(
            node,
            node.Modifiers(),
            name,
            null, /*postfixToken*/
            null, /*typeNode*/
            initializer);
    }

    internal static Node transformNamedEvaluationOfAssignmentExpression(EmitContext emitContext, BinaryExpression node /*NamedEvaluation & BinaryExpression*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 13.15.2 RS: Evaluation
        //   AssignmentExpression : LeftHandSideExpression `=` AssignmentExpression
        //     1. If |LeftHandSideExpression| is neither an |ObjectLiteral| nor an |ArrayLiteral|, then
        //        a. Let _lref_ be ? Evaluation of |LeftHandSideExpression|.
        //        b. If IsAnonymousFunctionDefinition(|AssignmentExpression|) and IsIdentifierRef of |LeftHandSideExpression| are both *true*, then
        //           i. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
        //     ...
        //
        //   AssignmentExpression : LeftHandSideExpression `&&=` AssignmentExpression
        //     ...
        //     5. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and IsIdentifierRef of |LeftHandSideExpression| is *true*, then
        //        a. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
        //     ...
        //
        //   AssignmentExpression : LeftHandSideExpression `||=` AssignmentExpression
        //     ...
        //     5. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and IsIdentifierRef of |LeftHandSideExpression| is *true*, then
        //        a. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
        //     ...
        //
        //   AssignmentExpression : LeftHandSideExpression `??=` AssignmentExpression
        //     ...
        //     4. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true* and IsIdentifierRef of |LeftHandSideExpression| is *true*, then
        //        a. Let _rval_ be ? NamedEvaluation of |AssignmentExpression| with argument _lref_.[[ReferencedName]].
        //     ...

        var factory = emitContext.Factory;
        Node assignedName;
        if (assignedNameText.Length > 0)
        {
            assignedName = factory.NewStringLiteral(assignedNameText, TokenFlags.None);
        }
        else
        {
            assignedName = getAssignedNameOfIdentifier(emitContext, node.Left, node.Right);
        }
        var right = finishTransformNamedEvaluation(emitContext, node.Right, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdateBinaryExpression(
            node,
            null, /*modifiers*/
            node.Left,
            null, /*typeNode*/
            node.OperatorToken,
            right);
    }

    internal static Node transformNamedEvaluationOfExportAssignment(EmitContext emitContext, ExportAssignment node /*NamedEvaluation & ExportAssignment*/, bool ignoreEmptyStringLiteral, string assignedNameText)
    {
        // 16.2.3.7 RS: Evaluation
        //   ExportDeclaration : `export` `default` AssignmentExpression `;`
        //     1. If IsAnonymousFunctionDefinition(|AssignmentExpression|) is *true*, then
        //        a. Let _value_ be ? NamedEvaluation of |AssignmentExpression| with argument `"default"`.
        //     ...

        // NOTE: Since emit for `export =` translates to `module.exports = ...`, the assigned name of the class or function
        // is `""`.

        var factory = emitContext.Factory;
        Node assignedName;
        if (assignedNameText.Length > 0)
        {
            assignedName = factory.NewStringLiteral(assignedNameText, TokenFlags.None);
        }
        else if (node.IsExportEquals)
        {
            assignedName = factory.NewStringLiteral("", TokenFlags.None);
        }
        else
        {
            assignedName = factory.NewStringLiteral("default", TokenFlags.None);
        }
        var expression = finishTransformNamedEvaluation(emitContext, node.Expression, assignedName, ignoreEmptyStringLiteral);
        return factory.UpdateExportAssignment(
            node,
            null, /*modifiers*/
            node.IsExportEquals,
            null, /*typeNode*/
            expression);
    }

    /// <summary>Performs a shallow transformation of a `NamedEvaluation` node, such that a valid name will be assigned.</summary>
    internal static Node transformNamedEvaluation(EmitContext context, Node node /*NamedEvaluation*/, bool ignoreEmptyStringLiteral, string assignedName)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAssignment:
                return transformNamedEvaluationOfPropertyAssignment(context, node.AsPropertyAssignment(), ignoreEmptyStringLiteral, assignedName);
            case Kind.ShorthandPropertyAssignment:
                return transformNamedEvaluationOfShorthandAssignmentProperty(context, node.AsShorthandPropertyAssignment(), ignoreEmptyStringLiteral, assignedName);
            case Kind.VariableDeclaration:
                return transformNamedEvaluationOfVariableDeclaration(context, node.AsVariableDeclaration(), ignoreEmptyStringLiteral, assignedName);
            case Kind.Parameter:
                return transformNamedEvaluationOfParameterDeclaration(context, node.AsParameterDeclaration(), ignoreEmptyStringLiteral, assignedName);
            case Kind.BindingElement:
                return transformNamedEvaluationOfBindingElement(context, node.AsBindingElement(), ignoreEmptyStringLiteral, assignedName);
            case Kind.PropertyDeclaration:
                return transformNamedEvaluationOfPropertyDeclaration(context, node.AsPropertyDeclaration(), ignoreEmptyStringLiteral, assignedName);
            case Kind.BinaryExpression:
                return transformNamedEvaluationOfAssignmentExpression(context, node.AsBinaryExpression(), ignoreEmptyStringLiteral, assignedName);
            case Kind.ExportAssignment:
                return transformNamedEvaluationOfExportAssignment(context, node.AsExportAssignment(), ignoreEmptyStringLiteral, assignedName);
            default:
                Debug.Fail("Unhandled case in transformNamedEvaluation");
                return node;
        }
    }
}
