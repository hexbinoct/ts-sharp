// Ported from TypeScript v7.1.2: tsc/internal/ast/utilities.go (lines 3122-end, Go function order)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Ast;

public static partial class AstUtil
{
    public static bool ForEachChildAndJSDoc(Node node, SourceFile sourceFile, Visitor v)
    {
        if (visitNodes(v, node.JSDoc(sourceFile)))
        {
            return true;
        }
        return node.ForEachChild(v);
    }

    public static bool HasTypeArguments(Node node)
    {
        switch (node.Kind)
        {
            case Kind.CallExpression:
            case Kind.NewExpression:
            case Kind.TaggedTemplateExpression:
            case Kind.TypeReference:
            case Kind.ExpressionWithTypeArguments:
            case Kind.ImportType:
            case Kind.TypeQuery:
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
                return true;
        }
        return false;
    }

    public static bool IsTypeReferenceType(Node node) =>
        node.Kind == Kind.TypeReference || node.Kind == Kind.ExpressionWithTypeArguments;

    public static bool IsVariableLike(Node node)
    {
        switch (node.Kind)
        {
            case Kind.BindingElement:
            case Kind.EnumMember:
            case Kind.Parameter:
            case Kind.PropertyAssignment:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.ShorthandPropertyAssignment:
            case Kind.VariableDeclaration:
                return true;
        }
        return false;
    }

