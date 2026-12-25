// Ported from TypeScript v7.1.2: tsc/internal/transformers/destructuring.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;

namespace TsSharp.Transformers;

/// <summary>FlattenLevel controls how deeply binding/assignment patterns are decomposed.</summary>
public enum FlattenLevel
{
    All = 0, // Fully decompose all patterns into individual assignments/bindings
    ObjectRest = 1, // Only decompose patterns containing object rest elements
}

/// <summary>
/// CreateAssignmentCallback is a callback used to create custom assignment expressions during destructuring flattening.
/// When provided, the target will always be an Identifier, and the callback can wrap the assignment with additional logic
/// (e.g., export expressions in CJS modules or namespace member assignments).
/// </summary>
public delegate Node CreateAssignmentCallback(Node name, Node value, TextRange? location);

public static partial class TransformersUtil
{
    /// <summary>
    /// FlattenDestructuringAssignment flattens a destructuring assignment expression into a sequence of
    /// individual property/element access assignments. Supports custom assignment callbacks for module
    /// export or namespace member expressions.
    /// </summary>
    public static Node FlattenDestructuringAssignment(
        Transformer tx,
        Node node, // VariableDeclaration | DestructuringAssignment
        bool needsValue,
        FlattenLevel level,
        CreateAssignmentCallback createAssignmentCallback)
    {
        var f = newFlattener(tx, level);
        f.createAssignmentCallback = createAssignmentCallback;
        f.hoistTempVariables = true;
        // Assignment mode callbacks
        f.emitBindingOrAssignment = static (f, target, value, location, original) => f.emitAssignment(target, value, location, original);
        f.createArrayBindingOrAssignmentPattern = static (f, elements) => f.createArrayAssignmentPattern(elements);
        f.createObjectBindingOrAssignmentPattern = static (f, elements) => f.createObjectAssignmentPattern(elements);
        f.createArrayBindingOrAssignmentElement = static (f, expr) => f.createArrayAssignmentElement(expr);
        return f.flattenDestructuringAssignment(node, needsValue);
    }

}

/// <summary>pendingDecl tracks a pending variable declaration during binding flattening.</summary>
internal struct pendingDecl
{
    internal List<Node> pendingExpressions;
    internal Node name;
    internal Node value;
    internal TextRange location;
    internal Node original;
}

public static partial class TransformersUtil
{
    /// <summary>
    /// FlattenDestructuringBinding flattens a binding pattern in a variable declaration or parameter
    /// into individual variable declarations. Returns a single VariableDeclaration, a SyntaxList of
    /// declarations, or nil.
    /// </summary>
    public static Node FlattenDestructuringBinding(
        Transformer tx,
        Node node, // VariableDeclaration | ParameterDeclaration | BindingElement
        Node rval,
        FlattenLevel level,
        bool hoistTempVariables,
        bool skipInitializer)
    {
        var f = newFlattener(tx, level);
        f.hoistTempVariables = hoistTempVariables;
        // Binding mode callbacks
        f.emitBindingOrAssignment = static (f, target, value, location, original) => f.emitBinding(target, value, location, original);
        f.createArrayBindingOrAssignmentPattern = static (f, elements) => f.createArrayBindingPattern(elements);
        f.createObjectBindingOrAssignmentPattern = static (f, elements) => f.createObjectBindingPattern(elements);
        f.createArrayBindingOrAssignmentElement = static (f, expr) => f.createArrayBindingElement(expr);
        return f.flattenDestructuringBinding(node, rval, skipInitializer);
    }
}

/// <summary>
/// Flattener (Go: flattener) encapsulates the state and logic for flattening destructuring patterns.
/// It is equivalent to TypeScript's FlattenContext in destructuring.ts.
/// </summary>
internal sealed partial class Flattener
{
    internal Transformer tx;
    internal FlattenLevel level;

    internal CreateAssignmentCallback createAssignmentCallback;

    // State
    internal List<Node> expressions;
    internal List<pendingDecl> declarations;
    internal bool hasTransformedPriorElement;
    internal bool hoistTempVariables;

