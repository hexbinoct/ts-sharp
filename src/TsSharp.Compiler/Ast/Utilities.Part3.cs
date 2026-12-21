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

    public static bool IsLateVisibilityPaintedStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLateVisibilityPaintedStatement");

    public static bool IsExternalModuleAugmentation(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExternalModuleAugmentation");

    public static SourceFile GetSourceFileOfModule(Symbol module) =>
        throw new NotImplementedException("port: ast/utilities.go:GetSourceFileOfModule");

    public static Node GetNonAugmentationDeclaration(Symbol symbol) =>
        throw new NotImplementedException("port: ast/utilities.go:GetNonAugmentationDeclaration");

    public static bool IsTypeDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeDeclaration");

    public static bool IsTypeDeclarationName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeDeclarationName");

    public static bool IsRightSideOfPropertyAccess(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsRightSideOfPropertyAccess");

    public static bool IsArgumentExpressionOfElementAccess(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsArgumentExpressionOfElementAccess");

    public static Node ClimbPastPropertyAccess(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ClimbPastPropertyAccess");

    internal static Node climbPastPropertyOrElementAccess(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:climbPastPropertyOrElementAccess");

    internal static Node selectExpressionOfCallOrNewExpressionOrDecorator(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:selectExpressionOfCallOrNewExpressionOrDecorator");

    internal static Node selectTagOfTaggedTemplateExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:selectTagOfTaggedTemplateExpression");

    internal static Node selectTagNameOfJsxOpeningLikeElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:selectTagNameOfJsxOpeningLikeElement");

    public static bool IsCallExpressionTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCallExpressionTarget");

    public static bool IsNewExpressionTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNewExpressionTarget");

    public static bool IsCallOrNewExpressionTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCallOrNewExpressionTarget");

    public static bool IsTaggedTemplateTag(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTaggedTemplateTag");

    public static bool IsDecoratorTarget(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDecoratorTarget");

    public static bool IsJsxOpeningLikeElementTagName(Node node, bool includeElementAccess, bool skipPastOuterExpressions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJsxOpeningLikeElementTagName");

    internal static bool isCalleeWorker(Node node, Func<Node, bool> pred, Func<Node, Node> calleeSelector, bool includeElementAccess, bool skipPastOuterExpressions) =>
        throw new NotImplementedException("port: ast/utilities.go:isCalleeWorker");

    public static bool IsRightSideOfQualifiedNameOrPropertyAccess(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsRightSideOfQualifiedNameOrPropertyAccess");

    public static bool ShouldTransformImportCall(RootedFilePath fileName, CompilerOptions options, ModuleKind impliedNodeFormatForEmit) =>
        throw new NotImplementedException("port: ast/utilities.go:ShouldTransformImportCall");

    public static bool HasQuestionToken(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasQuestionToken");

    public static bool IsJsxOpeningLikeElement(Node node) => IsJsxOpeningElement(node) || IsJsxSelfClosingElement(node);

    public static Node GetInvokedExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetInvokedExpression");

    public static bool IsCallOrNewExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCallOrNewExpression");

    public static int IndexOfNode(Node[] nodes, Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IndexOfNode");

    public static int CompareNodePositions(Node n1, Node n2) =>
        throw new NotImplementedException("port: ast/utilities.go:CompareNodePositions");

    public static bool IsUnterminatedLiteral(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsUnterminatedLiteral");

    public static bool IsInitializedProperty(Node member) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInitializedProperty");

    public static bool IsTrivia(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTrivia");

    public static bool HasDecorators(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasDecorators");

    public static HasFileName NewHasFileName(RootedFilePath fileName, PathKey path) =>
        throw new NotImplementedException("port: ast/utilities.go:NewHasFileName");

    // Go method (h *hasFileNameImpl).FileName (line 3892): see the type declared below the class.

    // Go method (h *hasFileNameImpl).PathKey (line 3896): see the type declared below the class.

    public static Node[] GetSemanticJsxChildren(Node[] children) =>
        throw new NotImplementedException("port: ast/utilities.go:GetSemanticJsxChildren");

    internal static bool hasComment(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:hasComment");

    public static bool IsAssignmentPattern(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAssignmentPattern");

    public static Node[] GetElementsOfBindingOrAssignmentPattern(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetElementsOfBindingOrAssignmentPattern");

    public static bool IsDeclarationBindingElement(Node bindingElement) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDeclarationBindingElement");

    public static Node GetTargetOfBindingOrAssignmentElement(Node bindingElement) =>
        throw new NotImplementedException("port: ast/utilities.go:GetTargetOfBindingOrAssignmentElement");

    public static Node TryGetPropertyNameOfBindingOrAssignmentElement(Node bindingElement) =>
        throw new NotImplementedException("port: ast/utilities.go:TryGetPropertyNameOfBindingOrAssignmentElement");

    public static bool ContainsObjectRestOrSpread(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ContainsObjectRestOrSpread");

    public static bool IsEmptyObjectLiteral(Node expression) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEmptyObjectLiteral");

    public static bool IsEmptyArrayLiteral(Node expression) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEmptyArrayLiteral");

    public static Node GetRestIndicatorOfBindingOrAssignmentElement(Node bindingElement) =>
        throw new NotImplementedException("port: ast/utilities.go:GetRestIndicatorOfBindingOrAssignmentElement");

    public static bool IsJSDocNameReferenceContext(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocNameReferenceContext");

    public static Node GetJSDocRoot(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetJSDocRoot");

    public static Node GetJSDocHost(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetJSDocHost");

    public static Node GetHostSignatureFromJSDoc(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetHostSignatureFromJSDoc");

    public static Node GetNextJSDocCommentLocation(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetNextJSDocCommentLocation");

    public static bool IsImportOrImportEqualsDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsImportOrImportEqualsDeclaration");

    public static bool IsPrimitiveLiteralValue(Node node, bool includeBigInt) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPrimitiveLiteralValue");

    public static bool HasInferredType(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasInferredType");

    public static bool IsKeyword(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsKeyword");

    public static bool IsNonContextualKeyword(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNonContextualKeyword");

    public static bool HasModifier(Node node, ModifierFlags flags) =>
        throw new NotImplementedException("port: ast/utilities.go:HasModifier");

    public static bool IsExpandoInitializer(Node declaration, Node initializer) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExpandoInitializer");

    public static Node GetContainingFunction(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetContainingFunction");

    public static Node ImportFromModuleSpecifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ImportFromModuleSpecifier");

    public static Node TryGetImportFromModuleSpecifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:TryGetImportFromModuleSpecifier");

    public static bool IsImplicitlyExportedJSDocDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsImplicitlyExportedJSDocDeclaration");

    public static bool HasContextSensitiveParameters(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasContextSensitiveParameters");

    public static bool IsInfinityOrNaNString(string name) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInfinityOrNaNString");

    public static Node GetFirstConstructorWithBody(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetFirstConstructorWithBody");

    public static bool IsPotentiallyExecutableNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPotentiallyExecutableNode");

    public static bool HasAbstractModifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasAbstractModifier");

    public static bool HasAmbientModifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasAmbientModifier");

    public static bool NodeCanBeDecorated(bool useLegacyDecorators, Node node, Node parent, Node grandparent) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeCanBeDecorated");

    public static bool ClassOrConstructorParameterIsDecorated(bool useLegacyDecorators, Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ClassOrConstructorParameterIsDecorated");

    public static bool ClassElementOrClassElementParameterIsDecorated(bool useLegacyDecorators, Node node, Node parent) =>
        throw new NotImplementedException("port: ast/utilities.go:ClassElementOrClassElementParameterIsDecorated");

    public static bool NodeIsDecorated(bool useLegacyDecorators, Node node, Node parent, Node grandparent) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeIsDecorated");

    public static bool NodeOrChildIsDecorated(bool useLegacyDecorators, Node node, Node parent, Node grandparent) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeOrChildIsDecorated");

    public static bool ChildIsDecorated(bool useLegacyDecorators, Node node, Node parent) =>
        throw new NotImplementedException("port: ast/utilities.go:ChildIsDecorated");

    public static AllAccessorDeclarations GetAllAccessorDeclarationsForDeclaration(Node accessor, Node[] declarationsOfSymbol) =>
        throw new NotImplementedException("port: ast/utilities.go:GetAllAccessorDeclarationsForDeclaration");

    public static AllAccessorDeclarations GetAllAccessorDeclarations(Node[] parentDeclarations, Node accessor) =>
        throw new NotImplementedException("port: ast/utilities.go:GetAllAccessorDeclarations");

    public static bool IsAsyncFunction(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAsyncFunction");

    public static Node GetRestParameterElementType(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetRestParameterElementType");

    public static bool TagNamesAreEquivalent(Node lhs, Node rhs) =>
        throw new NotImplementedException("port: ast/utilities.go:TagNamesAreEquivalent");

    public static bool IsTagName(Node node) => node.Parent != null && IsJSDocTag(node.Parent) && node.Parent.TagName() == node;

    internal static bool literalIsName(Node node) =>
        IsDeclarationName(node) ||
        node.Parent.Kind == Kind.ExternalModuleReference ||
        isArgumentOfElementAccessExpression(node) ||
        IsLiteralComputedPropertyDeclarationName(node);

    internal static bool isArgumentOfElementAccessExpression(Node node) =>
        node != null && node.Parent != null &&
        node.Parent.Kind == Kind.ElementAccessExpression &&
        node.Parent.AsElementAccessExpression().ArgumentExpression == node;

    public static Node GetReparsedNodeForNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetReparsedNodeForNode");

    internal static Node findCloneInNode(Node node, Node original) =>
        throw new NotImplementedException("port: ast/utilities.go:findCloneInNode");

    public static bool IsExpandoPropertyDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExpandoPropertyDeclaration");

    public static bool IsSuperProperty(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsSuperProperty");

    public static bool IsNamedEvaluationSource(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNamedEvaluationSource");

    public static bool IsProtoSetter(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsProtoSetter");

    public static bool IsStringLiteralLikeType(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsStringLiteralLikeType");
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
    public Node SetAccessor;
    public Node GetAccessor;
}
