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
    public static bool ForEachChildAndJSDoc(Node node, SourceFile sourceFile, Visitor v) =>
        throw new NotImplementedException("port: ast/utilities.go:ForEachChildAndJSDoc");

    public static bool HasTypeArguments(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasTypeArguments");

    public static bool IsTypeReferenceType(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeReferenceType");

    public static bool IsVariableLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVariableLike");

    public static bool HasInitializer(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasInitializer");

    public static bool IsVariableParameterOrProperty(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVariableParameterOrProperty");

    public static Node GetTypeAnnotationNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetTypeAnnotationNode");

    public static bool IsObjectTypeDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsObjectTypeDeclaration");

    public static bool IsClassOrTypeElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsClassOrTypeElement");

    public static Node GetClassExtendsHeritageElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetClassExtendsHeritageElement");

    public static bool IsTypeKeywordToken(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeKeywordToken");

    public static bool IsJSDocSingleCommentNodeList(NodeList nodeList) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocSingleCommentNodeList");

    public static bool IsJSDocSingleCommentNodeComment(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocSingleCommentNodeComment");

    public static bool IsJSDocSingleCommentNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocSingleCommentNode");

    public static bool IsValidTypeOnlyAliasUseSite(Node useSite) =>
        throw new NotImplementedException("port: ast/utilities.go:IsValidTypeOnlyAliasUseSite");

    internal static bool isIdentifierInNonEmittingHeritageClause(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:isIdentifierInNonEmittingHeritageClause");

    internal static bool isPartOfPossiblyValidTypeOrAbstractComputedPropertyName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:isPartOfPossiblyValidTypeOrAbstractComputedPropertyName");

    internal static bool isShorthandPropertyNameUseSite(Node useSite) =>
        throw new NotImplementedException("port: ast/utilities.go:isShorthandPropertyNameUseSite");

    public static string GetPropertyNameForPropertyNameNode(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetPropertyNameForPropertyNameNode");

    public static bool IsPartOfTypeOnlyImportOrExportDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPartOfTypeOnlyImportOrExportDeclaration");

    public static bool IsEmittableImport(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEmittableImport");

    public static bool IsResolutionModeOverrideHost(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsResolutionModeOverrideHost");

    public static bool HasResolutionModeOverride(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasResolutionModeOverride");

    public static bool IsStringTextContainingNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsStringTextContainingNode");

    public static bool IsTemplateLiteralKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTemplateLiteralKind");

    public static bool IsTemplateLiteralToken(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTemplateLiteralToken");

    public static Node GetExternalModuleImportEqualsDeclarationExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetExternalModuleImportEqualsDeclarationExpression");

    public static Node[] CreateModifiersFromModifierFlags(ModifierFlags flags, Func<Kind, Node> createModifier) =>
        throw new NotImplementedException("port: ast/utilities.go:CreateModifiersFromModifierFlags");

    public static Node GetThisParameter(Node signature) =>
        throw new NotImplementedException("port: ast/utilities.go:GetThisParameter");

    public static Node ReplaceModifiers(NodeFactory factory, Node node, ModifierList modifierArray) =>
        throw new NotImplementedException("port: ast/utilities.go:ReplaceModifiers");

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
