// Ported from TypeScript v7.1.2: tsc/internal/ls/symbols.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Only what callhierarchy.go uses. The rest is lane M8 L4's.
#nullable disable
using TsSharp.Ast;
using TsSharp.Lsp.LsProto;
using static TsSharp.Ast.AstUtil;
using Kind = TsSharp.Ast.Kind;
using SymbolKind = TsSharp.Lsp.LsProto.SymbolKind;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    internal static SymbolKind getSymbolKindFromNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.SourceFile:
                return IsExternalModule(node.AsSourceFile()) ? SymbolKind.Module : SymbolKind.File;
            case Kind.ModuleDeclaration:
                return SymbolKind.Namespace;
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return SymbolKind.Class;
            case Kind.InterfaceDeclaration:
                return SymbolKind.Interface;
            case Kind.TypeAliasDeclaration:
            case Kind.JSDocTypedefTag:
            case Kind.JSDocCallbackTag:
                return SymbolKind.Class;
            case Kind.EnumDeclaration:
                return SymbolKind.Enum;
            case Kind.VariableDeclaration:
                return SymbolKind.Variable;
            case Kind.ArrowFunction:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
                return SymbolKind.Function;
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return SymbolKind.Property;
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                return SymbolKind.Method;
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.SpreadAssignment:
            case Kind.IndexSignature:
                return SymbolKind.Property;
            case Kind.CallSignature:
                return SymbolKind.Method;
            case Kind.ConstructSignature:
                return SymbolKind.Constructor;
            case Kind.Constructor:
            case Kind.ClassStaticBlockDeclaration:
                return SymbolKind.Constructor;
            case Kind.TypeParameter:
                return SymbolKind.TypeParameter;
            case Kind.EnumMember:
                return SymbolKind.EnumMember;
            case Kind.Parameter:
                return HasSyntacticModifier(node, ModifierFlags.ParameterPropertyModifier) ? SymbolKind.Property : SymbolKind.Variable;
            case Kind.BinaryExpression:
            case Kind.CallExpression:
                return GetAssignmentDeclarationKind(node) is JSDeclarationKind.ThisProperty or JSDeclarationKind.Property or JSDeclarationKind.ObjectDefinePropertyValue
                    ? SymbolKind.Property
                    : SymbolKind.Variable;
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
                // String literals used as property names (e.g., in Object.defineProperty)
                return SymbolKind.Property;
        }
        return SymbolKind.Variable;
    }
}