    // Mode callbacks (set by FlattenDestructuringAssignment or FlattenDestructuringBinding)
    internal Action<Flattener, Node, Node, TextRange, Node> emitBindingOrAssignment;
    internal Func<Flattener, Node[], Node> createArrayBindingOrAssignmentPattern;
    internal Func<Flattener, Node[], Node> createObjectBindingOrAssignmentPattern;
    internal Func<Flattener, Node, Node> createArrayBindingOrAssignmentElement;
}

public static partial class TransformersUtil
{
    internal static Flattener newFlattener(Transformer tx, FlattenLevel level)
    {
        return new Flattener
        {
            tx = tx,
            level = level,
        };
    }
}

internal sealed partial class Flattener
{
    // --- Assignment mode callbacks ---

    internal Node createArrayAssignmentPattern(NodeSlice elements)
    {
        return tx.Factory().NewArrayLiteralExpression(tx.Factory().NewNodeList(elements), false);
    }

    internal Node createObjectAssignmentPattern(NodeSlice elements)
    {
        return tx.Factory().NewObjectLiteralExpression(tx.Factory().NewNodeList(elements), false);
    }

    internal Node createArrayAssignmentElement(Node expr)
    {
        return expr;
    }

    internal void emitAssignment(Node target, Node value, TextRange location, Node original)
    {
        Node expression;
        if (createAssignmentCallback != null && AstUtil.IsIdentifier(target))
        {
            expression = createAssignmentCallback(target, value, location);
        }
        else
        {
            expression = tx.Factory().NewAssignmentExpression(tx.Visitor().VisitNode(target), value);
            expression.Loc = location;
        }
        tx.EmitContext().SetOriginal(expression, original);
        emitExpression(expression);
    }

    // --- Binding mode callbacks ---

    internal Node createArrayBindingPattern(NodeSlice elements)
    {
        return tx.Factory().NewBindingPattern(Kind.ArrayBindingPattern, tx.Factory().NewNodeList(elements));
    }

    internal Node createObjectBindingPattern(NodeSlice elements)
    {
        return tx.Factory().NewBindingPattern(Kind.ObjectBindingPattern, tx.Factory().NewNodeList(elements));
    }

    internal Node createArrayBindingElement(Node expr)
    {
        return tx.Factory().NewBindingElement(null, null, expr, null);
    }

    internal void emitBinding(Node target, Node value, TextRange location, Node original)
    {
        if (expressions != null && expressions.Count > 0)
        {
            expressions.Add(value);
            value = tx.Factory().InlineExpressions(CollectionsMarshal.AsSpan(expressions));
            expressions = null;
        }
        declarations ??= new List<pendingDecl>();
        declarations.Add(new pendingDecl
        {
            name = target,
            value = value,
            location = location,
            original = original,
        });
    }

    // --- Shared helpers ---

    internal void emitExpression(Node expr)
    {
        expressions ??= new List<Node>();
        expressions.Add(expr);
    }

    internal Node ensureIdentifier(Node value, bool reuseIdentifierExpressions, TextRange location)
    {
        if (reuseIdentifierExpressions && AstUtil.IsIdentifier(value))
        {
            return value;
        }
        var temp = tx.Factory().NewTempVariable();
        if (hoistTempVariables)
        {
            tx.EmitContext().AddVariableDeclaration(temp);
            var assign = tx.Factory().NewAssignmentExpression(temp, value);
            assign.Loc = location;
            emitExpression(assign);
        }
        else
        {
            emitBindingOrAssignment(this, temp, value, location, null);
        }
        return temp;
    }

    internal Node createDefaultValueCheck(Node value, Node defaultValue, TextRange location)
    {
        value = ensureIdentifier(value, true, location);
        return tx.Factory().NewConditionalExpression(
            tx.Factory().NewTypeCheck(value, "undefined"),
            tx.Factory().NewToken(Kind.QuestionToken),
            defaultValue,
            tx.Factory().NewToken(Kind.ColonToken),
            value);
    }

    internal Node createDestructuringPropertyAccess(Node value, Node propertyName)
    {
        if (AstUtil.IsComputedPropertyName(propertyName))
        {
            var argumentExpression = ensureIdentifier(tx.Visitor().VisitNode(propertyName.Expression()), false, propertyName.Loc);
            return tx.Factory().NewElementAccessExpression(value, null, argumentExpression, NodeFlags.None);
        }
        else if (AstUtil.IsStringOrNumericLiteralLike(propertyName) || AstUtil.IsBigIntLiteral(propertyName))
        {
            var argumentExpression = propertyName.Clone(tx.Factory());
            return tx.Factory().NewElementAccessExpression(value, null, argumentExpression, NodeFlags.None);
        }
        else
        {
            var name = tx.Factory().NewIdentifier(propertyName.Text());
            return tx.Factory().NewPropertyAccessExpression(value, null, name, NodeFlags.None);
        }
    }

