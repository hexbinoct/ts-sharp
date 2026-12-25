// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/symbol_display.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Checking;
using TsSharp.Collections;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.LanguageServices.LsUtil;

public enum ScriptElementKind : byte
{
    Unknown,
    Warning,
    // predefined type (void) or keyword (class)
    Keyword,
    // top level script node
    ScriptElement,
    // module foo {}
    ModuleElement,
    // class X {}
    ClassElement,
    // var x = class X {}
    LocalClassElement,
    // interface Y {}
    InterfaceElement,
    // type T = ...
    TypeElement,
    // enum E {}
    EnumElement,
    EnumMemberElement,
    // Inside module and script only.
    // const v = ...
    VariableElement,
    // Inside function.
    LocalVariableElement,
    // using foo = ...
    VariableUsingElement,
    // await using foo = ...
    VariableAwaitUsingElement,
    // Inside module and script only.
    // function f() {}
    FunctionElement,
    // Inside function.
    LocalFunctionElement,
    // class X { [public|private]* foo() {} }
    MemberFunctionElement,
    // class X { [public|private]* [get|set] foo:number; }
    MemberGetAccessorElement,
    MemberSetAccessorElement,
    // class X { [public|private]* foo:number; }
    // interface Y { foo:number; }
    MemberVariableElement,
    // class X { [public|private]* accessor foo: number; }
    MemberAccessorVariableElement,
    // class X { constructor() { } }
    // class X { static { } }
    ConstructorImplementationElement,
    // interface Y { ():number; }
    CallSignatureElement,
    // interface Y { []:number; }
    IndexSignatureElement,
    // interface Y { new():Y; }
    ConstructSignatureElement,
    // function foo(*Y*: string)
    ParameterElement,
    TypeParameterElement,
    PrimitiveType,
    Label,
    Alias,
    ConstElement,
    LetElement,
    Directory,
    ExternalModuleName,
    // String literal
    String,
    // Jsdoc @link: in `{@link C link text}`, the before and after text "{@link " and "}"
    Link,
    // Jsdoc @link: in `{@link C link text}`, the entity name "C"
    LinkName,
    // Jsdoc @link: in `{@link C link text}`, the link text "link text"
    LinkText,
}

[Flags]
public enum ScriptElementKindModifier : uint
{
    None = 0,
    Public = 1 << 1,
    Private = 1 << 2,
    Protected = 1 << 3,
    Exported = 1 << 4,
    Ambient = 1 << 5,
    Static = 1 << 6,
    Abstract = 1 << 7,
    Optional = 1 << 8,
    Deprecated = 1 << 9,
    Dts = 1 << 10,
    Ts = 1 << 11,
    Tsx = 1 << 12,
    Js = 1 << 13,
    Jsx = 1 << 14,
    Json = 1 << 15,
    Dmts = 1 << 16,
    Mts = 1 << 17,
    Mjs = 1 << 18,
    Dcts = 1 << 19,
    Cts = 1 << 20,
    Cjs = 1 << 21,

    /// <summary>Go: <c>FileExtensionKindModifiers</c>.</summary>
    FileExtensions = Dts | Ts | Tsx | Js | Jsx | Json | Dmts | Mts | Mjs | Dcts | Cts | Cjs,
}

public static partial class LsUtilities
{
    private static readonly (ScriptElementKindModifier flag, string name)[] scriptElementKindModifierNames =
    [
        (ScriptElementKindModifier.Public, "public"),
        (ScriptElementKindModifier.Private, "private"),
        (ScriptElementKindModifier.Protected, "protected"),
        (ScriptElementKindModifier.Exported, "export"),
        (ScriptElementKindModifier.Ambient, "declare"),
        (ScriptElementKindModifier.Static, "static"),
        (ScriptElementKindModifier.Abstract, "abstract"),
        (ScriptElementKindModifier.Optional, "optional"),
        (ScriptElementKindModifier.Deprecated, "deprecated"),
        (ScriptElementKindModifier.Dts, ".d.ts"),
        (ScriptElementKindModifier.Ts, ".ts"),
        (ScriptElementKindModifier.Tsx, ".tsx"),
        (ScriptElementKindModifier.Js, ".js"),
        (ScriptElementKindModifier.Jsx, ".jsx"),
        (ScriptElementKindModifier.Json, ".json"),
        (ScriptElementKindModifier.Dmts, ".d.mts"),
        (ScriptElementKindModifier.Mts, ".mts"),
        (ScriptElementKindModifier.Mjs, ".mjs"),
        (ScriptElementKindModifier.Dcts, ".d.cts"),
        (ScriptElementKindModifier.Cts, ".cts"),
        (ScriptElementKindModifier.Cjs, ".cjs"),
    ];

