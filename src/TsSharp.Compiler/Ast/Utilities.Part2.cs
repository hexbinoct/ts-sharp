// Ported from TypeScript v7.1.2: tsc/internal/ast/utilities.go (lines 1572-3121, Go function order)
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
    // Not yet ported (deep dependency chains in utilities.go); they fail loudly instead of returning defaults.

    public static JSDeclarationKind GetAssignmentDeclarationKind(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetAssignmentDeclarationKind");

    public static bool IsBindableObjectDefinePropertyCall(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBindableObjectDefinePropertyCall");

    public static bool HasDynamicName(Node declaration) =>
        throw new NotImplementedException("port: ast/utilities.go:HasDynamicName");

    public static bool IsDynamicName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDynamicName");

    public static bool IsEntityNameExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEntityNameExpression");

    public static bool IsEntityNameExpressionEx(Node node, bool allowJS) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEntityNameExpressionEx");

    public static bool IsPropertyAccessEntityNameExpression(Node node, bool allowJS) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPropertyAccessEntityNameExpression");

    internal static bool isElementAccessEntityNameExpression(Node node, bool allowJS) =>
        throw new NotImplementedException("port: ast/utilities.go:isElementAccessEntityNameExpression");

    public static bool IsDottedName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDottedName");

    public static bool IsAmbientModule(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAmbientModule");

    public static bool IsAmbientModuleSymbolName(string s)
    {
        var (_, ok) = TryGetAmbientModuleNameFromSymbolName(s);
        return ok;
    }

    public static (string name, bool ok) TryGetAmbientModuleNameFromSymbolName(string s)
    {
        if (s.StartsWith('"') && s.EndsWith('"'))
        {
            return (s[1..^1], true);
        }

        var patternPrefix = InternalSymbolNamePrefix + "\"";
        if (!s.StartsWith(patternPrefix, StringComparison.Ordinal))
        {
            return ("", false);
        }
        var rest = s[patternPrefix.Length..];
        var markerIndex = rest.LastIndexOf("\"pattern@", StringComparison.Ordinal);
        if (markerIndex < 1)
        {
            return ("", false);
        }
        return (rest[..markerIndex], true);
    }

    public static bool IsExternalModule(SourceFile file) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExternalModule");

    public static bool IsExternalOrCommonJSModule(SourceFile file) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExternalOrCommonJSModule");

    public static bool IsEffectiveExternalModule(SourceFile node, CompilerOptions compilerOptions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEffectiveExternalModule");

    internal static bool isCommonJSContainingModuleKind(ModuleKind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:isCommonJSContainingModuleKind");

    public static bool IsExternalModuleIndicator(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExternalModuleIndicator");

    public static bool IsExportNamespaceAsDefaultDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExportNamespaceAsDefaultDeclaration");

    public static bool IsGlobalScopeAugmentation(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsGlobalScopeAugmentation");

    public static bool IsModuleAugmentationExternal(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleAugmentationExternal");

    public static bool IsModuleWithStringLiteralName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleWithStringLiteralName");

    public static Node GetContainingClass(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetContainingClass");

    public static Node[] GetExtendsHeritageClauseElements(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetExtendsHeritageClauseElements");

    public static Node[] GetImplementsHeritageClauseElements(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetImplementsHeritageClauseElements");

    public static Node[] GetHeritageElements(Node node, Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:GetHeritageElements");

    public static Node GetHeritageClauseElementName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetHeritageClauseElementName");

    public static bool IsNameOfHeritageClauseTypeReference(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNameOfHeritageClauseTypeReference");

    public static Node GetHeritageClause(Node node, Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:GetHeritageClause");

    internal static NodeList getHeritageClauses(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:getHeritageClauses");

    public static bool IsPartOfTypeQuery(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPartOfTypeQuery");

    public static bool IsPartOfParameterDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPartOfParameterDeclaration");

    public static bool IsInTopLevelContext(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInTopLevelContext");

    public static Node GetThisContainer(Node node, bool includeArrowFunctions, bool includeClassComputedPropertyName) =>
        throw new NotImplementedException("port: ast/utilities.go:GetThisContainer");

    public static Node GetSuperContainer(Node node, bool stopOnFunctions) =>
        throw new NotImplementedException("port: ast/utilities.go:GetSuperContainer");

    public static Node GetImmediatelyInvokedFunctionExpression(Node fn) =>
        throw new NotImplementedException("port: ast/utilities.go:GetImmediatelyInvokedFunctionExpression");

    public static bool IsEnumConst(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEnumConst");

    public static bool ExpressionIsAlias(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ExpressionIsAlias");

    public static bool IsInstanceOfExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInstanceOfExpression");

    public static bool IsAnyImportOrReExport(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAnyImportOrReExport");

    public static bool IsImportNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsImportNode");

    public static bool IsAnyImportSyntax(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAnyImportSyntax");

    public static bool IsJsonSourceFile(SourceFile file) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJsonSourceFile");

    public static bool IsInJsonFile(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInJsonFile");

    public static Node GetExternalModuleName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetExternalModuleName");

    public static bool HasImportAttributes(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasImportAttributes");

    public static Node GetImportAttributes(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetImportAttributes");

    internal static Node getImportTypeNodeLiteral(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:getImportTypeNodeLiteral");

    public static bool IsExpressionNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExpressionNode");

    public static bool IsInExpressionContext(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInExpressionContext");

    public static bool IsPartOfTypeNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPartOfTypeNode");

    internal static bool isPartOfTypeNodeInParent(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:isPartOfTypeNodeInParent");

    internal static bool isPartOfTypeExpressionWithTypeArguments(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:isPartOfTypeExpressionWithTypeArguments");

    public static bool IsJSDocLinkLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocLinkLike");

    public static bool IsJSDocTag(Node node) => node.Kind >= Kind.FirstJSDocTagNode && node.Kind <= Kind.LastJSDocTagNode;

    public static bool IsSuperCall(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsSuperCall");

    public static bool IsImportCall(Node node)
    {
        if (!IsCallExpression(node))
        {
            return false;
        }
        var e = node.Expression();
        return e.Kind == Kind.ImportKeyword || IsImportPhaseMetaProperty(e);
    }

    public static bool IsImportPhaseMetaProperty(Node node) => IsImportDeferMetaProperty(node) || IsImportSourceMetaProperty(node);

    public static bool IsImportDeferMetaProperty(Node node) => isImportMetaProperty(node, "defer");

    public static bool IsImportSourceMetaProperty(Node node) => isImportMetaProperty(node, "source");

    internal static bool isImportMetaProperty(Node node, string name) =>
        IsMetaProperty(node) && node.AsMetaProperty().KeywordToken == Kind.ImportKeyword && node.AsMetaProperty().Name().Text() == name;

    public static bool IsSourcePhaseImport(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsSourcePhaseImport");

    public static bool IsSourcePhaseImportCall(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsSourcePhaseImportCall");

    public static bool IsComputedNonLiteralName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:IsComputedNonLiteralName");

    public static bool IsQuestionToken(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsQuestionToken");

    public static string EntityNameToString(Node name, Func<Node, string> getTextOfNode) =>
        throw new NotImplementedException("port: ast/utilities.go:EntityNameToString");

    public static string GetTextOfPropertyName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetTextOfPropertyName");

    public static (string value, bool ok) TryGetTextOfPropertyName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:TryGetTextOfPropertyName");

    public static bool IsJSDocNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocNode");

    public static bool IsNonWhitespaceToken(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNonWhitespaceToken");

    public static bool IsWhitespaceOnlyJsxText(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsWhitespaceOnlyJsxText");

    public static Node GetNewTargetContainer(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetNewTargetContainer");

    public static Node GetEnclosingBlockScopeContainer(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetEnclosingBlockScopeContainer");

    public static bool IsBlockScope(Node node, Node parentNode) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBlockScope");

    public static SemanticMeaning GetMeaningFromDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetMeaningFromDeclaration");

    public static bool IsPropertyAccessOrQualifiedName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPropertyAccessOrQualifiedName");

    public static bool IsLabelName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLabelName");

    public static bool IsLabelOfLabeledStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLabelOfLabeledStatement");

    public static bool IsJumpStatementTarget(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJumpStatementTarget");

    public static bool IsBreakOrContinueStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBreakOrContinueStatement");

    internal static Node[] pushAncestor(Node[] ancestors, Node parent) =>
        throw new NotImplementedException("port: ast/utilities.go:pushAncestor");

    internal static (Node[] value, Node ok) popAncestor(Node[] ancestors, Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:popAncestor");

    public static ModuleInstanceState GetModuleInstanceState(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetModuleInstanceState");

    internal static ModuleInstanceState getModuleInstanceState(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceState");

    internal static ModuleInstanceState getModuleInstanceStateCached(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceStateCached");

    internal static ModuleInstanceState getModuleInstanceStateWorker(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceStateWorker");

    internal static ModuleInstanceState getModuleInstanceStateForAliasTarget(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceStateForAliasTarget");

    public static bool IsInstantiatedModule(Node node, bool preserveConstEnums) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInstantiatedModule");

    public static bool NodeHasName(Node statement, Node id) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeHasName");

    public static bool IsInternalModuleImportEqualsDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInternalModuleImportEqualsDeclaration");

    public static bool IsConstAssertion(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsConstAssertion");

    public static bool IsConstTypeReference(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsConstTypeReference");

    public static bool IsGlobalSourceFile(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsGlobalSourceFile");

    public static bool IsParameterLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsParameterLike");

    public static Node GetDeclarationOfKind(Symbol symbol, Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:GetDeclarationOfKind");

    public static Node FindConstructorDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:FindConstructorDeclaration");

    public static Node GetFirstIdentifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetFirstIdentifier");

    public static Node GetNamespaceDeclarationNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetNamespaceDeclarationNode");

    public static bool ModuleExportNameIsDefault(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ModuleExportNameIsDefault");

    public static bool IsDefaultImport(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDefaultImport");

    public static ModuleKind GetImpliedNodeFormatForFile(RootedFilePath fileName, string packageJsonType) =>
        throw new NotImplementedException("port: ast/utilities.go:GetImpliedNodeFormatForFile");

    public static ModuleKind GetEmitModuleFormatOfFileWorker(RootedFilePath fileName, CompilerOptions options, SourceFileMetaData sourceFileMetaData) =>
        throw new NotImplementedException("port: ast/utilities.go:GetEmitModuleFormatOfFileWorker");

    public static ModuleKind GetImpliedNodeFormatForEmitWorker(RootedFilePath fileName, ModuleKind emitModuleKind, SourceFileMetaData sourceFileMetaData)
    {
        if (ModuleKind.Node16 <= emitModuleKind && emitModuleKind <= ModuleKind.NodeNext)
        {
            return sourceFileMetaData.ImpliedNodeFormat;
        }
        if (sourceFileMetaData.ImpliedNodeFormat == ModuleKind.CommonJS &&
            (sourceFileMetaData.PackageJsonType == "commonjs" ||
                fileName.ExtensionIsOneOf([TsPathUtil.ExtensionCjs, TsPathUtil.ExtensionCts])))
        {
            return ModuleKind.CommonJS;
        }
        if (sourceFileMetaData.ImpliedNodeFormat == ModuleKind.ESNext &&
            (sourceFileMetaData.PackageJsonType == "module" ||
                fileName.ExtensionIsOneOf([TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionMts])))
        {
            return ModuleKind.ESNext;
        }
        return ModuleKind.None;
    }

    public static Node GetDeclarationContainer(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetDeclarationContainer");

    public static bool IsNonLocalAlias(Symbol symbol, SymbolFlags excludes) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNonLocalAlias");

    public static bool IsAliasSymbolDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAliasSymbolDeclaration");

    public static bool IsParseTreeNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsParseTreeNode");

    public static Node GetNodeAtPosition(SourceFile file, int position, bool includeJSDoc) =>
        throw new NotImplementedException("port: ast/utilities.go:GetNodeAtPosition");

    internal static bool nodeContainsPosition(Node node, int position) =>
        throw new NotImplementedException("port: ast/utilities.go:nodeContainsPosition");

    internal static (int index, int size) findImportOrRequire(string text, int start) =>
        throw new NotImplementedException("port: ast/utilities.go:findImportOrRequire");

    public static bool ForEachDynamicImportOrRequireCall(SourceFile file, bool includeTypeSpaceImports, bool requireStringLiteralLikeArgument, Func<Node, Node, bool> cb) =>
        throw new NotImplementedException("port: ast/utilities.go:ForEachDynamicImportOrRequireCall");

    public static bool IsRequireCall(Node node, bool requireStringLiteralLikeArgument) =>
        throw new NotImplementedException("port: ast/utilities.go:IsRequireCall");

    public static bool IsRequireVariableStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsRequireVariableStatement");

    public static string GetJSXImplicitImportBase(CompilerOptions compilerOptions, SourceFile file) =>
        throw new NotImplementedException("port: ast/utilities.go:GetJSXImplicitImportBase");

    public static string GetJSXRuntimeImport(string @base, CompilerOptions options) =>
        throw new NotImplementedException("port: ast/utilities.go:GetJSXRuntimeImport");

    public static Pragma GetPragmaFromSourceFile(SourceFile file, string name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetPragmaFromSourceFile");

    public static string GetPragmaArgument(Pragma pragma, string name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetPragmaArgument");

    public static bool IsVariableDeclarationInitializedToRequire(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVariableDeclarationInitializedToRequire");

    public static bool IsVariableDeclarationInitializedToBareOrAccessedRequire(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVariableDeclarationInitializedToBareOrAccessedRequire");

    internal static bool isVariableDeclarationInitializedWithRequireHelper(Node node, bool allowAccessedRequire) =>
        throw new NotImplementedException("port: ast/utilities.go:isVariableDeclarationInitializedWithRequireHelper");

    public static Node GetModuleSpecifierOfBareOrAccessedRequire(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetModuleSpecifierOfBareOrAccessedRequire");

    public static bool IsModuleExportsAccessExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleExportsAccessExpression");

    public static bool IsModuleExportsQualifiedName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleExportsQualifiedName");

    public static bool IsCheckJSEnabledForFile(SourceFile sourceFile, CompilerOptions compilerOptions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCheckJSEnabledForFile");

    public static bool IsPlainJSFile(SourceFile file, Tristate checkJs) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPlainJSFile");

    public static Node GetLeftmostAccessExpression(Node expr) =>
        throw new NotImplementedException("port: ast/utilities.go:GetLeftmostAccessExpression");

    public static bool IsTypeOnlyImportDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeOnlyImportDeclaration");

    internal static bool isTypeOnlyExportDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:isTypeOnlyExportDeclaration");

    public static bool IsTypeOnlyImportOrExportDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeOnlyImportOrExportDeclaration");

    public static bool IsExclusivelyTypeOnlyImportOrExport(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExclusivelyTypeOnlyImportOrExport");

    public static Node GetClassLikeDeclarationOfSymbol(Symbol symbol) =>
        throw new NotImplementedException("port: ast/utilities.go:GetClassLikeDeclarationOfSymbol");

    public static bool IsCallLikeExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCallLikeExpression");

    public static bool IsJsxCallLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJsxCallLike");

    public static bool IsCallLikeOrFunctionLikeExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCallLikeOrFunctionLikeExpression");

    public static bool NodeHasKind(Node node, Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeHasKind");

    public static bool IsContextualKeyword(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsContextualKeyword");

    public static bool IsThisInTypeQuery(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsThisInTypeQuery");

    public static bool IsLet(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLet");

    public static bool IsClassMemberModifier(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsClassMemberModifier");

    public static bool IsParameterPropertyModifier(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:IsParameterPropertyModifier");
}

public enum JSDeclarationKind
{
    None = 0,
    // module.exports = expr, except for module.exports = exports
    ModuleExports,
    // exports.name = expr
    // module.exports.name = expr
    ExportsProperty,
    // this.name = expr
    ThisProperty,
    // F.name = expr, F[name] = expr, in JS or TS file
    Property,
    // Object.defineProperty(x, 'name', { value: any, writable?: boolean (false by default) });
    // Object.defineProperty(x, 'name', { get: Function, set: Function });
    // Object.defineProperty(x, 'name', { get: Function });
    // Object.defineProperty(x, 'name', { set: Function });
    ObjectDefinePropertyValue,
    // Object.defineProperty(exports || module.exports, 'name', ...);
    ObjectDefinePropertyExports,
}

[Flags]
public enum SemanticMeaning : int
{
    None = 0,
    Value = 1 << 0,
    Type = 1 << 1,
    Namespace = 1 << 2,
    All = Value | Type | Namespace,
}

public enum ModuleInstanceState : int
{
    Unknown = 0,
    NonInstantiated = 1,
    Instantiated = 2,
    ConstEnumOnly = 3,
}
