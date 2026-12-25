// Ported from TypeScript v7.1.2: tsc/internal/transformers/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Scanning;

namespace TsSharp.Transformers;

public static partial class TransformersUtil
{
    public static bool IsGeneratedIdentifier(EmitContext emitContext, Node name)
    {
        return emitContext.HasAutoGenerateInfo(name);
    }

    public static bool IsHelperName(EmitContext emitContext, Node name)
    {
        return (emitContext.EmitFlags(name) & EmitFlags.EFHelperName) != 0;
    }

    public static bool IsLocalName(EmitContext emitContext, Node name)
    {
        return (emitContext.EmitFlags(name) & EmitFlags.EFLocalName) != 0;
    }

    public static bool IsExportName(EmitContext emitContext, Node name)
    {
        return (emitContext.EmitFlags(name) & EmitFlags.EFExportName) != 0;
    }

    public static bool IsIdentifierReference(Node name, Node parent)
    {
        switch (parent.Kind)
        {
            case Kind.BinaryExpression:
            case Kind.PrefixUnaryExpression:
            case Kind.PostfixUnaryExpression:
            case Kind.YieldExpression:
            case Kind.AsExpression:
            case Kind.SatisfiesExpression:
            case Kind.ElementAccessExpression:
            case Kind.NonNullExpression:
            case Kind.SpreadElement:
            case Kind.SpreadAssignment:
            case Kind.ParenthesizedExpression:
            case Kind.ArrayLiteralExpression:
            case Kind.DeleteExpression:
            case Kind.TypeOfExpression:
            case Kind.VoidExpression:
            case Kind.AwaitExpression:
            case Kind.TypeAssertionExpression:
            case Kind.ExpressionWithTypeArguments:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxSpreadAttribute:
            case Kind.JsxExpression:
            case Kind.PartiallyEmittedExpression:
                // all immediate children that can be `Identifier` would be instances of `IdentifierReference`
                return true;
            case Kind.ComputedPropertyName:
            case Kind.Decorator:
            case Kind.IfStatement:
            case Kind.DoStatement:
            case Kind.WhileStatement:
            case Kind.WithStatement:
            case Kind.ReturnStatement:
            case Kind.SwitchStatement:
            case Kind.CaseClause:
            case Kind.ThrowStatement:
            case Kind.ExpressionStatement:
            case Kind.ExportAssignment:
            case Kind.PropertyAccessExpression:
            case Kind.TemplateSpan:
                // only an `Expression()` child that can be `Identifier` would be an instance of `IdentifierReference`
                return parent.Expression() == name;
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.PropertyAssignment:
            case Kind.EnumMember:
            case Kind.JsxAttribute:
                // only an `Initializer()` child that can be `Identifier` would be an instance of `IdentifierReference`
                return parent.Initializer() == name;
            case Kind.ShorthandPropertyAssignment:
                return parent.AsShorthandPropertyAssignment().ObjectAssignmentInitializer == name;
            case Kind.ForStatement:
                return parent.Initializer() == name ||
                    parent.AsForStatement().Condition == name ||
                    parent.AsForStatement().Incrementor == name;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                return parent.Initializer() == name ||
                    parent.Expression() == name;
            case Kind.ImportEqualsDeclaration:
                return parent.AsImportEqualsDeclaration().ModuleReference == name;
            case Kind.ArrowFunction:
                return parent.Body() == name;
            case Kind.ConditionalExpression:
                return parent.AsConditionalExpression().Condition == name ||
                    parent.AsConditionalExpression().WhenTrue == name ||
                    parent.AsConditionalExpression().WhenFalse == name;
            case Kind.CallExpression:
            case Kind.NewExpression:
                return parent.Expression() == name ||
                    CoreUtil.Contains<Node>(parent.Arguments(), name);
            case Kind.TaggedTemplateExpression:
                return parent.AsTaggedTemplateExpression().Tag == name;
            case Kind.ImportAttribute:
                return parent.AsImportAttribute().Value == name;
            case Kind.JsxOpeningElement:
            case Kind.JsxClosingElement:
                return parent.TagName() == name;
            default:
                return false;
        }
    }

