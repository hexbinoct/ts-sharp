// SHIM (scanner/parser lane): functions of tsc/internal/ast/utilities.go that the scanner and parser need and that
// are not on main yet. Same Go-mapped names and signatures as the real port; delete each one when the ast lane's
// Ast/Utilities*.cs lands on main (PORTING.md §5).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Core;

namespace TsSharp.Ast;

public static partial class AstUtil
{
    public static bool NodeIsMissing(Node node) =>
        node == null || node.Loc.Pos == node.Loc.End && node.Loc.Pos >= 0 && node.Kind != Kind.EndOfFile;

    public static bool NodeIsPresent(Node node) => !NodeIsMissing(node);

    public static bool PositionIsSynthesized(int pos) => pos < 0;

    public static bool IsJSDocNode(Node node) => node.Kind >= Kind.FirstJSDocNode && node.Kind <= Kind.LastJSDocNode;

    public static bool IsKeyword(Kind token) => Kind.FirstKeyword <= token && token <= Kind.LastKeyword;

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

    public static bool IsTypeNode(Node node) => IsTypeNodeKind(node.Kind);
}