    // --- Entry points ---

    internal Node flattenDestructuringAssignment(Node node, bool needsValue)
    {
        var location = node.Loc;
        Node value = null;
        if (AstUtil.IsDestructuringAssignment(node))
        {
            value = node.AsBinaryExpression().Right;
            while (AstUtil.IsEmptyArrayLiteral(node.AsBinaryExpression().Left) || AstUtil.IsEmptyObjectLiteral(node.AsBinaryExpression().Left))
            {
                if (AstUtil.IsDestructuringAssignment(value))
                {
                    node = value;
                    location = node.Loc;
                    value = node.AsBinaryExpression().Right;
                }
                else
                {
                    return tx.Visitor().VisitNode(value);
                }
            }
        }

        if (value != null)
        {
            value = tx.Visitor().VisitNode(value);
            if (AstUtil.IsIdentifier(value) && TransformersUtil.BindingOrAssignmentElementAssignsToName(node, value.Text()) || TransformersUtil.BindingOrAssignmentElementContainsNonLiteralComputedName(node))
            {
                value = ensureIdentifier(value, false, location);
            }
            else if (needsValue)
            {
                value = ensureIdentifier(value, true, location);
            }
            else if (AstUtil.NodeIsSynthesized(node))
            {
                location = value.Loc;
            }
        }

        flattenBindingOrAssignmentElement(node, value, location, AstUtil.IsDestructuringAssignment(node));

        if (value != null && needsValue)
        {
            if (expressions == null || expressions.Count == 0)
            {
                return value;
            }
            expressions.Add(value);
        }

        var res = tx.Factory().InlineExpressions(CollectionsMarshal.AsSpan(expressions));
        if (res != null)
        {
            return res;
        }
        return tx.Factory().NewOmittedExpression();
    }

    internal Node flattenDestructuringBinding(Node node, Node rval, bool skipInitializer)
    {
        if (AstUtil.IsVariableDeclaration(node))
        {
            var initializer = TransformersUtil.GetInitializerOfBindingOrAssignmentElement(node);
            if (initializer != null && (AstUtil.IsIdentifier(initializer) && TransformersUtil.BindingOrAssignmentElementAssignsToName(node, initializer.Text()) || TransformersUtil.BindingOrAssignmentElementContainsNonLiteralComputedName(node)))
            {
                initializer = ensureIdentifier(tx.Visitor().VisitNode(initializer), false, initializer.Loc);
                node = tx.Factory().UpdateVariableDeclaration(node.AsVariableDeclaration(), node.Name(), null, null, initializer);
            }
        }

        flattenBindingOrAssignmentElement(node, rval, node.Loc, skipInitializer);

        if (expressions != null && expressions.Count > 0)
        {
            var temp = tx.Factory().NewTempVariable();
            if (hoistTempVariables)
            {
                var value = tx.Factory().InlineExpressions(CollectionsMarshal.AsSpan(expressions));
                expressions = null;
                emitBindingOrAssignment(this, temp, value, default, null);
            }
            else
            {
                tx.EmitContext().AddVariableDeclaration(temp);
                ref var last = ref CollectionsMarshal.AsSpan(declarations)[declarations.Count - 1];
                last.pendingExpressions ??= new List<Node>();
                last.pendingExpressions.Add(tx.Factory().NewAssignmentExpression(temp, last.value));
                last.pendingExpressions.AddRange(expressions);
                last.value = temp;
            }
        }

        var decls = new List<Node>(declarations?.Count ?? 0);
        if (declarations != null)
        {
            foreach (var pending in declarations)
            {
                var expr = pending.value;
                if (pending.pendingExpressions != null && pending.pendingExpressions.Count > 0)
                {
                    var list = new List<Node>(pending.pendingExpressions) { pending.value };
                    expr = tx.Factory().InlineExpressions(CollectionsMarshal.AsSpan(list));
                }
                var decl = tx.Factory().NewVariableDeclaration(pending.name, null, null, expr);
                decl.Loc = pending.location;
                if (pending.original != null)
                {
                    tx.EmitContext().SetOriginal(decl, pending.original);
                }
                decls.Add(decl);
            }
        }

        if (decls.Count == 1)
        {
            return decls[0];
        }
        if (decls.Count == 0)
        {
            return null;
        }
        return tx.Factory().NewSyntaxList(decls.ToArray());
    }