    /// <summary>The names of the modifiers. Go: the method <c>Strings</c>.</summary>
    public static Set<string> Strings(this ScriptElementKindModifier m)
    {
        var result = new Set<string>();
        foreach (var (flag, name) in scriptElementKindModifierNames)
        {
            if ((m & flag) != 0)
            {
                result.Add(name);
            }
        }
        return result;
    }

    public static ScriptElementKind GetSymbolKind(Checker typeChecker, Symbol symbol, Node location)
    {
        var result = getSymbolKindOfConstructorPropertyMethodAccessorFunctionOrVar(typeChecker, symbol, location);
        if (result != ScriptElementKind.Unknown)
        {
            return result;
        }
        var flags = symbol.CombinedLocalAndExportSymbolFlags();
        if ((flags & SymbolFlags.Class) != 0)
        {
            return GetDeclarationOfKind(symbol, Kind.ClassExpression) != null
                ? ScriptElementKind.LocalClassElement
                : ScriptElementKind.ClassElement;
        }
        if ((flags & SymbolFlags.Enum) != 0)
        {
            return ScriptElementKind.EnumElement;
        }
        if ((flags & SymbolFlags.TypeAlias) != 0)
        {
            return ScriptElementKind.TypeElement;
        }
        if ((flags & SymbolFlags.Interface) != 0)
        {
            return ScriptElementKind.InterfaceElement;
        }
        if ((flags & SymbolFlags.TypeParameter) != 0)
        {
            return ScriptElementKind.TypeParameterElement;
        }
        if ((flags & SymbolFlags.EnumMember) != 0)
        {
            return ScriptElementKind.EnumMemberElement;
        }
        if ((flags & SymbolFlags.Alias) != 0)
        {
            return ScriptElementKind.Alias;
        }
        if ((flags & SymbolFlags.Module) != 0)
        {
            return ScriptElementKind.ModuleElement;
        }

        return ScriptElementKind.Unknown;
    }

