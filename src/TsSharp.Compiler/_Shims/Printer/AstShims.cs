// SHIM (printer lane): ports of the tsc/internal/ast/utilities.go functions the printer needs (TypeScript v7.1.2).
// Owner: the ast/utilities.go+astnav lane — delete each member once the real AstUtil member lands on main.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Core;

namespace TsSharp.Ast;

public static partial class AstUtil
{
    public static bool NodeIsSynthesized(Node node)
    {
        return PositionIsSynthesized(node.Loc.Pos) || PositionIsSynthesized(node.Loc.End);
    }

    public static bool RangeIsSynthesized(TextRange loc)
    {
        return PositionIsSynthesized(loc.Pos) || PositionIsSynthesized(loc.End);
    }

    // Determines whether a position is synthetic
    public static bool PositionIsSynthesized(int pos)
    {
        return pos < 0;
    }

    public static bool IsMemberName(Node node)
    {
        return node.Kind == Kind.Identifier || node.Kind == Kind.PrivateIdentifier;
    }

    public static bool IsPrologueDirective(Node node)
    {
        return node.Kind == Kind.ExpressionStatement &&
            node.Expression().Kind == Kind.StringLiteral;
    }

    public static bool IsParseTreeNode(Node node)
    {
        return (node.Flags & NodeFlags.Synthesized) == 0;
    }

    public static Node TryGetPropertyNameOfBindingOrAssignmentElement(Node bindingElement)
    {
        switch (bindingElement.Kind)
        {
            case Kind.BindingElement:
                // `a` in `let { a: b } = ...`
                // `[a]` in `let { [a]: b } = ...`
                // `"a"` in `let { "a": b } = ...`
                // `1` in `let { 1: b } = ...`
                if (bindingElement.PropertyName() != null)
                {
                    var propertyName = bindingElement.PropertyName();
                    if (IsComputedPropertyName(propertyName) && IsStringOrNumericLiteralLike(propertyName.Expression()))
                    {
                        return propertyName.Expression();
                    }
                    return propertyName;
                }
                break;
            case Kind.PropertyAssignment:
                // `a` in `({ a: b } = ...)`
                // `[a]` in `({ [a]: b } = ...)`
                // `"a"` in `({ "a": b } = ...)`
                // `1` in `({ 1: b } = ...)`
                if (bindingElement.Name() != null)
                {
                    var propertyName = bindingElement.Name();
                    if (IsComputedPropertyName(propertyName) && IsStringOrNumericLiteralLike(propertyName.Expression()))
                    {
                        return propertyName.Expression();
                    }
                    return propertyName;
                }
                break;
            case Kind.SpreadAssignment:
                // `a` in `({ ...a } = ...)`
                return bindingElement.Name();
        }

        var target = GetTargetOfBindingOrAssignmentElement(bindingElement);
        if (target != null && IsPropertyName(target))
        {
            return target;
        }
        return null;
    }

    public static Node GetTargetOfBindingOrAssignmentElement(Node bindingElement) =>
        throw new NotImplementedException("port: ast/utilities.go:GetTargetOfBindingOrAssignmentElement");

    public static bool NodeIsMissing(Node node)
    {
        return node == null || node.Loc.Pos == node.Loc.End && node.Loc.Pos >= 0 && node.Kind != Kind.EndOfFile;
    }

    // Determines if a node is present
    public static bool NodeIsPresent(Node node)
    {
        return !NodeIsMissing(node);
    }

    public static bool IsTypeNodeKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.ObjectKeyword:
            case Kind.BooleanKeyword:
            case Kind.StringKeyword:
            case Kind.SymbolKeyword:
            case Kind.VoidKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NeverKeyword:
            case Kind.IntrinsicKeyword:
            case Kind.JSDocAllType:
            case Kind.JSDocNullableType:
            case Kind.JSDocNonNullableType:
            case Kind.JSDocOptionalType:
            case Kind.JSDocVariadicType:
                return true;
        }
        return kind >= Kind.FirstTypeNode && kind <= Kind.LastTypeNode;
    }

    public static bool IsTypeNode(Node node)
    {
        return IsTypeNodeKind(node.Kind);
    }
}