    // --- Core flattening ---

    internal void flattenBindingOrAssignmentElement(Node element, Node value, TextRange location, bool skipInitializer)
    {
        var bindingTarget = AstUtil.GetTargetOfBindingOrAssignmentElement(element);
        if (bindingTarget == null)
        {
            return;
        }
        if (!skipInitializer)
        {
            var initializer = tx.Visitor().VisitNode(TransformersUtil.GetInitializerOfBindingOrAssignmentElement(element));
            if (initializer != null)
            {
                if (value != null)
                {
                    value = createDefaultValueCheck(value, initializer, location);
                    if (!TransformersUtil.IsSimpleCopiableExpression(initializer) && (AstUtil.IsBindingPattern(bindingTarget) || AstUtil.IsAssignmentPattern(bindingTarget)))
                    {
                        value = ensureIdentifier(value, true, location);
                    }
                }
                else
                {
                    value = initializer;
                }
            }
            else if (value == null)
            {
                value = tx.Factory().NewVoidZeroExpression();
            }
        }

        if (TransformersUtil.isObjectBindingOrAssignmentPattern(bindingTarget))
        {
            flattenObjectBindingOrAssignmentPattern(element, bindingTarget, value, location);
        }
        else if (TransformersUtil.isArrayBindingOrAssignmentPattern(bindingTarget))
        {
            flattenArrayBindingOrAssignmentPattern(element, bindingTarget, value, location);
        }
        else
        {
            emitBindingOrAssignment(this, bindingTarget, value, location, element);
        }
    }

    internal void flattenObjectBindingOrAssignmentPattern(Node parent, Node pattern, Node value, TextRange location)
    {
        var elements = AstUtil.GetElementsOfBindingOrAssignmentPattern(pattern);
        var numElements = elements?.Length ?? 0;
        if (numElements != 1)
        {
            var reuseIdentifierExpressions = !AstUtil.IsDeclarationBindingElement(parent) || numElements != 0;
            value = ensureIdentifier(value, reuseIdentifierExpressions, location);
        }
        List<Node> bindingElements = null;
        List<Node> computedTempVariables = null;
        for (var i = 0; i < numElements; i++)
        {
            var element = elements[i];
            if (AstUtil.GetRestIndicatorOfBindingOrAssignmentElement(element) == null)
            {
                var propertyName = AstUtil.TryGetPropertyNameOfBindingOrAssignmentElement(element);
                if (level >= FlattenLevel.ObjectRest &&
                    (element.SubtreeFacts() & (SubtreeContainsRestOrSpread | SubtreeContainsObjectRestOrSpread)) == 0 &&
                    (AstUtil.GetTargetOfBindingOrAssignmentElement(element).SubtreeFacts() & (SubtreeContainsRestOrSpread | SubtreeContainsObjectRestOrSpread)) == 0 &&
                    !AstUtil.IsComputedPropertyName(propertyName))
                {
                    bindingElements ??= new List<Node>();
                    bindingElements.Add(tx.Visitor().VisitNode(element));
                }
                else
                {
                    if (bindingElements != null && bindingElements.Count > 0)
                    {
                        emitBindingOrAssignment(this, createObjectBindingOrAssignmentPattern(this, bindingElements.ToArray()), value, location, pattern);
                        bindingElements = null;
                    }
                    var rhsValue = createDestructuringPropertyAccess(value, propertyName);
                    if (AstUtil.IsComputedPropertyName(propertyName))
                    {
                        computedTempVariables ??= new List<Node>();
                        computedTempVariables.Add(rhsValue.AsElementAccessExpression().ArgumentExpression);
                    }
                    flattenBindingOrAssignmentElement(element, rhsValue, element.Loc, false);
                }
            }
            else if (i == numElements - 1)
            {
                if (bindingElements != null && bindingElements.Count > 0)
                {
                    emitBindingOrAssignment(this, createObjectBindingOrAssignmentPattern(this, bindingElements.ToArray()), value, location, pattern);
                    bindingElements = null;
                }
                var rhsValue = tx.Factory().NewRestHelper(value, elements, computedTempVariables?.ToArray(), pattern.Loc);
                flattenBindingOrAssignmentElement(element, rhsValue, element.Loc, false);
            }
        }
        if (bindingElements != null && bindingElements.Count > 0)
        {
            emitBindingOrAssignment(this, createObjectBindingOrAssignmentPattern(this, bindingElements.ToArray()), value, location, pattern);
        }
    }
}