    private static ScriptElementKind getSymbolKindOfConstructorPropertyMethodAccessorFunctionOrVar(Checker typeChecker, Symbol symbol, Node location)
    {
        Symbol[] roots = typeChecker != null ? typeChecker.GetRootSymbols(symbol) : [symbol];

        // If this is a method from a mapped type, leave as a method so long as it still has a call signature, as opposed to e.g.
        // `{ [K in keyof I]: number }`.
        if (roots is [var root] &&
            (root.Flags() & SymbolFlags.Method) != 0 &&
            (typeChecker == null || typeChecker.GetCallSignatures(typeChecker.GetNonNullableType(typeChecker.GetTypeOfSymbolAtLocation(symbol, location))) is { Length: > 0 }))
        {
            return ScriptElementKind.MemberFunctionElement;
        }

        if (typeChecker != null)
        {
            if (typeChecker.IsUndefinedSymbol(symbol))
            {
                return ScriptElementKind.VariableElement;
            }
            if (typeChecker.IsArgumentsSymbol(symbol))
            {
                return ScriptElementKind.LocalVariableElement;
            }
            if (location.Kind == Kind.ThisKeyword && IsExpression(location) ||
                IsThisInTypeQuery(location))
            {
                return ScriptElementKind.ParameterElement;
            }
        }

        var flags = symbol.CombinedLocalAndExportSymbolFlags();
        if ((flags & SymbolFlags.Variable) != 0)
        {
            if (isFirstDeclarationOfSymbolParameter(symbol))
            {
                return ScriptElementKind.ParameterElement;
            }
            var valueDeclaration = symbol.ValueDeclaration();
            if (valueDeclaration != null)
            {
                if (IsVarConst(valueDeclaration))
                {
                    return ScriptElementKind.ConstElement;
                }
                if (IsVarUsing(valueDeclaration))
                {
                    return ScriptElementKind.VariableUsingElement;
                }
                if (IsVarAwaitUsing(valueDeclaration))
                {
                    return ScriptElementKind.VariableAwaitUsingElement;
                }
            }
            if (CoreUtil.Some(symbol.Declarations(), IsLet))
            {
                return ScriptElementKind.LetElement;
            }
            return isLocalVariableOrFunction(symbol) ? ScriptElementKind.LocalVariableElement : ScriptElementKind.VariableElement;
        }
        if ((flags & SymbolFlags.Function) != 0)
        {
            return isLocalVariableOrFunction(symbol) ? ScriptElementKind.LocalFunctionElement : ScriptElementKind.FunctionElement;
        }
        // FIXME: getter and setter use the same symbol. And it is rare to use only setter without getter, so in most cases the symbol always has getter flag.
        // So, even when the location is just on the declaration of setter, this function returns getter.
        if ((flags & SymbolFlags.GetAccessor) != 0)
        {
            return ScriptElementKind.MemberGetAccessorElement;
        }
        if ((flags & SymbolFlags.SetAccessor) != 0)
        {
            return ScriptElementKind.MemberSetAccessorElement;
        }
        if ((flags & SymbolFlags.Method) != 0)
        {
            return ScriptElementKind.MemberFunctionElement;
        }
        if ((flags & SymbolFlags.Constructor) != 0)
        {
            return ScriptElementKind.ConstructorImplementationElement;
        }
        if ((flags & SymbolFlags.Signature) != 0)
        {
            return ScriptElementKind.IndexSignatureElement;
        }

        if ((flags & SymbolFlags.Property) != 0)
        {
            if (typeChecker != null && (flags & SymbolFlags.Transient) != 0 && (symbol.CheckFlags() & CheckFlags.Synthetic) != 0)
            {
                // If union property is result of union of non method (property/accessors/variables), it is labeled as property
                foreach (var rootSymbol in roots)
                {
                    if ((rootSymbol.Flags() & (SymbolFlags.PropertyOrAccessor | SymbolFlags.Variable)) != 0)
                    {
                        return ScriptElementKind.MemberVariableElement;
                    }
                }
                // If this was union of all methods,
                // make sure it has call signatures before we can label it as method.
                var typeOfUnionProperty = typeChecker.GetTypeOfSymbolAtLocation(symbol, location);
                if (typeChecker.GetCallSignatures(typeOfUnionProperty) is { Length: > 0 })
                {
                    return ScriptElementKind.MemberFunctionElement;
                }
            }

            return ScriptElementKind.MemberVariableElement;
        }

        return ScriptElementKind.Unknown;
    }

    private static bool isFirstDeclarationOfSymbolParameter(Symbol symbol)
    {
        // Go: ast.FindAncestorOrQuit
        for (var n = symbol.Declarations() is [var first, ..] ? first : null; n != null; n = n.Parent)
        {
            if (IsParameterDeclaration(n))
            {
                return true;
            }
            if (!(IsBindingElement(n) || IsObjectBindingPattern(n) || IsArrayBindingPattern(n)))
            {
                return false;
            }
        }
        return false;
    }