    internal static Node convertBindingElementToArrayAssignmentElement(EmitContext emitContext, BindingElement element)
    {
        if (element.Name() == null)
        {
            var elision = emitContext.Factory.NewOmittedExpression();
            emitContext.SetOriginal(elision, element.AsNode());
            emitContext.AssignCommentAndSourceMapRanges(elision, element.AsNode());
            return elision;
        }
        var expression = convertBindingNameToAssignmentElementTarget(emitContext, element.Name());
        if (element.DotDotDotToken != null)
        {
            var spread = emitContext.Factory.NewSpreadElement(expression);
            emitContext.SetOriginal(spread, element.AsNode());
            emitContext.AssignCommentAndSourceMapRanges(spread, element.AsNode());
            return spread;
        }
        if (element.Initializer != null)
        {
            var assignment = emitContext.Factory.NewAssignmentExpression(expression, element.Initializer);
            emitContext.SetOriginal(assignment, element.AsNode());
            emitContext.AssignCommentAndSourceMapRanges(assignment, element.AsNode());
            return assignment;
        }
        return expression;
    }

    internal static Node convertBindingElementToObjectAssignmentElement(EmitContext emitContext, BindingElement element)
    {
        if (element.DotDotDotToken != null)
        {
            var spread = emitContext.Factory.NewSpreadAssignment(convertBindingNameToAssignmentElementTarget(emitContext, element.Name()));
            emitContext.SetOriginal(spread, element.AsNode());
            emitContext.AssignCommentAndSourceMapRanges(spread, element.AsNode());
            return spread;
        }
        if (element.PropertyName != null)
        {
            var expression = convertBindingNameToAssignmentElementTarget(emitContext, element.Name());
            if (element.Initializer != null)
            {
                expression = emitContext.Factory.NewAssignmentExpression(expression, element.Initializer);
            }
            var assignment = emitContext.Factory.NewPropertyAssignment(null /*modifiers*/, element.PropertyName, null /*postfixToken*/, null /*typeNode*/, expression);
            emitContext.SetOriginal(assignment, element.AsNode());
            emitContext.AssignCommentAndSourceMapRanges(assignment, element.AsNode());
            return assignment;
        }
        Node equalsToken = null;
        if (element.Initializer != null)
        {
            equalsToken = emitContext.Factory.NewToken(Kind.EqualsToken);
        }
        var shorthand = emitContext.Factory.NewShorthandPropertyAssignment(
            null, /*modifiers*/
            element.Name(),
            null, /*postfixToken*/
            null, /*typeNode*/
            equalsToken,
            element.Initializer);
        emitContext.SetOriginal(shorthand, element.AsNode());
        emitContext.AssignCommentAndSourceMapRanges(shorthand, element.AsNode());
        return shorthand;
    }

    public static Node ConvertBindingPatternToAssignmentPattern(EmitContext emitContext, BindingPattern element)
    {
        switch (element.Kind)
        {
            case Kind.ArrayBindingPattern:
                return convertBindingElementToArrayAssignmentPattern(emitContext, element);
            case Kind.ObjectBindingPattern:
                return convertBindingElementToObjectAssignmentPattern(emitContext, element);
            default:
                throw new System.InvalidOperationException("Unknown binding pattern");
        }
    }

    internal static Node convertBindingElementToObjectAssignmentPattern(EmitContext emitContext, BindingPattern element)
    {
        var properties = new List<Node>();
        foreach (var e in element.Elements.Nodes)
        {
            properties.Add(convertBindingElementToObjectAssignmentElement(emitContext, e.AsBindingElement()));
        }
        var propertyList = emitContext.Factory.NewNodeList(properties.ToArray());
        propertyList.Loc = element.Elements.Loc;
        var @object = emitContext.Factory.NewObjectLiteralExpression(propertyList, false /*multiLine*/);
        emitContext.SetOriginal(@object, element.AsNode());
        emitContext.AssignCommentAndSourceMapRanges(@object, element.AsNode());
        return @object;
    }