internal struct restIdElemPair
{
    internal Node id;
    internal Node element;

    internal restIdElemPair(Node id, Node element)
    {
        this.id = id;
        this.element = element;
    }
}

internal sealed partial class Flattener
{
    internal void flattenArrayBindingOrAssignmentPattern(Node parent, Node pattern, Node value, TextRange location)
    {
        var elements = AstUtil.GetElementsOfBindingOrAssignmentPattern(pattern);
        var numElements = elements?.Length ?? 0;
        if (numElements != 1 && (level < FlattenLevel.ObjectRest || numElements == 0) || CoreUtil.Every<Node>(elements, AstUtil.IsOmittedExpression))
        {
            var reuseIdentifierExpressions = !AstUtil.IsDeclarationBindingElement(parent) || numElements != 0;
            value = ensureIdentifier(value, reuseIdentifierExpressions, location);
        }
        List<Node> bindingElements = null;
        List<restIdElemPair> restContainingElements = null;
        for (var i = 0; i < numElements; i++)
        {
            var element = elements[i];
            if (level >= FlattenLevel.ObjectRest)
            {
                if ((element.SubtreeFacts() & SubtreeContainsObjectRestOrSpread) != 0 || hasTransformedPriorElement && !TransformersUtil.isSimpleBindingOrAssignmentElement(element))
                {
                    hasTransformedPriorElement = true;
                    var temp = tx.Factory().NewTempVariable();
                    if (hoistTempVariables)
                    {
                        tx.EmitContext().AddVariableDeclaration(temp);
                    }
                    restContainingElements ??= new List<restIdElemPair>();
                    restContainingElements.Add(new restIdElemPair(temp, element));
                    bindingElements ??= new List<Node>();
                    bindingElements.Add(createArrayBindingOrAssignmentElement(this, temp));
                }
                else
                {
                    bindingElements ??= new List<Node>();
                    bindingElements.Add(element);
                }
            }
            else if (AstUtil.IsOmittedExpression(element))
            {
                continue;
            }
            else if (AstUtil.GetRestIndicatorOfBindingOrAssignmentElement(element) == null)
            {
                var rhsValue = tx.Factory().NewElementAccessExpression(value, null, tx.Factory().NewNumericLiteral(i.ToString(CultureInfo.InvariantCulture), TokenFlags.None), NodeFlags.None);
                flattenBindingOrAssignmentElement(element, rhsValue, element.Loc, false);
            }
            else if (i == numElements - 1)
            {
                var rhsValue = tx.Factory().NewArraySliceCall(value, i);
                flattenBindingOrAssignmentElement(element, rhsValue, element.Loc, false);
            }
        }
        if (bindingElements != null && bindingElements.Count > 0)
        {
            emitBindingOrAssignment(this, createArrayBindingOrAssignmentPattern(this, bindingElements.ToArray()), value, location, pattern);
        }
        if (restContainingElements != null && restContainingElements.Count > 0)
        {
            foreach (var pair in restContainingElements)
            {
                flattenBindingOrAssignmentElement(pair.element, pair.id, pair.element.Loc, false);
            }
        }
    }
}

public static partial class TransformersUtil
{
    // --- Exported helper functions ---

    /// <summary>BindingOrAssignmentElementAssignsToName checks if any target in a binding/assignment pattern assigns to the given name.</summary>
    public static bool BindingOrAssignmentElementAssignsToName(Node element, string name)
    {
        var target = AstUtil.GetTargetOfBindingOrAssignmentElement(element);
        if (target == null)
        {
            return false;
        }
        if (AstUtil.IsBindingPattern(target) || AstUtil.IsAssignmentPattern(target))
        {
            return bindingOrAssignmentPatternAssignsToName(target, name);
        }
        else if (AstUtil.IsIdentifier(target))
        {
            return target.Text() == name;
        }
        return false;
    }