    public static bool HasInitializer(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.PropertyDeclaration:
            case Kind.PropertyAssignment:
            case Kind.EnumMember:
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.JsxAttribute:
                return node.Initializer() != null;
            default:
                return false;
        }
    }

    public static bool IsVariableParameterOrProperty(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.PropertySignature:
            case Kind.PropertyDeclaration:
                return true;
            default:
                return false;
        }
    }

    public static Node GetTypeAnnotationNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.PropertySignature:
            case Kind.PropertyDeclaration:
            case Kind.TypePredicate:
            case Kind.ParenthesizedType:
            case Kind.TypeOperator:
            case Kind.MappedType:
            case Kind.TypeAssertionExpression:
            case Kind.AsExpression:
            case Kind.SatisfiesExpression:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.NamedTupleMember:
            case Kind.OptionalType:
            case Kind.RestType:
            case Kind.TemplateLiteralTypeSpan:
            case Kind.JSDocTypeExpression:
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
            case Kind.JSDocNullableType:
            case Kind.JSDocNonNullableType:
            case Kind.JSDocOptionalType:
                return node.Type();
            default:
                var funcLike = node.FunctionLikeData();
                if (funcLike != null)
                {
                    return funcLike.Type;
                }
                return null;
        }
    }

    public static bool IsObjectTypeDeclaration(Node node) =>
        IsClassLike(node) || IsInterfaceDeclaration(node) || IsTypeLiteralNode(node);

    public static bool IsClassOrTypeElement(Node node) => IsClassElement(node) || IsTypeElement(node);

    public static Node GetClassExtendsHeritageElement(Node node)
    {
        var heritageElements = GetHeritageElements(node, Kind.ExtendsKeyword);
        if (heritageElements != null && heritageElements.Length > 0)
        {
            return heritageElements[0];
        }
        return null;
    }

    public static bool IsTypeKeywordToken(Node node) => node.Kind == Kind.TypeKeyword;

    // See `IsJSDocSingleCommentNode`.
    public static bool IsJSDocSingleCommentNodeList(NodeList nodeList)
    {
        if (nodeList == null || nodeList.Nodes == null || nodeList.Nodes.Length == 0)
        {
            return false;
        }
        var parent = nodeList.Nodes[0].Parent;
        if (parent == null)
        {
            return false;
        }
        return IsJSDocSingleCommentNode(parent) && nodeList == parent.CommentList();
    }

    // See `IsJSDocSingleCommentNode`.
    public static bool IsJSDocSingleCommentNodeComment(Node node)
    {
        if (node == null || node.Parent == null)
        {
            return false;
        }
        return IsJSDocSingleCommentNode(node.Parent) && node == node.Parent.CommentList().Nodes[0];
    }

    // In Strada, if a JSDoc node has a single comment, that comment is represented as a string property
    // as a simplification, and therefore that comment is not visited by `forEachChild`.
    public static bool IsJSDocSingleCommentNode(Node node) =>
        hasComment(node.Kind) && node.CommentList() != null && node.CommentList().Span.Length == 1;

    public static bool IsValidTypeOnlyAliasUseSite(Node useSite) =>
        (useSite.Flags & (NodeFlags.Ambient | NodeFlags.JSDoc)) != 0 ||
        IsPartOfTypeQuery(useSite) ||
        isIdentifierInNonEmittingHeritageClause(useSite) ||
        isPartOfPossiblyValidTypeOrAbstractComputedPropertyName(useSite) ||
        !(IsExpressionNode(useSite) || isShorthandPropertyNameUseSite(useSite));

    internal static bool isIdentifierInNonEmittingHeritageClause(Node node)
    {
        if (!IsIdentifier(node))
        {
            return false;
        }
        var parent = node.Parent;
        while (IsPropertyAccessExpression(parent) || IsExpressionWithTypeArguments(parent))
        {
            parent = parent.Parent;
        }
        return IsHeritageClause(parent) && (parent.AsHeritageClause().Token == Kind.ImplementsKeyword || IsInterfaceDeclaration(parent.Parent));
    }

    internal static bool isPartOfPossiblyValidTypeOrAbstractComputedPropertyName(Node node)
    {
        while (NodeKindIs(node, Kind.Identifier, Kind.PropertyAccessExpression))
        {
            node = node.Parent;
        }
        if (node.Kind != Kind.ComputedPropertyName)
        {
            return false;
        }
        if (HasSyntacticModifier(node.Parent, ModifierFlags.Abstract))
        {
            return true;
        }
        return NodeKindIs(node.Parent.Parent, Kind.InterfaceDeclaration, Kind.TypeLiteral);
    }

    internal static bool isShorthandPropertyNameUseSite(Node useSite) =>
        IsIdentifier(useSite) && IsShorthandPropertyAssignment(useSite.Parent) && useSite.Parent.AsShorthandPropertyAssignment().Name() == useSite;

    public static string GetPropertyNameForPropertyNameNode(Node name)
    {
        switch (name.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.JsxNamespacedName:
                return name.Text();
            case Kind.ComputedPropertyName:
                var nameExpression = name.Expression();
                if (IsStringOrNumericLiteralLike(nameExpression))
                {
                    return nameExpression.Text();
                }
                if (IsSignedNumericLiteral(nameExpression))
                {
                    var text = nameExpression.AsPrefixUnaryExpression().Operand.Text();
                    if (nameExpression.AsPrefixUnaryExpression().Operator == Kind.MinusToken)
                    {
                        text = "-" + text;
                    }
                    return text;
                }
                return InternalSymbolNameMissing;
        }
        throw new InvalidOperationException("Unhandled case in getPropertyNameForPropertyNameNode");
    }

    public static bool IsPartOfTypeOnlyImportOrExportDeclaration(Node node) =>
        FindAncestor(node, IsTypeOnlyImportOrExportDeclaration) != null;

    public static bool IsEmittableImport(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
                return node.ImportClause() != null && !node.ImportClause().IsTypeOnly();
            case Kind.ExportDeclaration:
            case Kind.ImportEqualsDeclaration:
                return !node.IsTypeOnly();
            case Kind.CallExpression:
                return IsImportCall(node);
        }
        return false;
    }

    public static bool IsResolutionModeOverrideHost(Node node)
    {
        if (node == null)
        {
            return false;
        }
        switch (node.Kind)
        {
            case Kind.ImportType:
            case Kind.ExportDeclaration:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                return true;
        }
        return false;
    }

    public static bool HasResolutionModeOverride(Node node)
    {
        if (node == null)
        {
            return false;
        }
        Node attributes = null;
        switch (node.Kind)
        {
            case Kind.ImportType:
                attributes = node.AsImportTypeNode().Attributes;
                break;
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                attributes = node.AsImportDeclaration().Attributes;
                break;
            case Kind.ExportDeclaration:
                attributes = node.AsExportDeclaration().Attributes;
                break;
        }
        if (attributes != null)
        {
            var (_, ok) = attributes.GetResolutionModeOverride(null);
            return ok;
        }
        return false;
    }

    public static bool IsStringTextContainingNode(Node node) => node.Kind == Kind.StringLiteral || IsTemplateLiteralKind(node.Kind);

    public static bool IsTemplateLiteralKind(Kind kind) => Kind.FirstTemplateToken <= kind && kind <= Kind.LastTemplateToken;

    public static bool IsTemplateLiteralToken(Node node) => IsTemplateLiteralKind(node.Kind);

    public static Node GetExternalModuleImportEqualsDeclarationExpression(Node node)
    {
        Debug.Assert(IsExternalModuleImportEqualsDeclaration(node));
        return node.AsImportEqualsDeclaration().ModuleReference.Expression();
    }

    // PERF: Go appends to a nil slice once per set flag, in the order below. We count the set flags first and fill an
    // exactly-sized array in the same order (same createModifier call order; nil when no flag is set, as in Go).
    private static readonly (ModifierFlags flag, Kind kind)[] modifierFlagKinds =
    [
        (ModifierFlags.Export, Kind.ExportKeyword),
        (ModifierFlags.Ambient, Kind.DeclareKeyword),
        (ModifierFlags.Default, Kind.DefaultKeyword),
        (ModifierFlags.Const, Kind.ConstKeyword),
        (ModifierFlags.Public, Kind.PublicKeyword),
        (ModifierFlags.Private, Kind.PrivateKeyword),
        (ModifierFlags.Protected, Kind.ProtectedKeyword),
        (ModifierFlags.Abstract, Kind.AbstractKeyword),
        (ModifierFlags.Static, Kind.StaticKeyword),
        (ModifierFlags.Override, Kind.OverrideKeyword),
        (ModifierFlags.Readonly, Kind.ReadonlyKeyword),
        (ModifierFlags.Accessor, Kind.AccessorKeyword),
        (ModifierFlags.Async, Kind.AsyncKeyword),
        (ModifierFlags.In, Kind.InKeyword),
        (ModifierFlags.Out, Kind.OutKeyword),
    ];

    public static Node[] CreateModifiersFromModifierFlags(ModifierFlags flags, Func<Kind, Node> createModifier)
    {
        ReadOnlySpan<(ModifierFlags flag, Kind kind)> table = modifierFlagKinds;
        int count = 0;
        for (int i = 0; i < table.Length; i++)
        {
            if ((flags & table[i].flag) != 0)
            {
                count++;
            }
        }
        if (count == 0)
        {
            return null;
        }
        var result = new Node[count];
        int n = 0;
        for (int i = 0; i < table.Length; i++)
        {
            if ((flags & table[i].flag) != 0)
            {
                result[n++] = createModifier(table[i].kind);
            }
        }
        return result;
    }

    public static Node GetThisParameter(Node signature)
    {
        // callback tags do not currently support this parameters
        var parameters = signature.Parameters();
        if (parameters != null && parameters.Length != 0)
        {
            var thisParameter = parameters[0];
            if (IsThisParameter(thisParameter))
            {
                return thisParameter;
            }
        }
        return null;
    }

    public static Node ReplaceModifiers(NodeFactory factory, Node node, ModifierList modifierArray)
    {
        switch (node.Kind)
        {
            case Kind.TypeParameter:
                return factory.UpdateTypeParameterDeclaration(
                    node.AsTypeParameterDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.AsTypeParameterDeclaration().Constraint,
                    node.AsTypeParameterDeclaration().Expression,
                    node.AsTypeParameterDeclaration().DefaultType);
            case Kind.Parameter:
                return factory.UpdateParameterDeclaration(
                    node.AsParameterDeclaration(),
                    modifierArray,
                    node.AsParameterDeclaration().DotDotDotToken,
                    node.Name(),
                    node.QuestionToken(),
                    node.Type(),
                    node.Initializer());
            case Kind.ConstructorType:
                return factory.UpdateConstructorTypeNode(
                    node.AsConstructorTypeNode(),
                    modifierArray,
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type());
            case Kind.PropertySignature:
                return factory.UpdatePropertySignatureDeclaration(
                    node.AsPropertySignatureDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.PostfixToken(),
                    node.Type(),
                    node.Initializer());
            case Kind.PropertyDeclaration:
                return factory.UpdatePropertyDeclaration(
                    node.AsPropertyDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.PostfixToken(),
                    node.Type(),
                    node.Initializer());
            case Kind.MethodSignature:
                return factory.UpdateMethodSignatureDeclaration(
                    node.AsMethodSignatureDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.PostfixToken(),
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type());
            case Kind.MethodDeclaration:
                return factory.UpdateMethodDeclaration(
                    node.AsMethodDeclaration(),
                    modifierArray,
                    node.AsMethodDeclaration().AsteriskToken,
                    node.Name(),
                    node.PostfixToken(),
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type(),
                    node.AsMethodDeclaration().FullSignature,
                    node.Body());
            case Kind.Constructor:
                return factory.UpdateConstructorDeclaration(
                    node.AsConstructorDeclaration(),
                    modifierArray,
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type(),
                    node.AsConstructorDeclaration().FullSignature,
                    node.Body());
            case Kind.GetAccessor:
                return factory.UpdateGetAccessorDeclaration(
                    node.AsGetAccessorDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type(),
                    node.AsGetAccessorDeclaration().FullSignature,
                    node.Body());
            case Kind.SetAccessor:
                return factory.UpdateSetAccessorDeclaration(
                    node.AsSetAccessorDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type(),
                    node.AsSetAccessorDeclaration().FullSignature,
                    node.Body());
            case Kind.IndexSignature:
                return factory.UpdateIndexSignatureDeclaration(
                    node.AsIndexSignatureDeclaration(),
                    modifierArray,
                    node.ParameterList(),
                    node.Type());
            case Kind.FunctionExpression:
                return factory.UpdateFunctionExpression(
                    node.AsFunctionExpression(),
                    modifierArray,
                    node.AsFunctionExpression().AsteriskToken,
                    node.Name(),
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type(),
                    node.AsFunctionExpression().FullSignature,
                    node.Body());
            case Kind.ArrowFunction:
                return factory.UpdateArrowFunction(
                    node.AsArrowFunction(),
                    modifierArray,
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type(),
                    node.AsArrowFunction().FullSignature,
                    node.AsArrowFunction().EqualsGreaterThanToken,
                    node.Body());
            case Kind.ClassExpression:
                return factory.UpdateClassExpression(
                    node.AsClassExpression(),
                    modifierArray,
                    node.Name(),
                    node.TypeParameterList(),
                    node.AsClassExpression().HeritageClauses,
                    node.MemberList());
            case Kind.VariableStatement:
                return factory.UpdateVariableStatement(
                    node.AsVariableStatement(),
                    modifierArray,
                    node.AsVariableStatement().DeclarationList);
            case Kind.FunctionDeclaration:
                return factory.UpdateFunctionDeclaration(
                    node.AsFunctionDeclaration(),
                    modifierArray,
                    node.AsFunctionDeclaration().AsteriskToken,
                    node.Name(),
                    node.TypeParameterList(),
                    node.ParameterList(),
                    node.Type(),
                    node.AsFunctionDeclaration().FullSignature,
                    node.Body());
            case Kind.ClassDeclaration:
                return factory.UpdateClassDeclaration(
                    node.AsClassDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.TypeParameterList(),
                    node.AsClassDeclaration().HeritageClauses,
                    node.MemberList());
            case Kind.InterfaceDeclaration:
                return factory.UpdateInterfaceDeclaration(
                    node.AsInterfaceDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.TypeParameterList(),
                    node.AsInterfaceDeclaration().HeritageClauses,
                    node.MemberList());
            case Kind.TypeAliasDeclaration:
                return factory.UpdateTypeAliasDeclaration(
                    node.AsTypeAliasDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.TypeParameterList(),
                    node.Type());
            case Kind.EnumDeclaration:
                return factory.UpdateEnumDeclaration(
                    node.AsEnumDeclaration(),
                    modifierArray,
                    node.Name(),
                    node.MemberList());
            case Kind.ModuleDeclaration:
                return factory.UpdateModuleDeclaration(
                    node.AsModuleDeclaration(),
                    modifierArray,
                    node.AsModuleDeclaration().Keyword,
                    node.Name(),
                    node.Attributes(),
                    node.Body());
            case Kind.ImportEqualsDeclaration:
                return factory.UpdateImportEqualsDeclaration(
                    node.AsImportEqualsDeclaration(),
                    modifierArray,
                    node.IsTypeOnly(),
                    node.Name(),
                    node.AsImportEqualsDeclaration().ModuleReference);
            case Kind.ImportDeclaration:
                return factory.UpdateImportDeclaration(
                    node.AsImportDeclaration(),
                    modifierArray,
                    node.ImportClause(),
                    node.ModuleSpecifier(),
                    node.AsImportDeclaration().Attributes);
            case Kind.ExportAssignment:
                return factory.UpdateExportAssignment(
                    node.AsExportAssignment(),
                    modifierArray,
                    node.AsExportAssignment().IsExportEquals,
                    node.Type(),
                    node.Expression());
            case Kind.ExportDeclaration:
                return factory.UpdateExportDeclaration(
                    node.AsExportDeclaration(),
                    modifierArray,
                    node.IsTypeOnly(),
                    node.AsExportDeclaration().ExportClause,
                    node.ModuleSpecifier(),
                    node.AsExportDeclaration().Attributes);
        }
        throw new InvalidOperationException($"Node that does not have modifiers tried to have modifier replaced: {(short)node.Kind}");
    }

    public static bool IsLateVisibilityPaintedStatement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ImportEqualsDeclaration:
            case Kind.VariableStatement:
            case Kind.ClassDeclaration:
            case Kind.FunctionDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.EnumDeclaration:
                return true;
            default:
                return false;
        }
    }

    public static bool IsExternalModuleAugmentation(Node node) => IsAmbientModule(node) && IsModuleAugmentationExternal(node);

    public static SourceFile GetSourceFileOfModule(Symbol module)
    {
        var declaration = module.ValueDeclaration();
        if (declaration == null)
        {
            declaration = GetNonAugmentationDeclaration(module);
        }
        return GetSourceFileOfNode(declaration);
    }

    public static Node GetNonAugmentationDeclaration(Symbol symbol) =>
        CoreUtil.Find(symbol.Declarations(), static d => !IsExternalModuleAugmentation(d) && !IsGlobalScopeAugmentation(d));

    public static bool IsTypeDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TypeParameter:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.EnumDeclaration:
                return true;
            case Kind.ImportClause:
                return node.IsTypeOnly() && node.AsImportClause().Name() != null;
            case Kind.ImportSpecifier:
            case Kind.ExportSpecifier:
                return node.Parent.Parent.IsTypeOnly();
            default:
                return false;
        }
    }

    public static bool IsTypeDeclarationName(Node name) =>
        name.Kind == Kind.Identifier &&
        IsTypeDeclaration(name.Parent) &&
        GetNameOfDeclaration(name.Parent) == name;

    public static bool IsRightSideOfPropertyAccess(Node node) =>
        node.Parent.Kind == Kind.PropertyAccessExpression && node.Parent.Name() == node;

    public static bool IsArgumentExpressionOfElementAccess(Node node) =>
        node.Parent != null && node.Parent.Kind == Kind.ElementAccessExpression && node.Parent.AsElementAccessExpression().ArgumentExpression == node;

    public static Node ClimbPastPropertyAccess(Node node)
    {
        if (IsRightSideOfPropertyAccess(node))
        {
            return node.Parent;
        }
        return node;
    }

    internal static Node climbPastPropertyOrElementAccess(Node node)
    {
        if (IsRightSideOfPropertyAccess(node) || IsArgumentExpressionOfElementAccess(node))
        {
            return node.Parent;
        }
        return node;
    }

    internal static Node selectExpressionOfCallOrNewExpressionOrDecorator(Node node)
    {
        if (IsCallExpression(node) || IsNewExpression(node) || IsDecorator(node))
        {
            return node.Expression();
        }
        return null;
    }

    internal static Node selectTagOfTaggedTemplateExpression(Node node)
    {
        if (IsTaggedTemplateExpression(node))
        {
            return node.AsTaggedTemplateExpression().Tag;
        }
        return null;
    }

    internal static Node selectTagNameOfJsxOpeningLikeElement(Node node)
    {
        if (IsJsxOpeningElement(node) || IsJsxSelfClosingElement(node))
        {
            return node.TagName();
        }
        return null;
    }

    // Static method groups below are converted to cached delegates (C# 11+), so these calls do not allocate.
    public static bool IsCallExpressionTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        isCalleeWorker(node, IsCallExpression, selectExpressionOfCallOrNewExpressionOrDecorator, includeElementAccess, skipPastOuterExpressions);

    public static bool IsNewExpressionTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        isCalleeWorker(node, IsNewExpression, selectExpressionOfCallOrNewExpressionOrDecorator, includeElementAccess, skipPastOuterExpressions);

    public static bool IsCallOrNewExpressionTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        isCalleeWorker(node, IsCallOrNewExpression, selectExpressionOfCallOrNewExpressionOrDecorator, includeElementAccess, skipPastOuterExpressions);

    public static bool IsTaggedTemplateTag(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        isCalleeWorker(node, IsTaggedTemplateExpression, selectTagOfTaggedTemplateExpression, includeElementAccess, skipPastOuterExpressions);

    public static bool IsDecoratorTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        isCalleeWorker(node, IsDecorator, selectExpressionOfCallOrNewExpressionOrDecorator, includeElementAccess, skipPastOuterExpressions);

    public static bool IsJsxOpeningLikeElementTagName(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        isCalleeWorker(node, IsJsxOpeningLikeElement, selectTagNameOfJsxOpeningLikeElement, includeElementAccess, skipPastOuterExpressions);

    internal static bool isCalleeWorker(
        Node node,
        Func<Node, bool> pred,
        Func<Node, Node> calleeSelector,
        bool includeElementAccess,
        bool skipPastOuterExpressions)
    {
        Node target;
        if (includeElementAccess)
        {
            target = climbPastPropertyOrElementAccess(node);
        }
        else
        {
            target = ClimbPastPropertyAccess(node);
        }
        if (skipPastOuterExpressions)
        {
            // Only skip outer expressions if the target is actually an expression node
            if (IsExpression(target))
            {
                target = SkipOuterExpressions(target, OuterExpressionKinds.OEKAll);
            }
        }
        return target != null && target.Parent != null && pred(target.Parent) && calleeSelector(target.Parent) == target;
    }

    public static bool IsRightSideOfQualifiedNameOrPropertyAccess(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.QualifiedName:
                return parent.AsQualifiedName().Right == node;
            case Kind.PropertyAccessExpression:
                return parent.AsPropertyAccessExpression().Name() == node;
            case Kind.MetaProperty:
                return parent.AsMetaProperty().Name() == node;
        }
        return false;
    }

    public static bool ShouldTransformImportCall(RootedFilePath fileName, CompilerOptions options, ModuleKind impliedNodeFormatForEmit)
    {
        var moduleKind = options.GetEmitModuleKind();
        if (ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext || moduleKind == ModuleKind.Preserve)
        {
            return false;
        }
        return impliedNodeFormatForEmit < ModuleKind.ES2015;
    }

    public static bool HasQuestionToken(Node node) => IsQuestionToken(node.QuestionToken());

    public static bool IsJsxOpeningLikeElement(Node node) => IsJsxOpeningElement(node) || IsJsxSelfClosingElement(node);

    public static Node GetInvokedExpression(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TaggedTemplateExpression:
                return node.AsTaggedTemplateExpression().Tag;
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
                return node.TagName();
            case Kind.BinaryExpression:
                return node.AsBinaryExpression().Right;
            case Kind.JsxOpeningFragment:
                return node;
            default:
                return node.Expression();
        }
    }

    public static bool IsCallOrNewExpression(Node node) => IsCallExpression(node) || IsNewExpression(node);

    public static int IndexOfNode(ReadOnlySpan<Node> nodes, Node node)
    {
        var (index, ok) = GoSort.BinarySearchFunc(nodes, node, CompareNodePositions);
        if (ok)
        {
            return index;
        }
        return -1;
    }

    public static int CompareNodePositions(Node n1, Node n2) => CoreUtil.CompareTextRanges(n1.Loc, n2.Loc);

    public static bool IsUnterminatedLiteral(Node node) =>
        IsLiteralKind(node.Kind) && (node.LiteralLikeData().TokenFlags & TokenFlags.Unterminated) != 0 ||
        IsTemplateLiteralKind(node.Kind) && (node.TemplateLiteralLikeData().TemplateFlags & TokenFlags.Unterminated) != 0;

    // Gets a value indicating whether a class element is either a static or an instance property declaration with an initializer.
    public static bool IsInitializedProperty(Node member) =>
        member.Kind == Kind.PropertyDeclaration &&
        member.Initializer() != null;

    public static bool IsTrivia(Kind token) => Kind.FirstTriviaToken <= token && token <= Kind.LastTriviaToken;

    public static bool HasDecorators(Node node) => HasSyntacticModifier(node, ModifierFlags.Decorator);

    public static HasFileName NewHasFileName(RootedFilePath fileName, PathKey path) =>
        new hasFileNameImpl
        {
            fileName = fileName,
            path = path,
        };

    // Go method (h *hasFileNameImpl).FileName (line 3892): see the type declared below the class.

    // Go method (h *hasFileNameImpl).PathKey (line 3896): see the type declared below the class.

    public static Node[] GetSemanticJsxChildren(NodeSlice children) =>
        CoreUtil.Filter(children, static i =>
        {
            switch (i.Kind)
            {
                case Kind.JsxExpression:
                    return i.Expression() != null;
                case Kind.JsxText:
                    return !i.AsJsxText().ContainsOnlyTriviaWhiteSpaces;
                default:
                    return true;
            }
        });

    // Returns true if the node kind has a comment property.
    internal static bool hasComment(Kind kind)
    {
        switch (kind)
        {
            case Kind.JSDoc:
            case Kind.JSDocUnknownTag:
            case Kind.JSDocAugmentsTag:
            case Kind.JSDocImplementsTag:
            case Kind.JSDocDeprecatedTag:
            case Kind.JSDocPublicTag:
            case Kind.JSDocPrivateTag:
            case Kind.JSDocProtectedTag:
            case Kind.JSDocReadonlyTag:
            case Kind.JSDocOverrideTag:
            case Kind.JSDocCallbackTag:
            case Kind.JSDocOverloadTag:
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
            case Kind.JSDocReturnTag:
            case Kind.JSDocThisTag:
            case Kind.JSDocTypeTag:
            case Kind.JSDocTemplateTag:
            case Kind.JSDocTypedefTag:
            case Kind.JSDocSeeTag:
            case Kind.JSDocThrowsTag:
            case Kind.JSDocSatisfiesTag:
            case Kind.JSDocImportTag:
                return true;
            default:
                return false;
        }
    }

    public static bool IsAssignmentPattern(Node node) =>
        node.Kind == Kind.ArrayLiteralExpression || node.Kind == Kind.ObjectLiteralExpression;

    public static Node[] GetElementsOfBindingOrAssignmentPattern(Node name)
    {
        switch (name.Kind)
        {
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
            case Kind.ArrayLiteralExpression:
                // `a` in `{a}`
                // `a` in `[a]`
                return name.Elements();
            case Kind.ObjectLiteralExpression:
                // `a` in `{a}`
                return name.Properties();
        }
        return null;
    }

    public static bool IsDeclarationBindingElement(Node bindingElement)
    {
        switch (bindingElement.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.BindingElement:
                return true;
            default:
                return false;
        }
    }

    /**
     * Gets the name of an BindingOrAssignmentElement.
     */
    public static Node GetTargetOfBindingOrAssignmentElement(Node bindingElement)
    {
        if (IsDeclarationBindingElement(bindingElement))
        {
            // `a` in `let { a } = ...`
            // `a` in `let { a = 1 } = ...`
            // `b` in `let { a: b } = ...`
            // `b` in `let { a: b = 1 } = ...`
            // `a` in `let { ...a } = ...`
            // `{b}` in `let { a: {b} } = ...`
            // `{b}` in `let { a: {b} = 1 } = ...`
            // `[b]` in `let { a: [b] } = ...`
            // `[b]` in `let { a: [b] = 1 } = ...`
            // `a` in `let [a] = ...`
            // `a` in `let [a = 1] = ...`
            // `a` in `let [...a] = ...`
            // `{a}` in `let [{a}] = ...`
            // `{a}` in `let [{a} = 1] = ...`
            // `[a]` in `let [[a]] = ...`
            // `[a]` in `let [[a] = 1] = ...`
            return bindingElement.Name();
        }

        if (IsObjectLiteralElement(bindingElement))
        {
            switch (bindingElement.Kind)
            {
                case Kind.PropertyAssignment:
                    // `b` in `({ a: b } = ...)`
                    // `b` in `({ a: b = 1 } = ...)`
                    // `{b}` in `({ a: {b} } = ...)`
                    // `{b}` in `({ a: {b} = 1 } = ...)`
                    // `[b]` in `({ a: [b] } = ...)`
                    // `[b]` in `({ a: [b] = 1 } = ...)`
                    // `b.c` in `({ a: b.c } = ...)`
                    // `b.c` in `({ a: b.c = 1 } = ...)`
                    // `b[0]` in `({ a: b[0] } = ...)`
                    // `b[0]` in `({ a: b[0] = 1 } = ...)`
                    return GetTargetOfBindingOrAssignmentElement(bindingElement.Initializer());
                case Kind.ShorthandPropertyAssignment:
                    // `a` in `({ a } = ...)`
                    // `a` in `({ a = 1 } = ...)`
                    return bindingElement.Name();
                case Kind.SpreadAssignment:
                    // `a` in `({ ...a } = ...)`
                    return GetTargetOfBindingOrAssignmentElement(bindingElement.Expression());
            }

            // no target
            return null;
        }

        if (IsAssignmentExpression(bindingElement /*excludeCompoundAssignment*/, true))
        {
            // `a` in `[a = 1] = ...`
            // `{a}` in `[{a} = 1] = ...`
            // `[a]` in `[[a] = 1] = ...`
            // `a.b` in `[a.b = 1] = ...`
            // `a[0]` in `[a[0] = 1] = ...`
            return GetTargetOfBindingOrAssignmentElement(bindingElement.AsBinaryExpression().Left);
        }

        if (IsSpreadElement(bindingElement))
        {
            // `a` in `[...a] = ...`
            return GetTargetOfBindingOrAssignmentElement(bindingElement.Expression());
        }

        // `a` in `[a] = ...`
        // `{a}` in `[{a}] = ...`
        // `[a]` in `[[a]] = ...`
        // `a.b` in `[a.b] = ...`
        // `a[0]` in `[a[0]] = ...`
        return bindingElement;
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
                    // if IsPrivateIdentifier(propertyName) {
                    // 	return Debug.failBadSyntaxKind(propertyName) // !!!
                    // }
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
                    // if IsPrivateIdentifier(propertyName) {
                    // 	return Debug.failBadSyntaxKind(propertyName) // !!!
                    // }
                    if (IsComputedPropertyName(propertyName) && IsStringOrNumericLiteralLike(propertyName.Expression()))
                    {
                        return propertyName.Expression();
                    }
                    return propertyName;
                }
                break;
            case Kind.SpreadAssignment:
                // `a` in `({ ...a } = ...)`
                // if IsPrivateIdentifier(bindingElement.Name()) {
                // 	return Debug.failBadSyntaxKind(bindingElement.Name()) // !!!
                // }
                return bindingElement.Name();
        }

        var target = GetTargetOfBindingOrAssignmentElement(bindingElement);
        if (target != null && IsPropertyName(target))
        {
            return target;
        }
        return null;
    }

    /**
     * Walk an AssignmentPattern to determine if it contains object rest (`...`) syntax. We cannot rely on
     * propagation of `TransformFlags.ContainsObjectRestOrSpread` since it isn't propagated by default in
     * ObjectLiteralExpression and ArrayLiteralExpression since we do not know whether they belong to an
     * AssignmentPattern at the time the nodes are parsed.
     */
    public static bool ContainsObjectRestOrSpread(Node node)
    {
        if ((node.SubtreeFacts() & SubtreeFacts.SubtreeContainsObjectRestOrSpread) != 0)
        {
            return true;
        }
        if ((node.SubtreeFacts() & SubtreeFacts.SubtreeContainsESObjectRestOrSpread) != 0)
        {
            // check for nested spread assignments, otherwise '{ x: { a, ...b } = foo } = c'
            // will not be correctly interpreted by the rest/spread transformer
            ReadOnlySpan<Node> elements = GetElementsOfBindingOrAssignmentPattern(node);
            for (int i = 0; i < elements.Length; i++)
            {
                var target = GetTargetOfBindingOrAssignmentElement(elements[i]);
                if (target != null && IsAssignmentPattern(target))
                {
                    if ((target.SubtreeFacts() & SubtreeFacts.SubtreeContainsObjectRestOrSpread) != 0)
                    {
                        return true;
                    }
                    if ((target.SubtreeFacts() & SubtreeFacts.SubtreeContainsESObjectRestOrSpread) != 0)
                    {
                        if (ContainsObjectRestOrSpread(target))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    public static bool IsEmptyObjectLiteral(Node expression) =>
        IsObjectLiteralExpression(expression) && expression.Properties().AsSpan().Length == 0;

    public static bool IsEmptyArrayLiteral(Node expression) =>
        IsArrayLiteralExpression(expression) && expression.Elements().AsSpan().Length == 0;

    public static Node GetRestIndicatorOfBindingOrAssignmentElement(Node bindingElement)
    {
        switch (bindingElement.Kind)
        {
            case Kind.Parameter:
                return bindingElement.AsParameterDeclaration().DotDotDotToken;
            case Kind.BindingElement:
                return bindingElement.AsBindingElement().DotDotDotToken;
            case Kind.SpreadElement:
            case Kind.SpreadAssignment:
                return bindingElement;
        }
        return null;
    }

    public static bool IsJSDocNameReferenceContext(Node node) =>
        (node.Flags & NodeFlags.JSDoc) != 0 && FindAncestor(node, static node => IsJSDocNameReference(node) || IsJSDocLinkLike(node)) != null;

    // GetJSDocRoot returns the containing JSDoc node for a node inside a JSDoc comment.
    public static Node GetJSDocRoot(Node node) => FindAncestor(node.Parent, static n => n.Kind == Kind.JSDoc);

    // GetJSDocHost returns the declaration that the JSDoc comment containing the given node is attached to.
    public static Node GetJSDocHost(Node node)
    {
        var jsDoc = GetJSDocRoot(node);
        if (jsDoc == null)
        {
            return null;
        }
        return jsDoc.Parent;
    }

    // GetHostSignatureFromJSDoc returns the function-like declaration that hosts the JSDoc comment
    // containing the given node. This is used to resolve @link references to parameters.
    public static Node GetHostSignatureFromJSDoc(Node node)
    {
        var host = GetJSDocHost(node);
        if (host == null)
        {
            return null;
        }
        // !!! Strada's getEffectiveJSDocHost applies JS assignment pattern transforms (getSourceOfAssignment, getSourceOfDefaultedAssignment, etc.) not yet ported
        if (IsPropertySignatureDeclaration(host) && host.Type() != null && IsFunctionLike(host.Type()))
        {
            return host.Type();
        }
        if (IsFunctionLike(host))
        {
            return host;
        }
        return null;
    }

    // Finds the declaration that owns the JSDoc for a function-like node.
    // Keep these hosts aligned with JSDoc parameter reparsing so unmatched @param diagnostics use the same attachment rules.
    // Keep in sync with getNextJSDocCommentLocation in the API's src/ast/jsdoc.ts
    public static Node GetNextJSDocCommentLocation(Node node)
    {
        var parent = node.Parent;
        if (parent != null)
        {
            switch (parent.Kind)
            {
                case Kind.PropertyAssignment:
                case Kind.ExportAssignment:
                case Kind.PropertyDeclaration:
                case Kind.VariableDeclaration:
                case Kind.SatisfiesExpression:
                case Kind.ReturnStatement:
                case Kind.VariableStatement:
                case Kind.ExpressionStatement:
                    return parent;
                case Kind.VariableDeclarationList:
                    if (parent.AsVariableDeclarationList().Declarations.Nodes[0] == node)
                    {
                        return parent;
                    }
                    break;
            }
        }
        return null;
    }

    public static bool IsImportOrImportEqualsDeclaration(Node node) => IsImportDeclaration(node) || IsImportEqualsDeclaration(node);

    public static bool IsPrimitiveLiteralValue(Node node, bool includeBigInt)
    {
        switch (node.Kind)
        {
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NumericLiteral:
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
                return true;
            case Kind.BigIntLiteral:
                return includeBigInt;
            case Kind.PrefixUnaryExpression:
                if (node.AsPrefixUnaryExpression().Operator == Kind.MinusToken)
                {
                    return IsNumericLiteral(node.AsPrefixUnaryExpression().Operand) || (includeBigInt && IsBigIntLiteral(node.AsPrefixUnaryExpression().Operand));
                }
                if (node.AsPrefixUnaryExpression().Operator == Kind.PlusToken)
                {
                    return IsNumericLiteral(node.AsPrefixUnaryExpression().Operand);
                }
                return false;
            default:
                return false;
        }
    }

    public static bool HasInferredType(Node node)
    {
        // Debug.type<HasInferredType>(node); // !!!
        switch (node.Kind)
        {
            case Kind.Parameter:
            case Kind.PropertySignature:
            case Kind.PropertyDeclaration:
            case Kind.BindingElement:
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            case Kind.BinaryExpression:
            case Kind.CallExpression:
            case Kind.VariableDeclaration:
            case Kind.ExportAssignment:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                return true;
            default:
                // assertType<never>(node); // !!!
                return false;
        }
    }

    public static bool IsKeyword(Kind token) => Kind.FirstKeyword <= token && token <= Kind.LastKeyword;

    public static bool IsNonContextualKeyword(Kind token) => IsKeyword(token) && !IsContextualKeyword(token);

    public static bool HasModifier(Node node, ModifierFlags flags) => (node.ModifierFlags() & flags) != 0;

    public static bool IsExpandoInitializer(Node declaration, Node initializer)
    {
        if (initializer == null)
        {
            return false;
        }
        if (IsFunctionExpressionOrArrowFunction(initializer))
        {
            return true;
        }
        if (IsInJSFile(initializer))
        {
            return IsClassExpression(initializer) || (IsObjectLiteralExpression(initializer) && initializer.Properties().AsSpan().Length == 0 && declaration.Type() == null);
        }
        return false;
    }

    public static Node GetContainingFunction(Node node) => FindAncestor(node.Parent, IsFunctionLike);

    public static Node ImportFromModuleSpecifier(Node node)
    {
        var result = TryGetImportFromModuleSpecifier(node);
        if (result != null)
        {
            return result;
        }
        // Go: debug.FailBadSyntaxKind(node.Parent) — Core has no FailBadSyntaxKind yet; same message inlined.
        Debug.Fail("Unexpected node.\nNode " + node.Parent.KindString() + " was unexpected.");
        return null;
    }

    public static Node TryGetImportFromModuleSpecifier(Node node)
    {
        switch (node.Parent.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ExportDeclaration:
                return node.Parent;
            case Kind.ExternalModuleReference:
                return node.Parent.Parent;
            case Kind.CallExpression:
                if (IsImportCall(node.Parent) || IsRequireCall(node.Parent, false /*requireStringLiteralLikeArgument*/))
                {
                    return node.Parent;
                }
                return null;
            case Kind.LiteralType:
                if (!IsStringLiteral(node))
                {
                    return null;
                }
                if (IsImportTypeNode(node.Parent.Parent))
                {
                    return node.Parent.Parent;
                }
                return null;
        }
        return null;
    }

    public static bool IsImplicitlyExportedJSDocDeclaration(Node node)
    {
        if (!IsSourceFile(node.Parent) || !IsExternalOrCommonJSModule(node.Parent.AsSourceFile()))
        {
            return false;
        }
        if (IsJSTypeAliasDeclaration(node))
        {
            return true;
        }
        // A reparsed ModuleDeclaration synthesized from a JSDoc @typedef/@callback
        // dotted name should also be treated as implicitly exported in modules.
        return IsModuleDeclaration(node) && (node.Flags & NodeFlags.Reparsed) != 0;
    }

    public static bool HasContextSensitiveParameters(Node node)
    {
        // Functions with type parameters are not context sensitive.
        if (node.TypeParameters() == null)
        {
            // Functions with any parameters that lack type annotations are context sensitive.
            if (CoreUtil.Some(node.Parameters(), static p => p.Type() == null))
            {
                return true;
            }
            if (!IsArrowFunction(node))
            {
                // If the first parameter is not an explicit 'this' parameter, then the function has
                // an implicit 'this' parameter which is subject to contextual typing.
                var parameter = CoreUtil.FirstOrNil<Node>(node.Parameters());
                if (parameter == null || !IsThisParameter(parameter))
                {
                    return (node.Flags & NodeFlags.ContainsThis) != 0;
                }
            }
        }
        return false;
    }

    public static bool IsInfinityOrNaNString(string name) => name == "Infinity" || name == "-Infinity" || name == "NaN";

    /// <summary>Span overload of <see cref="IsInfinityOrNaNString(string)"/> for callers that hold text slices.</summary>
    public static bool IsInfinityOrNaNString(ReadOnlySpan<char> name) =>
        name.SequenceEqual("Infinity") || name.SequenceEqual("-Infinity") || name.SequenceEqual("NaN");

    public static Node GetFirstConstructorWithBody(Node node)
    {
        ReadOnlySpan<Node> members = node.Members();
        for (int i = 0; i < members.Length; i++)
        {
            var member = members[i];
            if (IsConstructorDeclaration(member) && NodeIsPresent(member.Body()))
            {
                return member;
            }
        }
        return null;
    }

    // Returns true for nodes that are considered executable for the purposes of unreachable code detection.
    public static bool IsPotentiallyExecutableNode(Node node)
    {
        if (Kind.FirstStatement <= node.Kind && node.Kind <= Kind.LastStatement)
        {
            if (IsVariableStatement(node))
            {
                var declarationList = node.AsVariableStatement().DeclarationList;
                if ((GetCombinedNodeFlags(declarationList) & NodeFlags.BlockScoped) != 0)
                {
                    return true;
                }
                var declarations = declarationList.AsVariableDeclarationList().Declarations.Nodes;
                return CoreUtil.Some(declarations, static d => d.Initializer() != null);
            }
            return true;
        }
        return IsClassDeclaration(node) || IsEnumDeclaration(node) || IsModuleDeclaration(node);
    }

    public static bool HasAbstractModifier(Node node) => HasSyntacticModifier(node, ModifierFlags.Abstract);

    public static bool HasAmbientModifier(Node node) => HasSyntacticModifier(node, ModifierFlags.Ambient);

    public static bool NodeCanBeDecorated(bool useLegacyDecorators, Node node, Node parent, Node grandparent)
    {
        // private names cannot be used with decorators yet
        if (useLegacyDecorators && node.Name() != null && IsPrivateIdentifier(node.Name()))
        {
            return false;
        }
        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
                // class declarations are valid targets
                return true;
            case Kind.ClassExpression:
                // class expressions are valid targets for native decorators
                return !useLegacyDecorators;
            case Kind.PropertyDeclaration:
                // property declarations are valid if their parent is a class declaration.
                return parent != null && (useLegacyDecorators && IsClassDeclaration(parent) ||
                    !useLegacyDecorators && IsClassLike(parent) && !HasAbstractModifier(node) && !HasAmbientModifier(node));
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.MethodDeclaration:
                // if this method has a body and its parent is a class declaration, this is a valid target.
                return parent != null && node.Body() != null && (useLegacyDecorators && IsClassDeclaration(parent) ||
                    !useLegacyDecorators && IsClassLike(parent));
            case Kind.Parameter:
                // TODO(rbuckton): ParameterDeclaration decorator support for ES decorators must wait until it is standardized
                if (!useLegacyDecorators)
                {
                    return false;
                }
                // if the parameter's parent has a body and its grandparent is a class declaration, this is a valid target.
                return parent != null && parent.Body() != null &&
                    (parent.Kind == Kind.Constructor || parent.Kind == Kind.MethodDeclaration || parent.Kind == Kind.SetAccessor) &&
                    GetThisParameter(parent) != node && grandparent != null && grandparent.Kind == Kind.ClassDeclaration;
        }

        return false;
    }

    public static bool ClassOrConstructorParameterIsDecorated(bool useLegacyDecorators, Node node)
    {
        if (NodeIsDecorated(useLegacyDecorators, node, null, null))
        {
            return true;
        }
        var constructor = GetFirstConstructorWithBody(node);
        return constructor != null && ChildIsDecorated(useLegacyDecorators, constructor, node);
    }

    public static bool ClassElementOrClassElementParameterIsDecorated(bool useLegacyDecorators, Node node, Node parent)
    {
        NodeList parameters = null;
        if (IsAccessor(node))
        {
            var decls = GetAllAccessorDeclarations(parent.Members(), node);
            Node firstAccessorWithDecorators = null;
            if (HasDecorators(decls.FirstAccessor))
            {
                firstAccessorWithDecorators = decls.FirstAccessor;
            }
            else if (decls.SecondAccessor != null && HasDecorators(decls.SecondAccessor))
            {
                firstAccessorWithDecorators = decls.SecondAccessor;
            }
            if (firstAccessorWithDecorators == null || node != firstAccessorWithDecorators)
            {
                return false;
            }
            if (decls.SetAccessor != null)
            {
                parameters = decls.SetAccessor.Parameters;
            }
        }
        else if (IsMethodDeclaration(node))
        {
            parameters = node.ParameterList();
        }
        if (NodeIsDecorated(useLegacyDecorators, node, parent, null))
        {
            return true;
        }
        if (parameters != null && parameters.Span.Length > 0)
        {
            ReadOnlySpan<Node> nodes = parameters.Span;
            for (int i = 0; i < nodes.Length; i++)
            {
                var parameter = nodes[i];
                if (IsThisParameter(parameter))
                {
                    continue;
                }
                if (NodeIsDecorated(useLegacyDecorators, parameter, node, parent))
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static bool NodeIsDecorated(bool useLegacyDecorators, Node node, Node parent, Node grandparent) =>
        HasDecorators(node) && NodeCanBeDecorated(useLegacyDecorators, node, parent, grandparent);

    public static bool NodeOrChildIsDecorated(bool useLegacyDecorators, Node node, Node parent, Node grandparent) =>
        NodeIsDecorated(useLegacyDecorators, node, parent, grandparent) || ChildIsDecorated(useLegacyDecorators, node, parent);

    public static bool ChildIsDecorated(bool useLegacyDecorators, Node node, Node parent)
    {
        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            {
                // PERF: Go core.Some with a capturing closure; an index loop over the same members in the same order.
                ReadOnlySpan<Node> members = node.Members();
                for (int i = 0; i < members.Length; i++)
                {
                    if (NodeOrChildIsDecorated(useLegacyDecorators, members[i], node, parent))
                    {
                        return true;
                    }
                }
                return false;
            }
            case Kind.MethodDeclaration:
            case Kind.SetAccessor:
            case Kind.Constructor:
            {
                // PERF: Go core.Some with a capturing closure; an index loop over the same parameters in the same order.
                ReadOnlySpan<Node> parameters = node.Parameters();
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (NodeIsDecorated(useLegacyDecorators, parameters[i], node, parent))
                    {
                        return true;
                    }
                }
                return false;
            }
            default:
                return false;
        }
    }

    public static AllAccessorDeclarations GetAllAccessorDeclarationsForDeclaration(Node accessor, ReadOnlySpan<Node> declarationsOfSymbol)
    {
        Kind otherKind;
        if (accessor.Kind == Kind.SetAccessor)
        {
            otherKind = Kind.GetAccessor;
        }
        else if (accessor.Kind == Kind.GetAccessor)
        {
            otherKind = Kind.SetAccessor;
        }
        else
        {
            throw new InvalidOperationException($"Unexpected node kind \"{accessor.Kind.String()}\"");
        }
        // otherAccessor := GetDeclarationOfKind(c.getSymbolOfDeclaration(accessor), otherKind)
        Node otherAccessor = null;
        for (int i = 0; i < declarationsOfSymbol.Length; i++)
        {
            var d = declarationsOfSymbol[i];
            if (d.Kind == otherKind)
            {
                otherAccessor = d;
                break;
            }
        }

        Node firstAccessor;
        Node secondAccessor;
        if (otherAccessor != null && (otherAccessor.Pos() < accessor.Pos()))
        {
            firstAccessor = otherAccessor;
            secondAccessor = accessor;
        }
        else
        {
            firstAccessor = accessor;
            secondAccessor = otherAccessor;
        }

        SetAccessorDeclaration setAccessor = null;
        GetAccessorDeclaration getAccessor = null;
        if (accessor.Kind == Kind.SetAccessor)
        {
            setAccessor = accessor.AsSetAccessorDeclaration();
            if (otherAccessor != null)
            {
                getAccessor = otherAccessor.AsGetAccessorDeclaration();
            }
        }
        else
        {
            getAccessor = accessor.AsGetAccessorDeclaration();
            if (otherAccessor != null)
            {
                setAccessor = otherAccessor.AsSetAccessorDeclaration();
            }
        }

        return new AllAccessorDeclarations
        {
            FirstAccessor = firstAccessor,
            SecondAccessor = secondAccessor,
            SetAccessor = setAccessor,
            GetAccessor = getAccessor,
        };
    }

    public static AllAccessorDeclarations GetAllAccessorDeclarations(ReadOnlySpan<Node> parentDeclarations, Node accessor)
    {
        if (HasDynamicName(accessor))
        {
            // dynamic names can only be match up via checker symbol lookup, just return an object with just this accessor
            return GetAllAccessorDeclarationsForDeclaration(accessor, [accessor]);
        }

        var accessorName = GetPropertyNameForPropertyNameNode(accessor.Name());
        var accessorStatic = IsStatic(accessor);
        List<Node> matches = null;
        for (int i = 0; i < parentDeclarations.Length; i++)
        {
            var member = parentDeclarations[i];
            if (!IsAccessor(member) || IsStatic(member) != accessorStatic)
            {
                continue;
            }
            var memberName = GetPropertyNameForPropertyNameNode(member.Name());
            if (memberName == accessorName)
            {
                matches ??= [];
                matches.Add(member);
            }
        }
        return GetAllAccessorDeclarationsForDeclaration(accessor, CoreUtil.AsSpan(matches));
    }

    public static bool IsAsyncFunction(Node node)
    {
        switch (node.Kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.MethodDeclaration:
                var data = node.BodyData();
                return data.Body != null && data.AsteriskToken == null && HasSyntacticModifier(node, ModifierFlags.Async);
        }
        return false;
    }

    /**
     * Gets the most likely element type for a TypeNode. This is not an exhaustive test
     * as it assumes a rest argument can only be an array type (either T[], or Array<T>).
     *
     * @param node The type node.
     *
     * @internal
     */
    public static Node GetRestParameterElementType(Node node)
    {
        if (node == null)
        {
            return node;
        }
        if (node.Kind == Kind.ArrayType)
        {
            return node.AsArrayTypeNode().ElementType;
        }
        if (node.Kind == Kind.TypeReference && node.AsTypeReferenceNode().TypeArguments != null)
        {
            return CoreUtil.FirstOrNil<Node>(node.AsTypeReferenceNode().TypeArguments.Nodes);
        }
        return null;
    }

    public static bool TagNamesAreEquivalent(Node lhs, Node rhs)
    {
        if (lhs.Kind != rhs.Kind)
        {
            return false;
        }
        switch (lhs.Kind)
        {
            case Kind.Identifier:
                return lhs.Text() == rhs.Text();
            case Kind.ThisKeyword:
                return true;
            case Kind.JsxNamespacedName:
                return lhs.AsJsxNamespacedName().Namespace.Text() == rhs.AsJsxNamespacedName().Namespace.Text() &&
                    lhs.AsJsxNamespacedName().Name().Text() == rhs.AsJsxNamespacedName().Name().Text();
            case Kind.PropertyAccessExpression:
                return lhs.AsPropertyAccessExpression().Name().Text() == rhs.AsPropertyAccessExpression().Name().Text() &&
                    TagNamesAreEquivalent(lhs.Expression(), rhs.Expression());
        }
        throw new InvalidOperationException("Unhandled case in TagNamesAreEquivalent");
    }

    public static bool IsTagName(Node node) => node.Parent != null && IsJSDocTag(node.Parent) && node.Parent.TagName() == node;

    // We want to store any numbers/strings if they were a name that could be
    // related to a declaration.  So, if we have 'import x = require("something")'
    // then we want 'something' to be in the name table.  Similarly, if we have
    // "a['propname']" then we want to store "propname" in the name table.
    internal static bool literalIsName(Node node) =>
        IsDeclarationName(node) ||
        node.Parent.Kind == Kind.ExternalModuleReference ||
        isArgumentOfElementAccessExpression(node) ||
        IsLiteralComputedPropertyDeclarationName(node);

    internal static bool isArgumentOfElementAccessExpression(Node node) =>
        node != null && node.Parent != null &&
        node.Parent.Kind == Kind.ElementAccessExpression &&
        node.Parent.AsElementAccessExpression().ArgumentExpression == node;

    // If the given node is part of a subtree of JSDoc nodes that have been cloned into a reparsed construct,
    // return the corresponding reparsed clone in the subtree. Otherwise, just return the node.
    public static Node GetReparsedNodeForNode(Node node)
    {
        if (node != null && (node.Flags & NodeFlags.JSDoc) != 0 && (node.Flags & NodeFlags.Reparsed) == 0)
        {
            var file = GetSourceFileOfNode(node);
            if (file != null && file.ReparsedClones != null && file.ReparsedClones.Count != 0)
            {
                var (pos, found) = GoSort.BinarySearchFunc(CoreUtil.AsSpan(file.ReparsedClones), node, CompareNodePositions);
                if (!found && pos > 0)
                {
                    pos--;
                }
                var candidate = file.ReparsedClones[pos];
                if (node.Loc.ContainedBy(candidate.Loc))
                {
                    var reparsed = findCloneInNode(candidate, node);
                    if (reparsed != null)
                    {
                        return reparsed;
                    }
                }
            }
        }
        return node;
    }

    /// <summary>Go: the closure passed to node.ForEachChild in findCloneInNode.</summary>
    private struct containingChildFinder : INodeVisitor
    {
        internal Node original;
        internal Node node;

        public bool Visit(Node n)
        {
            if (original.Loc.ContainedBy(n.Loc))
            {
                node = n;
                return true;
            }
            return false;
        }
    }

    internal static Node findCloneInNode(Node node, Node original)
    {
        // PERF: Go uses a capturing closure that reassigns `node`; a struct visitor carries the same state.
        while (true)
        {
            if (node.Kind == original.Kind && node.Loc == original.Loc)
            {
                return node;
            }
            var finder = new containingChildFinder { original = original, node = node };
            var foundContainingChild = node.ForEachChild(ref finder);
            if (!foundContainingChild)
            {
                return null;
            }
            node = finder.node;
        }
    }

    public static bool IsExpandoPropertyDeclaration(Node node) => node != null && IsBinaryExpression(node);

    // IsSuperProperty checks if a node is super.x or super[x].
    public static bool IsSuperProperty(Node node) =>
        (IsPropertyAccessExpression(node) || IsElementAccessExpression(node)) &&
        node.Expression().Kind == Kind.SuperKeyword;

    // Indicates whether a node is a potential source of an assigned name for a class, function, or arrow function.
    public static bool IsNamedEvaluationSource(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAssignment:
                return !IsProtoSetter(node.AsPropertyAssignment().Name());
            case Kind.ShorthandPropertyAssignment:
                return node.AsShorthandPropertyAssignment().ObjectAssignmentInitializer != null;
            case Kind.VariableDeclaration:
                return IsIdentifier(node.AsVariableDeclaration().Name()) && node.Initializer() != null;
            case Kind.Parameter:
                return IsIdentifier(node.AsParameterDeclaration().Name()) && node.Initializer() != null && node.AsParameterDeclaration().DotDotDotToken == null;
            case Kind.BindingElement:
                return IsIdentifier(node.AsBindingElement().Name()) && node.Initializer() != null && node.AsBindingElement().DotDotDotToken == null;
            case Kind.PropertyDeclaration:
                return node.Initializer() != null;
            case Kind.BinaryExpression:
                switch (node.AsBinaryExpression().OperatorToken.Kind)
                {
                    case Kind.EqualsToken:
                    case Kind.AmpersandAmpersandEqualsToken:
                    case Kind.BarBarEqualsToken:
                    case Kind.QuestionQuestionEqualsToken:
                        return IsIdentifier(node.AsBinaryExpression().Left);
                }
                break;
            case Kind.ExportAssignment:
                return true;
        }
        return false;
    }

    // Indicates whether a property name is the special `__proto__` property.
    // Per the ECMA-262 spec, this only matters for property assignments whose name is
    // the Identifier `__proto__`, or the string literal `"__proto__"`, but not for
    // computed property names.
    public static bool IsProtoSetter(Node node) => (IsIdentifier(node) || IsStringLiteral(node)) && node.Text() == "__proto__";

    public static bool IsStringLiteralLikeType(Node node) =>
        node.Kind == Kind.LiteralType &&
        IsStringLiteralLike(node.AsLiteralTypeNode().Literal);
}

internal sealed class hasFileNameImpl : HasFileName
{
    internal RootedFilePath fileName;
    internal PathKey path;

    public RootedFilePath FileName() => fileName;

    public PathKey PathKey() => path;
}

public struct AllAccessorDeclarations
{
    public Node FirstAccessor;
    public Node SecondAccessor;
    public SetAccessorDeclaration SetAccessor;
    public GetAccessorDeclaration GetAccessor;
}