    internal static Node convertBindingElementToArrayAssignmentPattern(EmitContext emitContext, BindingPattern element)
    {
        var elements = new List<Node>();
        foreach (var e in element.Elements.Nodes)
        {
            elements.Add(convertBindingElementToArrayAssignmentElement(emitContext, e.AsBindingElement()));
        }
        var elementList = emitContext.Factory.NewNodeList(elements.ToArray());
        elementList.Loc = element.Elements.Loc;
        var @object = emitContext.Factory.NewArrayLiteralExpression(elementList, false /*multiLine*/);
        emitContext.SetOriginal(@object, element.AsNode());
        emitContext.AssignCommentAndSourceMapRanges(@object, element.AsNode());
        return @object;
    }

    internal static Node convertBindingNameToAssignmentElementTarget(EmitContext emitContext, Node element)
    {
        if (AstUtil.IsBindingPattern(element))
        {
            return ConvertBindingPatternToAssignmentPattern(emitContext, element.AsBindingPattern());
        }
        return element;
    }

    public static Node ConvertVariableDeclarationToAssignmentExpression(EmitContext emitContext, VariableDeclaration element)
    {
        if (element.Initializer == null)
        {
            return null;
        }
        var expression = convertBindingNameToAssignmentElementTarget(emitContext, element.Name());
        var assignment = emitContext.Factory.NewAssignmentExpression(expression, element.Initializer);
        emitContext.SetOriginal(assignment, element.AsNode());
        emitContext.AssignCommentAndSourceMapRanges(assignment, element.AsNode());
        return assignment;
    }

    public static Node SingleOrMany(NodeSlice nodes, NodeFactory factory)
    {
        if (nodes == null)
        {
            return null;
        }
        if (nodes.Length == 1)
        {
            return nodes[0];
        }
        return factory.NewSyntaxList(nodes);
    }

    /// <summary>
    /// Used in the module transformer to check if an expression is reasonably without sideeffect,
    ///  and thus better to copy into multiple places rather than to cache in a temporary variable
    ///  - this is mostly subjective beyond the requirement that the expression not be sideeffecting
    ///
    /// Also used by the logical assignment downleveling transform to skip temp variables when they're
    /// not needed.
    /// </summary>
    public static bool IsSimpleCopiableExpression(Node expression)
    {
        return AstUtil.IsStringLiteralLike(expression) ||
            AstUtil.IsNumericLiteral(expression) ||
            AstUtil.IsKeywordKind(expression.Kind) ||
            AstUtil.IsIdentifier(expression);
    }

    public static bool IsOriginalNodeSingleLine(EmitContext emitContext, Node node)
    {
        if (node == null)
        {
            return false;
        }
        var original = emitContext.MostOriginal(node);
        if (original == null)
        {
            return false;
        }
        var source = AstUtil.GetSourceFileOfNode(original);
        if (source == null)
        {
            return false;
        }
        var startLine = ScannerUtil.GetECMALineOfPosition(source, original.Loc.Pos);
        var endLine = ScannerUtil.GetECMALineOfPosition(source, original.Loc.End);
        return startLine == endLine;
    }

    /// <summary>
    /// A simple inlinable expression is an expression which can be copied into multiple locations
    /// without risk of repeating any sideeffects and whose value could not possibly change between
    /// any such locations
    /// </summary>
    public static bool IsSimpleInlineableExpression(Node expression)
    {
        return !AstUtil.IsIdentifier(expression) && IsSimpleCopiableExpression(expression);
    }

    /// <summary>FindSuperStatementIndexPath finds a path of indices to a statement containing a `super()` call.</summary>
    public static int[] FindSuperStatementIndexPath(NodeSlice statements, int start)
    {
        var indices = findSuperStatementIndexPathWorker(statements, start, null);
        if (indices == null)
        {
            return null;
        }
        indices.Reverse();
        return indices.ToArray();
    }