    private static bool isLocalVariableOrFunction(Symbol symbol)
    {
        if (symbol.Parent() != null)
        {
            return false; // This is exported symbol
        }

        foreach (var decl in symbol.Declarations())
        {
            // Function expressions are local
            if (decl.Kind == Kind.FunctionExpression)
            {
                return true;
            }

            if (decl.Kind != Kind.VariableDeclaration && decl.Kind != Kind.FunctionDeclaration)
            {
                continue;
            }

            // If the parent is not source file or module block, it is a local variable.
            var parent = decl.Parent;
            for (; !IsFunctionBlock(parent); parent = parent.Parent)
            {
                // Reached source file or module block
                if (parent.Kind == Kind.SourceFile || parent.Kind == Kind.ModuleBlock)
                {
                    break;
                }
            }

            if (IsFunctionBlock(parent))
            {
                // Parent is in function block.
                return true;
            }
        }
        return false;
    }

    public static ScriptElementKindModifier GetSymbolModifiers(Checker typeChecker, Symbol symbol)
    {
        if (symbol == null)
        {
            return ScriptElementKindModifier.None;
        }

        var modifiers = getNormalizedSymbolModifiers(typeChecker, symbol);
        if ((symbol.Flags() & SymbolFlags.Alias) != 0 && typeChecker != null)
        {
            var resolvedSymbol = typeChecker.GetAliasedSymbol(symbol);
            if (resolvedSymbol != symbol)
            {
                modifiers |= getNormalizedSymbolModifiers(typeChecker, resolvedSymbol);
            }
        }
        if ((symbol.Flags() & SymbolFlags.Optional) != 0)
        {
            modifiers |= ScriptElementKindModifier.Optional;
        }

        return modifiers;
    }

    private static ScriptElementKindModifier getNormalizedSymbolModifiers(Checker typeChecker, Symbol symbol)
    {
        if (symbol.Declarations() is not [var declaration, .. var declarations])
        {
            return ScriptElementKindModifier.None;
        }
        // omit deprecated flag if some declarations are not deprecated
        var excludeFlags = declarations.Length > 0 &&
            isDeprecatedDeclaration(typeChecker, declaration) && // !!! include jsdoc node flags
            CoreUtil.Some(declarations, d => !isDeprecatedDeclaration(typeChecker, d))
                ? ModifierFlags.Deprecated
                : ModifierFlags.None;
        return getNodeModifiers(typeChecker, declaration, excludeFlags);
    }

    private static bool isDeprecatedDeclaration(Checker typeChecker, Node declaration) =>
        typeChecker != null ? typeChecker.IsDeprecatedDeclaration(declaration) : IsDeprecatedDeclaration(declaration);

    private static ScriptElementKindModifier getNodeModifiers(Checker typeChecker, Node node, ModifierFlags excludeFlags)
    {
        var result = ScriptElementKindModifier.None;
        var flags = ModifierFlags.None;
        if (IsDeclaration(node))
        {
            flags = GetCombinedModifierFlags(node);
            if (isDeprecatedDeclaration(typeChecker, node))
            {
                flags |= ModifierFlags.Deprecated;
            }
            flags &= ~excludeFlags;
        }

        if ((flags & ModifierFlags.Private) != 0)
        {
            result |= ScriptElementKindModifier.Private;
        }
        if ((flags & ModifierFlags.Protected) != 0)
        {
            result |= ScriptElementKindModifier.Protected;
        }
        if ((flags & ModifierFlags.Public) != 0)
        {
            result |= ScriptElementKindModifier.Public;
        }
        if ((flags & ModifierFlags.Static) != 0)
        {
            result |= ScriptElementKindModifier.Static;
        }
        if ((flags & ModifierFlags.Abstract) != 0)
        {
            result |= ScriptElementKindModifier.Abstract;
        }
        if ((flags & ModifierFlags.Export) != 0)
        {
            result |= ScriptElementKindModifier.Exported;
        }
        if ((flags & ModifierFlags.Deprecated) != 0)
        {
            result |= ScriptElementKindModifier.Deprecated;
        }
        if ((flags & ModifierFlags.Ambient) != 0)
        {
            result |= ScriptElementKindModifier.Ambient;
        }
        if ((node.Flags & NodeFlags.Ambient) != 0)
        {
            result |= ScriptElementKindModifier.Ambient;
        }
        if (node.Kind == Kind.ExportAssignment)
        {
            result |= ScriptElementKindModifier.Exported;
        }

        return result;
    }
}