    internal static bool bindingOrAssignmentPatternAssignsToName(Node pattern, string name)
    {
        var elements = AstUtil.GetElementsOfBindingOrAssignmentPattern(pattern);
        if (elements != null)
        {
            foreach (var element in elements)
            {
                if (BindingOrAssignmentElementAssignsToName(element, name))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>BindingOrAssignmentElementContainsNonLiteralComputedName checks if any element has a non-literal computed property name.</summary>
    public static bool BindingOrAssignmentElementContainsNonLiteralComputedName(Node element)
    {
        var propertyName = AstUtil.TryGetPropertyNameOfBindingOrAssignmentElement(element);
        if (propertyName != null && AstUtil.IsComputedPropertyName(propertyName) && !AstUtil.IsLiteralExpression(propertyName.Expression()))
        {
            return true;
        }
        var target = AstUtil.GetTargetOfBindingOrAssignmentElement(element);
        return target != null && (AstUtil.IsBindingPattern(target) || AstUtil.IsAssignmentPattern(target)) && bindingOrAssignmentPatternContainsNonLiteralComputedName(target);
    }

    internal static bool bindingOrAssignmentPatternContainsNonLiteralComputedName(Node pattern)
    {
        var elements = AstUtil.GetElementsOfBindingOrAssignmentPattern(pattern);
        return CoreUtil.Some<Node>(elements, BindingOrAssignmentElementContainsNonLiteralComputedName);
    }

    /// <summary>GetInitializerOfBindingOrAssignmentElement returns the initializer/default value of a binding or assignment element.</summary>
    public static Node GetInitializerOfBindingOrAssignmentElement(Node bindingElement)
    {
        if (bindingElement == null)
        {
            return null;
        }
        if (AstUtil.IsDeclarationBindingElement(bindingElement))
        {
            return bindingElement.Initializer();
        }
        if (AstUtil.IsPropertyAssignment(bindingElement))
        {
            var initializer = bindingElement.Initializer();
            if (AstUtil.IsAssignmentExpression(initializer, true))
            {
                return initializer.AsBinaryExpression().Right;
            }
            return null;
        }
        if (AstUtil.IsShorthandPropertyAssignment(bindingElement))
        {
            return bindingElement.AsShorthandPropertyAssignment().ObjectAssignmentInitializer;
        }
        if (AstUtil.IsAssignmentExpression(bindingElement, true))
        {
            return bindingElement.AsBinaryExpression().Right;
        }
        if (AstUtil.IsSpreadElement(bindingElement))
        {
            return GetInitializerOfBindingOrAssignmentElement(bindingElement.Expression());
        }
        return null;
    }

    internal static bool isObjectBindingOrAssignmentPattern(Node node)
    {
        return node != null && (node.Kind == Kind.ObjectBindingPattern || node.Kind == Kind.ObjectLiteralExpression);
    }

    internal static bool isArrayBindingOrAssignmentPattern(Node node)
    {
        return node != null && (node.Kind == Kind.ArrayBindingPattern || node.Kind == Kind.ArrayLiteralExpression);
    }

    internal static bool isSimpleBindingOrAssignmentElement(Node element)
    {
        var target = AstUtil.GetTargetOfBindingOrAssignmentElement(element);
        if (target == null || AstUtil.IsOmittedExpression(target))
        {
            return true;
        }
        var propertyName = AstUtil.TryGetPropertyNameOfBindingOrAssignmentElement(element);
        if (propertyName != null && !AstUtil.IsPropertyNameLiteral(propertyName))
        {
            return false;
        }
        var initializer = GetInitializerOfBindingOrAssignmentElement(element);
        if (initializer != null && !IsSimpleInlineableExpression(initializer))
        {
            return false;
        }
        if (AstUtil.IsBindingPattern(target) || AstUtil.IsAssignmentPattern(target))
        {
            return CoreUtil.Every<Node>(AstUtil.GetElementsOfBindingOrAssignmentPattern(target), isSimpleBindingOrAssignmentElement);
        }
        return AstUtil.IsIdentifier(target);
    }
}