    internal static List<int> findSuperStatementIndexPathWorker(NodeSlice statements, int start, List<int> indices)
    {
        for (var i = start; i < statements.Length; i++)
        {
            var statement = statements[i];
            if (GetSuperCallFromStatement(statement) != null)
            {
                indices ??= new List<int>();
                indices.Add(i);
                return indices;
            }
            else if (AstUtil.IsTryStatement(statement))
            {
                var result = findSuperStatementIndexPathWorker(statement.AsTryStatement().TryBlock.Statements(), 0, indices);
                if (result != null)
                {
                    result.Add(i);
                    return result;
                }
            }
        }
        return null;
    }

    /// <summary>GetSuperCallFromStatement extracts the super() call expression from an expression statement, if any.</summary>
    public static Node GetSuperCallFromStatement(Node statement)
    {
        if (!AstUtil.IsExpressionStatement(statement))
        {
            return null;
        }
        var expression = AstUtil.SkipParentheses(statement.Expression());
        if (AstUtil.IsSuperCall(expression))
        {
            return expression;
        }
        return null;
    }

    /// <summary>MoveRangePastModifiers returns a text range that starts past any modifiers on the node.</summary>
    public static TextRange MoveRangePastModifiers(Node node)
    {
        if (AstUtil.IsPropertyDeclaration(node) || AstUtil.IsMethodDeclaration(node))
        {
            return CoreUtil.NewTextRange(node.Name().Pos(), node.End());
        }

        Node lastModifier = null;
        if (AstUtil.CanHaveModifiers(node))
        {
            lastModifier = CoreUtil.LastOrNil<Node>(node.ModifierNodes());
        }

        if (lastModifier != null && !AstUtil.PositionIsSynthesized(lastModifier.End()))
        {
            return CoreUtil.NewTextRange(lastModifier.End(), node.End());
        }
        return MoveRangePastDecorators(node);
    }

    /// <summary>MoveRangePastDecorators returns a text range that starts past any decorators on the node.</summary>
    public static TextRange MoveRangePastDecorators(Node node)
    {
        Node lastDecorator = null;
        if (AstUtil.CanHaveModifiers(node))
        {
            var nodes = node.ModifierNodes();
            if (nodes != null)
            {
                lastDecorator = CoreUtil.FindLast<Node>(nodes, AstUtil.IsDecorator);
            }
        }

        if (lastDecorator != null && !AstUtil.PositionIsSynthesized(lastDecorator.End()))
        {
            return CoreUtil.NewTextRange(lastDecorator.End(), node.End());
        }
        return node.Loc;
    }

    /// <summary>GetNonAssignmentOperatorForCompoundAssignment returns the non-assignment operator for a compound assignment.</summary>
    public static Kind GetNonAssignmentOperatorForCompoundAssignment(Kind kind)
    {
        switch (kind)
        {
            case Kind.PlusEqualsToken:
                return Kind.PlusToken;
            case Kind.MinusEqualsToken:
                return Kind.MinusToken;
            case Kind.AsteriskEqualsToken:
                return Kind.AsteriskToken;
            case Kind.AsteriskAsteriskEqualsToken:
                return Kind.AsteriskAsteriskToken;
            case Kind.SlashEqualsToken:
                return Kind.SlashToken;
            case Kind.PercentEqualsToken:
                return Kind.PercentToken;
            case Kind.LessThanLessThanEqualsToken:
                return Kind.LessThanLessThanToken;
            case Kind.GreaterThanGreaterThanEqualsToken:
                return Kind.GreaterThanGreaterThanToken;
            case Kind.GreaterThanGreaterThanGreaterThanEqualsToken:
                return Kind.GreaterThanGreaterThanGreaterThanToken;
            case Kind.AmpersandEqualsToken:
                return Kind.AmpersandToken;
            case Kind.BarEqualsToken:
                return Kind.BarToken;
            case Kind.CaretEqualsToken:
                return Kind.CaretToken;
            case Kind.BarBarEqualsToken:
                return Kind.BarBarToken;
            case Kind.AmpersandAmpersandEqualsToken:
                return Kind.AmpersandAmpersandToken;
            case Kind.QuestionQuestionEqualsToken:
                return Kind.QuestionQuestionToken;
        }
        return kind;
    }
}
