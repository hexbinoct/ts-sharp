// Ported from TypeScript v7.1.2: tsc/internal/transformers/declarations/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;

namespace TsSharp.Transformers.Declarations;

public static partial class DeclarationsUtil
{
    internal static bool needsScopeMarker(Node result)
    {
        return !AstUtil.IsAnyImportOrReExport(result) && !AstUtil.IsExportAssignment(result) && !AstUtil.HasSyntacticModifier(result, ModifierFlags.Export) && !AstUtil.IsAmbientModule(result);
    }

    internal static bool canHaveLiteralInitializer(EmitResolver resolver, Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
                return resolver.GetEffectiveDeclarationFlags(node, ModifierFlags.Private) == 0;
            case Kind.Parameter:
            case Kind.VariableDeclaration:
                return true;
        }
        return false;
    }

    internal static bool canProduceDiagnostics(Node node)
    {
        return AstUtil.IsVariableDeclaration(node) ||
            AstUtil.IsPropertyDeclaration(node) ||
            AstUtil.IsPropertySignatureDeclaration(node) ||
            AstUtil.IsBindingElement(node) ||
            AstUtil.IsSetAccessorDeclaration(node) ||
            AstUtil.IsGetAccessorDeclaration(node) ||
            AstUtil.IsConstructSignatureDeclaration(node) ||
            AstUtil.IsCallSignatureDeclaration(node) ||
            AstUtil.IsMethodDeclaration(node) ||
            AstUtil.IsMethodSignatureDeclaration(node) ||
            AstUtil.IsFunctionDeclaration(node) ||
            AstUtil.IsParameterDeclaration(node) ||
            AstUtil.IsTypeParameterDeclaration(node) ||
            AstUtil.IsExpressionWithTypeArguments(node) ||
            (AstUtil.IsTypeReferenceNode(node) &&
                AstUtil.IsHeritageClause(node.Parent) &&
                !AstUtil.IsClassExpression(node.Parent.Parent)) ||
            AstUtil.IsImportEqualsDeclaration(node) ||
            AstUtil.IsTypeAliasDeclaration(node) ||
            AstUtil.IsJSTypeAliasDeclaration(node) ||
            AstUtil.IsConstructorDeclaration(node) ||
            AstUtil.IsIndexSignatureDeclaration(node) ||
            AstUtil.IsPropertyAccessExpression(node) ||
            AstUtil.IsElementAccessExpression(node) ||
            AstUtil.IsBinaryExpression(node) ||
            AstUtil.IsCallExpression(node); // || // !!! TODO: JSDoc support
        /* ast.IsJSDocTypeAlias(node); */
    }

    internal static bool canReuseModifierNodes(ReadOnlySpan<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (AstUtil.IsModifier(node) && (node.Flags & NodeFlags.Reparsed) != 0)
            {
                return false;
            }
        }
        return true;
    }

    internal static bool isDeclarationAndNotVisible(EmitContext emitContext, EmitResolver resolver, Node node)
    {
        node = emitContext.ParseNode(node);
        switch (node.Kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.ClassDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.EnumDeclaration:
                return !resolver.IsDeclarationVisible(node);
            // The following should be doing their own visibility checks based on filtering their members
            case Kind.VariableDeclaration:
                return !getBindingNameVisible(resolver, node);
            case Kind.ImportEqualsDeclaration:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ExportDeclaration:
            case Kind.ExportAssignment:
                return false;
            case Kind.ClassStaticBlockDeclaration:
                return true;
        }
        return false;
    }

    internal static bool getBindingNameVisible(EmitResolver resolver, Node elem)
    {
        if (AstUtil.IsOmittedExpression(elem))
        {
            return false;
        }
        // TODO: parseArrayBindingElement _never_ parses out an OmittedExpression anymore, instead producing a nameless binding element
        // Audit if OmittedExpression should be removed
        if (elem.Name() == null)
        {
            return false;
        }
        if (AstUtil.IsBindingPattern(elem.Name()))
        {
            // If any child binding pattern element has been marked visible (usually by collect linked aliases), then this is visible
            foreach (var e in elem.Name().Elements())
            {
                if (getBindingNameVisible(resolver, e))
                {
                    return true;
                }
            }
            return false;
        }
        else
        {
            return resolver.IsDeclarationVisible(elem);
        }
    }

    internal static bool isEnclosingDeclaration(Node node)
    {
        return AstUtil.IsSourceFile(node) ||
            AstUtil.IsTypeAliasDeclaration(node) ||
            AstUtil.IsJSTypeAliasDeclaration(node) ||
            AstUtil.IsModuleDeclaration(node) ||
            AstUtil.IsClassDeclaration(node) ||
            AstUtil.IsInterfaceDeclaration(node) ||
            AstUtil.IsFunctionLike(node) ||
            AstUtil.IsIndexSignatureDeclaration(node) ||
            AstUtil.IsMappedTypeNode(node) ||
            AstUtil.IsVariableDeclaration(node);
    }

    internal static bool isAlwaysType(Node node)
    {
        if (node.Kind == Kind.InterfaceDeclaration)
        {
            return true;
        }
        return false;
    }

    internal static ModifierFlags maskModifierFlags(Node node, ModifierFlags modifierMask, ModifierFlags modifierAdditions)
    {
        var flags = (AstUtil.GetCombinedModifierFlags(node) & modifierMask) | modifierAdditions;
        if ((flags & ModifierFlags.Default) != 0 && (flags & ModifierFlags.Export) == 0)
        {
            // A non-exported default is a nonsequitor - we usually try to remove all export modifiers
            // from statements in ambient declarations; but a default export must retain its export modifier to be syntactically valid
            flags ^= ModifierFlags.Export;
        }
        if ((flags & ModifierFlags.Default) != 0 && (flags & ModifierFlags.Ambient) != 0)
        {
            flags ^= ModifierFlags.Ambient; // `declare` is never required alongside `default` (and would be an error if printed)
        }
        return flags;
    }

    internal static Node unwrapParenthesizedExpression(Node o)
    {
        while (o.Kind == Kind.ParenthesizedExpression)
        {
            o = o.Expression();
        }
        return o;
    }

    internal static bool isPrivateMethodTypeParameter(EmitResolver resolver, TypeParameterDeclaration node)
    {
        return node.AsNode().Parent.Kind == Kind.MethodDeclaration && resolver.GetEffectiveDeclarationFlags(node.AsNode().Parent, ModifierFlags.Private) != 0;
    }

    // Returns true if expando properties should be emitted for this function.
    // Properties are emitted if any overload in the symbol has a body (implementation).
    internal static bool shouldEmitFunctionProperties(FunctionDeclaration input)
    {
        if (input.Body != null)
        {
            return true;
        }
        return !CoreUtil.Every<Node>(input.Symbol().Declarations(), decl =>
            !AstUtil.IsFunctionDeclaration(decl) || decl.AsFunctionDeclaration().Body == null);
    }

    internal static bool isScopeMarker(Node node)
    {
        return AstUtil.IsExportAssignment(node) || AstUtil.IsExportDeclaration(node);
    }

    internal static bool hasScopeMarker(NodeList statements)
    {
        if (statements == null)
        {
            return false;
        }
        return CoreUtil.Some<Node>(statements.Nodes, isScopeMarker);
    }
}
