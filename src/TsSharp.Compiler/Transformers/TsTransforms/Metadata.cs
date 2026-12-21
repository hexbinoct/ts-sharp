// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/metadata.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Printing;
using static TsSharp.Ast.SubtreeFacts;

namespace TsSharp.Transformers.TsTransforms;

public sealed partial class MetadataTransformer : Transformer
{
    internal const bool USE_NEW_TYPE_METADATA_FORMAT = false;

    internal bool legacyDecorators;
    internal EmitResolver resolver;

    internal metadataSerializer serializer;
    internal ScriptTarget languageVersion;
    internal bool strictNullChecks;
    internal Node parent;
    internal Node currentLexicalScope;
}

public static partial class TsTransformsUtil
{
    public static Transformer NewMetadataTransformer(TransformOptions opt)
    {
        var tx = new MetadataTransformer
        {
            legacyDecorators = opt.CompilerOptions.ExperimentalDecorators.IsTrue(),
            resolver = opt.EmitResolver,
            languageVersion = opt.CompilerOptions.GetEmitScriptTarget(),
            strictNullChecks = opt.CompilerOptions.GetStrictOptionValue(opt.CompilerOptions.StrictNullChecks),
        };
        return tx.NewTransformer(tx.visit, opt.Context);
    }
}

public sealed partial class MetadataTransformer
{
    internal Node visit(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeContainsDecorators) == 0)
        {
            return node;
        }

        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
                return visitClassDeclaration(node.AsClassDeclaration());
            case Kind.ClassExpression:
                return visitClassExpression(node.AsClassExpression());
            case Kind.ObjectLiteralExpression:
                return visitObjectLiteralExpression(node);
            case Kind.PropertyDeclaration:
                return visitPropertyDeclaration(node.AsPropertyDeclaration());
            case Kind.MethodDeclaration:
                return visitMethodDeclaration(node.AsMethodDeclaration());
            case Kind.SetAccessor:
                return visitSetAccessor(node.AsSetAccessorDeclaration());
            case Kind.GetAccessor:
                return visitGetAccessor(node.AsGetAccessorDeclaration());
            case Kind.SourceFile:
                parent = null;
                currentLexicalScope = node;
                try
                {
                    serializer = TsTransformsUtil.newMetadataSerializer(resolver, Factory(), EmitContext(), languageVersion, strictNullChecks);
                    var updated = Visitor().VisitEachChild(node);
                    EmitContext().AddEmitHelper(updated, EmitContext().ReadEmitHelpers());
                    return updated;
                }
                finally
                {
                    setCurrentLexicalScope(null);
                    setParent(null);
                }
            case Kind.ModuleBlock:
            case Kind.Block:
            case Kind.CaseBlock:
            {
                var oldScope = currentLexicalScope;
                currentLexicalScope = node;
                try
                {
                    return Visitor().VisitEachChild(node);
                }
                finally
                {
                    setCurrentLexicalScope(oldScope);
                }
            }
            default:
                return Visitor().VisitEachChild(node);
        }
    }

    internal void setParent(Node node)
    {
        parent = node;
    }

    internal void setCurrentLexicalScope(Node node)
    {
        currentLexicalScope = node;
    }

    internal Node visitObjectLiteralExpression(Node node)
    {
        var oldParent = parent;
        parent = node;
        try
        {
            return Visitor().VisitEachChild(node);
        }
        finally
        {
            setParent(oldParent);
        }
    }

    internal Node visitClassExpression(ClassExpression node)
    {
        var oldParent = parent;
        parent = node.AsNode();
        try
        {
            if (!AstUtil.ClassOrConstructorParameterIsDecorated(legacyDecorators, node.AsNode()))
            {
                return Visitor().VisitEachChild(node.AsNode());
            }
            var modifiers = injectClassTypeMetadata(Visitor().VisitModifiers(node.Modifiers()), node.AsNode());
            return Factory().UpdateClassExpression(
                node,
                modifiers,
                Visitor().VisitNode(node.Name()),
                Visitor().VisitNodes(node.TypeParameters),
                Visitor().VisitNodes(node.HeritageClauses),
                Visitor().VisitNodes(node.Members));
        }
        finally
        {
            setParent(oldParent);
        }
    }

    internal Node visitClassDeclaration(ClassDeclaration node)
    {
        var oldParent = parent;
        parent = node.AsNode();
        try
        {
            if (!AstUtil.ClassOrConstructorParameterIsDecorated(legacyDecorators, node.AsNode()))
            {
                return Visitor().VisitEachChild(node.AsNode());
            }
            var modifiers = injectClassTypeMetadata(Visitor().VisitModifiers(node.Modifiers()), node.AsNode());
            return Factory().UpdateClassDeclaration(
                node,
                modifiers,
                Visitor().VisitNode(node.Name()),
                Visitor().VisitNodes(node.TypeParameters),
                Visitor().VisitNodes(node.HeritageClauses),
                Visitor().VisitNodes(node.Members));
        }
        finally
        {
            setParent(oldParent);
        }
    }

    internal Node visitPropertyDeclaration(PropertyDeclaration node)
    {
        if (!AstUtil.HasDecorators(node.AsNode()))
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var modifiers = injectClassElementTypeMetadata(Visitor().VisitModifiers(node.Modifiers()), node.AsNode(), parent);
        return Factory().UpdatePropertyDeclaration(
            node,
            modifiers,
            Visitor().VisitNode(node.Name()),
            Visitor().VisitNode(node.PostfixToken),
            Visitor().VisitNode(node.Type),
            Visitor().VisitNode(node.Initializer));
    }

    internal Node visitMethodDeclaration(MethodDeclaration node)
    {
        if (!AstUtil.HasDecorators(node.AsNode()) && (TsTransformsUtil.getDecoratorsOfParameters(node.AsNode())?.Length ?? 0) == 0)
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var modifiers = injectClassElementTypeMetadata(Visitor().VisitModifiers(node.Modifiers()), node.AsNode(), parent);
        return Factory().UpdateMethodDeclaration(
            node,
            modifiers,
            Visitor().VisitNode(node.AsteriskToken),
            Visitor().VisitNode(node.Name()),
            Visitor().VisitNode(node.PostfixToken),
            Visitor().VisitNodes(node.TypeParameters),
            Visitor().VisitNodes(node.Parameters),
            Visitor().VisitNode(node.Type),
            Visitor().VisitNode(node.FullSignature),
            Visitor().VisitNode(node.Body));
    }

    internal Node visitSetAccessor(SetAccessorDeclaration node)
    {
        if (!AstUtil.HasDecorators(node.AsNode()) && (TsTransformsUtil.getDecoratorsOfParameters(node.AsNode())?.Length ?? 0) == 0)
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var modifiers = injectClassElementTypeMetadata(Visitor().VisitModifiers(node.Modifiers()), node.AsNode(), parent);
        return Factory().UpdateSetAccessorDeclaration(
            node,
            modifiers,
            Visitor().VisitNode(node.Name()),
            Visitor().VisitNodes(node.TypeParameters),
            Visitor().VisitNodes(node.Parameters),
            Visitor().VisitNode(node.Type),
            Visitor().VisitNode(node.FullSignature),
            Visitor().VisitNode(node.Body));
    }

    internal Node visitGetAccessor(GetAccessorDeclaration node)
    {
        if (!AstUtil.HasDecorators(node.AsNode()))
        {
            return Visitor().VisitEachChild(node.AsNode());
        }

        var modifiers = injectClassElementTypeMetadata(Visitor().VisitModifiers(node.Modifiers()), node.AsNode(), parent);
        return Factory().UpdateGetAccessorDeclaration(
            node,
            modifiers,
            Visitor().VisitNode(node.Name()),
            Visitor().VisitNodes(node.TypeParameters),
            Visitor().VisitNodes(node.Parameters),
            Visitor().VisitNode(node.Type),
            Visitor().VisitNode(node.FullSignature),
            Visitor().VisitNode(node.Body));
    }

    internal ModifierList injectClassTypeMetadata(ModifierList list, Node node)
    {
        var metadata = getTypeMetadata(node, node);
        if (metadata != null && metadata.Count > 0)
        {
            Node[] originalNodes = null;
            if (list != null)
            {
                originalNodes = list.Nodes;
            }
            if (originalNodes == null || originalNodes.Length == 0)
            {
                var res = Factory().NewModifierList(metadata.ToArray());
                if (list != null)
                {
                    res.Loc = list.Loc;
                }
                return res;
            }
            var modifiersArray = new List<Node>();
            if (AstUtil.IsModifier(originalNodes[0]) && (originalNodes[0].Kind == Kind.DefaultKeyword || originalNodes[0].Kind == Kind.ExportKeyword))
            {
                modifiersArray.Add(originalNodes[0]);
                if (originalNodes.Length > 1 && (originalNodes[1].Kind == Kind.DefaultKeyword || originalNodes[1].Kind == Kind.ExportKeyword))
                {
                    modifiersArray.Add(originalNodes[1]);
                }
            }
            var restStart = modifiersArray.Count;
            var decos = CoreUtil.Filter(originalNodes, AstUtil.IsDecorator);
            modifiersArray.AddRange(decos);
            modifiersArray.AddRange(metadata);
            var otherModifiers = CoreUtil.Filter(originalNodes[restStart..], AstUtil.IsModifier);
            modifiersArray.AddRange(otherModifiers);
            var result = Factory().NewModifierList(modifiersArray.ToArray());
            result.Loc = list.Loc;
            return result;
        }
        return list;
    }

    internal ModifierList injectClassElementTypeMetadata(ModifierList list, Node node, Node container)
    {
        if (!AstUtil.IsClassLike(container))
        {
            return list;
        }
        if (!AstUtil.ClassElementOrClassElementParameterIsDecorated(legacyDecorators, node, container))
        {
            return list;
        }
        var metadata = getTypeMetadata(node, container);
        if (metadata != null && metadata.Count > 0)
        {
            Node[] originalNodes = null;
            if (list != null)
            {
                originalNodes = list.Nodes;
            }
            if (originalNodes == null || originalNodes.Length == 0)
            {
                var res = Factory().NewModifierList(metadata.ToArray());
                if (list != null)
                {
                    res.Loc = list.Loc;
                }
                return res;
            }
            var modifiersArray = new List<Node>();
            var decos = CoreUtil.Filter(originalNodes, AstUtil.IsDecorator);
            modifiersArray.AddRange(decos);
            modifiersArray.AddRange(metadata);
            var modifiers = CoreUtil.Filter(originalNodes, AstUtil.IsModifier);
            modifiersArray.AddRange(modifiers);
            var result = Factory().NewModifierList(modifiersArray.ToArray());
            result.Loc = list.Loc;
            return result;
        }
        return list;
    }

    /// <summary>
    /// Gets optional type metadata for a declaration.
    ///
    /// @param node The declaration node.
    /// </summary>
    internal List<Node> getTypeMetadata(Node node, Node container)
    {
        // Decorator metadata is not yet supported for ES decorators.
        if (!legacyDecorators)
        {
            return null;
        }
#pragma warning disable CS0162 // Unreachable code: Go branches on the USE_NEW_TYPE_METADATA_FORMAT constant
        if (USE_NEW_TYPE_METADATA_FORMAT)
        {
            return getNewTypeMetadata(node, container);
        }
        return getOldTypeMetadata(node, container);
#pragma warning restore CS0162
    }

    internal List<Node> getOldTypeMetadata(Node node, Node container)
    {
        List<Node> decorators = null;
        if (shouldAddTypeMetadata(node))
        {
            var typeMetadata = Factory().NewMetadataHelper("design:type", serializer.SerializeTypeOfNode(new metadataSerializerContext { currentLexicalScope = currentLexicalScope, currentNameScope = container }, node, container));
            decorators ??= new List<Node>();
            decorators.Add(Factory().NewDecorator(typeMetadata));
        }
        if (shouldAddParamTypesMetadata(node))
        {
            var paramTypesMetadata = Factory().NewMetadataHelper("design:paramtypes", serializer.SerializeParameterTypesOfNode(new metadataSerializerContext { currentLexicalScope = currentLexicalScope, currentNameScope = container }, node, container));
            decorators ??= new List<Node>();
            decorators.Add(Factory().NewDecorator(paramTypesMetadata));
        }
        if (shouldAddReturnTypeMetadata(node))
        {
            var returnTypeMetadata = Factory().NewMetadataHelper("design:returntype", serializer.SerializeReturnTypeOfNode(new metadataSerializerContext { currentLexicalScope = currentLexicalScope, currentNameScope = container }, node));
            decorators ??= new List<Node>();
            decorators.Add(Factory().NewDecorator(returnTypeMetadata));
        }
        return decorators;
    }

    internal List<Node> getNewTypeMetadata(Node node, Node container)
    {
        List<Node> properties = null;
        if (shouldAddTypeMetadata(node))
        {
            properties ??= new List<Node>();
            properties.Add(Factory().NewPropertyAssignment(
                null,
                Factory().NewIdentifier("type"),
                null,
                null,
                Factory().NewArrowFunction(
                    null,
                    null,
                    Factory().NewNodeList([]),
                    null,
                    null,
                    Factory().NewToken(Kind.EqualsGreaterThanToken),
                    serializer.SerializeTypeOfNode(new metadataSerializerContext { currentLexicalScope = currentLexicalScope, currentNameScope = container }, node, container))));
        }
        if (shouldAddParamTypesMetadata(node))
        {
            properties ??= new List<Node>();
            properties.Add(Factory().NewPropertyAssignment(
                null,
                Factory().NewIdentifier("paramTypes"),
                null,
                null,
                Factory().NewArrowFunction(
                    null,
                    null,
                    Factory().NewNodeList([]),
                    null,
                    null,
                    Factory().NewToken(Kind.EqualsGreaterThanToken),
                    serializer.SerializeParameterTypesOfNode(new metadataSerializerContext { currentLexicalScope = currentLexicalScope, currentNameScope = container }, node, container))));
        }
        if (shouldAddReturnTypeMetadata(node))
        {
            properties ??= new List<Node>();
            properties.Add(Factory().NewPropertyAssignment(
                null,
                Factory().NewIdentifier("returnType"),
                null,
                null,
                Factory().NewArrowFunction(
                    null,
                    null,
                    Factory().NewNodeList([]),
                    null,
                    null,
                    Factory().NewToken(Kind.EqualsGreaterThanToken),
                    serializer.SerializeReturnTypeOfNode(new metadataSerializerContext { currentLexicalScope = currentLexicalScope, currentNameScope = container }, node))));
        }
        if (properties != null && properties.Count > 0)
        {
            var typeInfoMetadata = Factory().NewMetadataHelper("design:typeinfo", Factory().NewObjectLiteralExpression(Factory().NewNodeList(properties.ToArray()), true));
            return [Factory().NewDecorator(typeInfoMetadata)];
        }
        return null;
    }

    /// <summary>
    /// Determines whether to emit the "design:type" metadata based on the node's kind.
    /// The caller should have already tested whether the node has decorators and whether the
    /// emitDecoratorMetadata compiler option is set.
    ///
    /// @param node The node to test.
    /// </summary>
    internal bool shouldAddTypeMetadata(Node node)
    {
        switch (node.Kind)
        {
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.PropertyDeclaration:
                return true;
        }
        return false;
    }

    /// <summary>
    /// Determines whether to emit the "design:returntype" metadata based on the node's kind.
    /// The caller should have already tested whether the node has decorators and whether the
    /// emitDecoratorMetadata compiler option is set.
    ///
    /// @param node The node to test.
    /// </summary>
    internal bool shouldAddReturnTypeMetadata(Node node)
    {
        return node.Kind == Kind.MethodDeclaration;
    }

    /// <summary>
    /// Determines whether to emit the "design:paramtypes" metadata based on the node's kind.
    /// The caller should have already tested whether the node has decorators and whether the
    /// emitDecoratorMetadata compiler option is set.
    ///
    /// @param node The node to test.
    /// </summary>
    internal bool shouldAddParamTypesMetadata(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                return AstUtil.GetFirstConstructorWithBody(node) != null;
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return true;
        }
        return false;
    }
}
