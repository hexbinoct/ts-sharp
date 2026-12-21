// Ported from TypeScript v7.1.2: tsc/internal/ast/utilities.go (lines 1-1571, Go function order)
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
    // Atomic ids

    private static ulong nextNodeId;

    private static ulong nextSymbolId;

    private static ulong nextNodeBlockId;

    private static ulong nextSymbolBlockId;

    public const ulong BlockIdOffset = 0x1_0000_0000_0000;

    public const ulong BlockIdSize = CoreUtil.LinkPageSize;

    internal static ulong allocateNodeBlock() => Interlocked.Add(ref nextNodeBlockId, BlockIdSize) - BlockIdSize;

    internal static ulong allocateSymbolBlock() => Interlocked.Add(ref nextSymbolBlockId, BlockIdSize) - BlockIdSize;

    public static NodeId GetNodeId(Node node)
    {
        var id = Volatile.Read(ref node.id);
        if (id == 0)
        {
            // Worst case, we burn a few ids if we have to CAS.
            id = Interlocked.Increment(ref nextNodeId);
            var prev = Interlocked.CompareExchange(ref node.id, id, 0);
            if (prev != 0)
            {
                id = prev;
            }
        }
        return id;
    }

    public static SymbolId GetSymbolId(Symbol symbol)
    {
        var id = Volatile.Read(ref symbol.id);
        if (id == 0)
        {
            // Worst case, we burn a few ids if we have to CAS.
            id = Interlocked.Increment(ref nextSymbolId);
            var prev = Interlocked.CompareExchange(ref symbol.id, id, 0);
            if (prev != 0)
            {
                id = prev;
            }
        }
        return id;
    }

    // Go method (a *NodeIdGenerator).GetNodeId (line 58): see the type declared below the class.

    // Go method (a *SymbolIdGenerator).GetSymbolId (line 79): see the type declared below the class.

    public static SymbolTable GetSymbolTable(ref SymbolTable data)
    {
        if (data == null)
        {
            data = NewSymbolTable();
        }
        return data;
    }

    public static SymbolTable GetMembers(Symbol symbol, SymbolExtraArena arena) => GetSymbolTable(ref symbol.ensureExtra(arena).members);

    public static SymbolTable GetExports(Symbol symbol, SymbolExtraArena arena) => GetSymbolTable(ref symbol.ensureExtra(arena).exports);

    public static SymbolTable GetLocals(Node container)
    {
        // Go: GetSymbolTable(&container.LocalsContainerData().Locals). Locals is an interface property in C#, so the
        // get-or-create is written out.
        var data = container.LocalsContainerData();
        if (data.Locals == null)
        {
            data.Locals = NewSymbolTable();
        }
        return data.Locals;
    }

    public static bool NodeIsMissing(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeIsMissing");

    public static bool NodeIsPresent(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeIsPresent");

    public static bool NodeIsSynthesized(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeIsSynthesized");

    public static bool RangeIsSynthesized(TextRange loc) =>
        throw new NotImplementedException("port: ast/utilities.go:RangeIsSynthesized");

    public static bool PositionIsSynthesized(int pos) =>
        throw new NotImplementedException("port: ast/utilities.go:PositionIsSynthesized");

    public static Node FindLastVisibleNode(Node[] nodes) =>
        throw new NotImplementedException("port: ast/utilities.go:FindLastVisibleNode");

    public static bool NodeKindIs(Node node, params ReadOnlySpan<Kind> kinds) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeKindIs");

    public static bool IsModifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModifier");

    public static bool IsModifierLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModifierLike");

    public static bool IsCompoundAssignment(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCompoundAssignment");

    public static bool IsAssignmentExpression(Node node, bool excludeCompoundAssignment) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAssignmentExpression");

    public static Node GetRightMostAssignedExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetRightMostAssignedExpression");

    public static bool IsDestructuringAssignment(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDestructuringAssignment");

    public static bool IsObjectBindingOrAssignmentElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsObjectBindingOrAssignmentElement");

    public static bool IsArrayBindingOrAssignmentElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsArrayBindingOrAssignmentElement");

    public static bool IsBindingPattern(Node node) =>
        node.Kind == Kind.ObjectBindingPattern || node.Kind == Kind.ArrayBindingPattern;

    public static bool IsForInOrOfStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsForInOrOfStatement");

    public static bool IsAssignmentTarget(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAssignmentTarget");

    public static Node GetAssignmentTarget(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetAssignmentTarget");

    public static bool IsLogicalBinaryOperator(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLogicalBinaryOperator");

    public static bool IsLogicalOrCoalescingBinaryOperator(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLogicalOrCoalescingBinaryOperator");

    public static bool IsLogicalOrCoalescingBinaryExpression(Node expr) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLogicalOrCoalescingBinaryExpression");

    public static bool IsLogicalOrCoalescingAssignmentExpression(Node expr) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLogicalOrCoalescingAssignmentExpression");

    public static bool IsLogicalExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLogicalExpression");

    public static bool IsAccessor(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAccessor");

    public static bool IsPropertyNameLiteral(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPropertyNameLiteral");

    public static bool IsMemberName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsMemberName");

    public static bool IsEntityName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsEntityName");

    public static bool IsPropertyName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.StringLiteral:
            case Kind.NumericLiteral:
            case Kind.ComputedPropertyName:
                return true;
        }
        return false;
    }

    public static bool IsIdentifierName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsIdentifierName");

    public static bool IsPushOrUnshiftIdentifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPushOrUnshiftIdentifier");

    public static bool IsBooleanLiteral(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBooleanLiteral");

    public static bool IsLiteralExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLiteralExpression");

    public static bool IsStringLiteralLike(Node node)
    {
        switch (node.Kind)
        {
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
                return true;
        }
        return false;
    }

    public static bool IsStringOrNumericLiteralLike(Node node) => IsStringLiteralLike(node) || IsNumericLiteral(node);

    public static bool IsSignedNumericLiteral(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsSignedNumericLiteral");

    public static bool IsOptionalChain(Node node)
    {
        if ((node.Flags & NodeFlags.OptionalChain) != 0)
        {
            switch (node.Kind)
            {
                case Kind.PropertyAccessExpression:
                case Kind.ElementAccessExpression:
                case Kind.CallExpression:
                case Kind.NonNullExpression:
                    return true;
            }
        }
        return false;
    }

    internal static Node getQuestionDotToken(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:getQuestionDotToken");

    public static bool IsOptionalChainRoot(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsOptionalChainRoot");

    public static bool IsOutermostOptionalChain(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsOutermostOptionalChain");

    public static bool IsExpressionOfOptionalChainRoot(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExpressionOfOptionalChainRoot");

    public static bool IsNullishCoalesce(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNullishCoalesce");

    public static bool IsAssertionExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAssertionExpression");

    internal static bool isLeftHandSideExpressionKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:isLeftHandSideExpressionKind");

    public static bool IsLeftHandSideExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLeftHandSideExpression");

    internal static bool isUnaryExpressionKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:isUnaryExpressionKind");

    public static bool IsUnaryExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsUnaryExpression");

    internal static bool isExpressionKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:isExpressionKind");

    public static bool IsExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExpression");

    public static bool IsCommaExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCommaExpression");

    public static bool IsCommaSequence(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCommaSequence");

    public static bool IsIterationStatement(Node node, bool lookInLabeledStatements) =>
        throw new NotImplementedException("port: ast/utilities.go:IsIterationStatement");

    public static bool IsAccessExpression(Node node) =>
        node.Kind == Kind.PropertyAccessExpression || node.Kind == Kind.ElementAccessExpression;

    internal static bool isFunctionLikeDeclarationKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:isFunctionLikeDeclarationKind");

    public static bool IsFunctionLikeDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionLikeDeclaration");

    public static bool IsFunctionLikeKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionLikeKind");

    public static bool IsFunctionLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionLike");

    public static bool IsFunctionLikeOrClassStaticBlockDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionLikeOrClassStaticBlockDeclaration");

    public static bool IsFunctionOrSourceFile(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionOrSourceFile");

    public static bool IsClassLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsClassLike");

    public static bool IsClassOrInterfaceLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsClassOrInterfaceLike");

    public static bool IsClassElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsClassElement");

    public static bool IsMethodOrAccessor(Node node)
    {
        switch (node.Kind)
        {
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return true;
        }
        return false;
    }

    public static bool IsPrivateIdentifierClassElementDeclaration(Node node) =>
        (IsPropertyDeclaration(node) || IsMethodOrAccessor(node)) && IsPrivateIdentifier(node.Name());

    public static bool IsObjectLiteralOrClassExpressionMethodOrAccessor(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsObjectLiteralOrClassExpressionMethodOrAccessor");

    public static bool IsTypeElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeElement");

    public static bool IsObjectLiteralElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsObjectLiteralElement");

    public static bool IsObjectLiteralMethod(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsObjectLiteralMethod");

    public static bool IsAutoAccessorPropertyDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAutoAccessorPropertyDeclaration");

    public static bool IsParameterPropertyDeclaration(Node node, Node parent) =>
        throw new NotImplementedException("port: ast/utilities.go:IsParameterPropertyDeclaration");

    public static bool IsJsxChild(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJsxChild");

    public static bool IsJsxAttributeLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJsxAttributeLike");

    internal static bool isDeclarationStatementKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:isDeclarationStatementKind");

    public static bool IsDeclarationStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDeclarationStatement");

    internal static bool isStatementKindButNotDeclarationKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:isStatementKindButNotDeclarationKind");

    public static bool IsStatementButNotDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsStatementButNotDeclaration");

    public static bool IsStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsStatement");

    internal static bool isBlockStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:isBlockStatement");

    public static bool IsFunctionBlock(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionBlock");

    public static bool IsBlockOrCatchScoped(Node declaration) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBlockOrCatchScoped");

    public static bool IsCatchClauseVariableDeclarationOrBindingElement(Node declaration) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCatchClauseVariableDeclarationOrBindingElement");

    public static bool IsTypeNodeKind(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeNodeKind");

    public static bool IsTypeNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeNode");

    public static bool IsJSDocKind(Kind kind) => Kind.FirstJSDocNode <= kind && kind <= Kind.LastJSDocNode;

    public static bool IsJSDocTypeAssertion(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocTypeAssertion");

    public static bool IsPrologueDirective(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPrologueDirective");

    /// <summary>Determines whether node is an "outer expression" of the provided kinds</summary>
    public static bool IsOuterExpression(Node node, OuterExpressionKinds kinds)
    {
        switch (node.Kind)
        {
            case Kind.ParenthesizedExpression:
                return (kinds & OuterExpressionKinds.OEKParentheses) != 0 && !((kinds & OuterExpressionKinds.OEKExcludeJSDocTypeAssertion) != 0 && IsJSDocTypeAssertion(node));
            case Kind.TypeAssertionExpression:
            case Kind.AsExpression:
                return (kinds & OuterExpressionKinds.OEKTypeAssertions) != 0;
            case Kind.SatisfiesExpression:
                return (kinds & (OuterExpressionKinds.OEKExpressionsWithTypeArguments | OuterExpressionKinds.OEKSatisfies)) != 0;
            case Kind.ExpressionWithTypeArguments:
                return (kinds & OuterExpressionKinds.OEKExpressionsWithTypeArguments) != 0;
            case Kind.NonNullExpression:
                return (kinds & OuterExpressionKinds.OEKNonNullAssertions) != 0;
            case Kind.PartiallyEmittedExpression:
                return (kinds & OuterExpressionKinds.OEKPartiallyEmittedExpressions) != 0;
            case Kind.BinaryExpression:
                switch (node.AsBinaryExpression().OperatorToken.Kind)
                {
                    case Kind.EqualsToken:
                        return (kinds & OuterExpressionKinds.OEKAssignments) != 0;
                    case Kind.CommaToken:
                        return (kinds & OuterExpressionKinds.OEKComma) != 0;
                }
                break;
        }
        return false;
    }

    public static Node SkipOuterExpressions(Node node, OuterExpressionKinds kinds)
    {
        while (IsOuterExpression(node, kinds))
        {
            if (IsBinaryExpression(node))
            {
                node = node.AsBinaryExpression().Right;
            }
            else
            {
                node = node.Expression();
            }
        }
        return node;
    }

    public static Node SkipParentheses(Node node) => SkipOuterExpressions(node, OuterExpressionKinds.OEKParentheses);

    public static Node SkipTypeParentheses(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:SkipTypeParentheses");

    public static Node SkipPartiallyEmittedExpressions(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:SkipPartiallyEmittedExpressions");

    public static Node WalkUpParenthesizedExpressions(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:WalkUpParenthesizedExpressions");

    public static Node WalkUpParenthesizedTypes(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:WalkUpParenthesizedTypes");

    /// <summary>Walks up the parents of a node to find the containing SourceFile.</summary>
    public static SourceFile GetSourceFileOfNode(Node node)
    {
        while (node != null)
        {
            if (node.Kind == Kind.SourceFile)
            {
                return node.AsSourceFile();
            }
            node = node.Parent;
        }
        return null;
    }

    /// <summary>Go: newParentInChildrenSetter + SetParentInChildren (pooled closure) → allocation-free struct visitor.</summary>
    private struct ParentInChildrenSetter : INodeVisitor
    {
        private Node parent;

        public bool Visit(Node node)
        {
            if (parent != null)
            {
                node.Parent = parent;
            }
            var saveParent = parent;
            parent = node;
            node.ForEachChild(ref this);
            parent = saveParent;
            return false;
        }
    }

    public static void SetParentInChildren(Node node)
    {
        // PERF: Go pools a closure (sync.Pool); a struct visitor needs no allocation at all.
        var setter = new ParentInChildrenSetter();
        setter.Visit(node);
    }

    public static void SetImportsOfSourceFile(SourceFile node, Node[] imports) =>
        throw new NotImplementedException("port: ast/utilities.go:SetImportsOfSourceFile");

    public static Node FindAncestor(Node node, Func<Node, bool> callback) =>
        throw new NotImplementedException("port: ast/utilities.go:FindAncestor");

    public static Node[] FindManyAncestors(Node node, params ReadOnlySpan<Func<Node, bool>> callbacks) =>
        throw new NotImplementedException("port: ast/utilities.go:FindManyAncestors");

    public static Node FindAncestorKind(Node node, Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:FindAncestorKind");

    public static FindAncestorResult ToFindAncestorResult(bool b) =>
        throw new NotImplementedException("port: ast/utilities.go:ToFindAncestorResult");

    public static Node FindAncestorOrQuit(Node node, Func<Node, FindAncestorResult> callback) =>
        throw new NotImplementedException("port: ast/utilities.go:FindAncestorOrQuit");

    public static bool IsNodeDescendantOf(Node node, Node ancestor) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNodeDescendantOf");

    public static ModifierFlags ModifierToFlag(Kind token)
    {
        switch (token)
        {
            case Kind.StaticKeyword:
                return ModifierFlags.Static;
            case Kind.PublicKeyword:
                return ModifierFlags.Public;
            case Kind.ProtectedKeyword:
                return ModifierFlags.Protected;
            case Kind.PrivateKeyword:
                return ModifierFlags.Private;
            case Kind.AbstractKeyword:
                return ModifierFlags.Abstract;
            case Kind.AccessorKeyword:
                return ModifierFlags.Accessor;
            case Kind.ExportKeyword:
                return ModifierFlags.Export;
            case Kind.DeclareKeyword:
                return ModifierFlags.Ambient;
            case Kind.ConstKeyword:
                return ModifierFlags.Const;
            case Kind.DefaultKeyword:
                return ModifierFlags.Default;
            case Kind.AsyncKeyword:
                return ModifierFlags.Async;
            case Kind.ReadonlyKeyword:
                return ModifierFlags.Readonly;
            case Kind.OverrideKeyword:
                return ModifierFlags.Override;
            case Kind.InKeyword:
                return ModifierFlags.In;
            case Kind.OutKeyword:
                return ModifierFlags.Out;
            case Kind.Decorator:
                return ModifierFlags.Decorator;
        }
        return ModifierFlags.None;
    }

    public static ModifierFlags ModifiersToFlags(Node[] modifiers)
    {
        ModifierFlags flags = 0;
        if (modifiers != null)
        {
            foreach (var modifier in modifiers)
            {
                flags |= ModifierToFlag(modifier.Kind);
            }
        }
        return flags;
    }

    public static bool HasSyntacticModifier(Node node, ModifierFlags flags) => (node.ModifierFlags() & flags) != 0;

    public static bool HasAccessorModifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasAccessorModifier");

    public static bool HasStaticModifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:HasStaticModifier");

    public static bool IsStatic(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsStatic");

    public static bool CanHaveSymbol(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:CanHaveSymbol");

    public static bool CanHaveIllegalDecorators(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:CanHaveIllegalDecorators");

    public static bool CanHaveIllegalModifiers(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:CanHaveIllegalModifiers");

    public static bool CanHaveModifiers(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:CanHaveModifiers");

    public static bool CanHaveDecorators(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:CanHaveDecorators");

    public static bool IsFunctionOrModuleBlock(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionOrModuleBlock");

    public static bool IsFunctionExpressionOrArrowFunction(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsFunctionExpressionOrArrowFunction");

    public static bool ForEachReturnStatement(Node body, Func<Node, bool> visitor) =>
        throw new NotImplementedException("port: ast/utilities.go:ForEachReturnStatement");

    public static Node GetRootDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetRootDeclaration");

    public static ModifierFlags GetCombinedModifierFlags(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetCombinedModifierFlags");

    public static NodeFlags GetCombinedNodeFlags(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetCombinedNodeFlags");

    public static bool IsVarAwaitUsing(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVarAwaitUsing");

    public static bool IsVarUsing(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVarUsing");

    public static Node GetJSDocDeprecatedTag(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetJSDocDeprecatedTag");

    public static bool IsDeprecatedDeclaration(Node declaration) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDeprecatedDeclaration");

    public static bool IsDeprecatedDeclarationWithCachedFlags(Node declaration, NodeFlags combinedFlags) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDeprecatedDeclarationWithCachedFlags");

    public static bool IsVarConst(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVarConst");

    public static bool IsVarConstLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVarConstLike");

    public static bool IsVarLet(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVarLet");

    public static bool IsImportMeta(Node node)
    {
        if (node.Kind == Kind.MetaProperty)
        {
            return node.AsMetaProperty().KeywordToken == Kind.ImportKeyword && node.AsMetaProperty().Name().Text() == "meta";
        }
        return false;
    }

    public static Node WalkUpBindingElementsAndPatterns(Node binding) =>
        throw new NotImplementedException("port: ast/utilities.go:WalkUpBindingElementsAndPatterns");

    public static bool IsSourceFileJS(SourceFile file) => file.ScriptKind == ScriptKind.JS || file.ScriptKind == ScriptKind.JSX;

    public static bool IsInJSFile(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInJSFile");

    public static bool IsDeclaration(Node node)
    {
        if (node.Kind == Kind.TypeParameter)
        {
            return node.Parent != null;
        }
        return IsDeclarationNode(node);
    }

    public static bool IsDeclarationName(Node name) =>
        !IsSourceFile(name) && !IsBindingPattern(name) && IsDeclaration(name.Parent) && name.Parent.Name() == name;

    public static bool IsDeclarationNameOrImportPropertyName(Node name) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDeclarationNameOrImportPropertyName");

    public static bool IsLiteralComputedPropertyDeclarationName(Node node) =>
        IsStringOrNumericLiteralLike(node) &&
        node.Parent.Kind == Kind.ComputedPropertyName &&
        IsDeclaration(node.Parent.Parent);

    public static bool IsExternalModuleImportEqualsDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExternalModuleImportEqualsDeclaration");

    public static bool IsModuleOrEnumDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleOrEnumDeclaration");

    public static bool IsLiteralImportTypeNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLiteralImportTypeNode");

    public static bool IsJsxTagName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJsxTagName");

    public static bool IsImportOrExportSpecifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsImportOrExportSpecifier");

    public static bool IsVoidZero(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVoidZero");

    public static bool IsExportsIdentifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExportsIdentifier");

    public static bool IsModuleIdentifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleIdentifier");

    public static bool IsThisIdentifier(Node node) => IsIdentifier(node) && node.Text() == "this";

    public static bool IsThisParameter(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsThisParameter");

    public static bool IsBindableStaticAccessExpression(Node node, bool excludeThisKeyword) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBindableStaticAccessExpression");

    public static bool IsBindableStaticElementAccessExpression(Node node, bool excludeThisKeyword) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBindableStaticElementAccessExpression");

    public static bool IsPrototypeAccess(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPrototypeAccess");

    public static bool IsLiteralLikeElementAccess(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLiteralLikeElementAccess");

    public static bool IsBindableStaticNameExpression(Node node, bool excludeThisKeyword) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBindableStaticNameExpression");

    public static Node GetElementOrPropertyAccessName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAccessExpression:
                if (IsIdentifier(node.Name()))
                {
                    return node.Name();
                }
                return null;
            case Kind.ElementAccessExpression:
                var arg = SkipParentheses(node.AsElementAccessExpression().ArgumentExpression);
                if (IsStringOrNumericLiteralLike(arg))
                {
                    return arg;
                }
                return null;
        }
        throw new InvalidOperationException("Unhandled case in GetElementOrPropertyAccessName");
    }

    public static Node GetInitializerOfBinaryExpression(Node expr) =>
        throw new NotImplementedException("port: ast/utilities.go:GetInitializerOfBinaryExpression");

    public static bool IsExpressionWithTypeArgumentsInClassExtendsClause(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExpressionWithTypeArgumentsInClassExtendsClause");

    public static Node TryGetClassExtendingExpressionWithTypeArguments(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:TryGetClassExtendingExpressionWithTypeArguments");

    public static (Node @class, bool isImplements) TryGetClassImplementingOrExtendingHeritageClauseElement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:TryGetClassImplementingOrExtendingHeritageClauseElement");

    public static Node GetNameOfDeclaration(Node declaration)
    {
        if (declaration == null)
        {
            return null;
        }
        var nonAssignedName = GetNonAssignedNameOfDeclaration(declaration);
        if (nonAssignedName != null)
        {
            return nonAssignedName;
        }
        if (IsFunctionExpression(declaration) || IsArrowFunction(declaration) || IsClassExpression(declaration))
        {
            return GetAssignedName(declaration);
        }
        return null;
    }

    public static Node GetNonAssignedNameOfDeclaration(Node declaration)
    {
        // !!!
        switch (declaration.Kind)
        {
            case Kind.BinaryExpression:
            case Kind.CallExpression:
                switch (GetAssignmentDeclarationKind(declaration))
                {
                    case JSDeclarationKind.Property:
                    case JSDeclarationKind.ThisProperty:
                    case JSDeclarationKind.ExportsProperty:
                    {
                        var left = declaration.AsBinaryExpression().Left;
                        var name = GetElementOrPropertyAccessName(left);
                        if (name != null)
                        {
                            return name;
                        }
                        return left;
                    }
                    case JSDeclarationKind.ObjectDefinePropertyValue:
                    case JSDeclarationKind.ObjectDefinePropertyExports:
                        return declaration.Arguments()[1];
                }
                return null;
            case Kind.ExportAssignment:
            {
                var expr = declaration.Expression();
                if (IsIdentifier(expr))
                {
                    return expr;
                }
                return null;
            }
        }
        return declaration.Name();
    }

    public static Node GetAssignedName(Node node)
    {
        var parent = node.Parent;
        if (parent != null)
        {
            switch (parent.Kind)
            {
                case Kind.PropertyAssignment:
                    return parent.AsPropertyAssignment().Name();
                case Kind.BindingElement:
                    return parent.AsBindingElement().Name();
                case Kind.BinaryExpression:
                    if (node == parent.AsBinaryExpression().Right)
                    {
                        var left = parent.AsBinaryExpression().Left;
                        switch (left.Kind)
                        {
                            case Kind.Identifier:
                                return left;
                            case Kind.PropertyAccessExpression:
                                return left.AsPropertyAccessExpression().Name();
                            case Kind.ElementAccessExpression:
                                var arg = SkipParentheses(left.AsElementAccessExpression().ArgumentExpression);
                                if (IsStringOrNumericLiteralLike(arg))
                                {
                                    return arg;
                                }
                                break;
                        }
                    }
                    break;
                case Kind.VariableDeclaration:
                    var name = parent.AsVariableDeclaration().Name();
                    if (IsIdentifier(name))
                    {
                        return name;
                    }
                    break;
            }
        }
        return null;
    }
}


public enum FindAncestorResult : int
{
    False = 0,
    True = 1,
    Quit = 2,
}

[Flags]
public enum OuterExpressionKinds : ushort
{
    OEKParentheses = 1 << 0,
    OEKTypeAssertions = 1 << 1,
    OEKNonNullAssertions = 1 << 2,
    OEKPartiallyEmittedExpressions = 1 << 3,
    OEKExpressionsWithTypeArguments = 1 << 4,
    OEKSatisfies = 1 << 5,
    OEKExcludeJSDocTypeAssertion = 1 << 6,
    OEKAssignments = 1 << 7,
    OEKComma = 1 << 8,
    OEKAssertions = OEKTypeAssertions | OEKNonNullAssertions | OEKSatisfies,
    OEKAll = OEKParentheses | OEKAssertions | OEKPartiallyEmittedExpressions | OEKExpressionsWithTypeArguments,
    OEKAllExceptAssertionsOrExpressionsWithTypeArguments = OEKAll & ~OEKAssertions & ~OEKExpressionsWithTypeArguments,
    OEKExpressionTypePassthrough = OEKParentheses | OEKAssignments | OEKComma,
}


/// <summary>Go: NodeIdGenerator (block-allocated ids for a single-threaded owner).</summary>
public sealed class NodeIdGenerator
{
    private ulong nextId;
    private ulong lastId;

    public NodeId GetNodeId(Node node)
    {
        var id = Volatile.Read(ref node.id);
        if (id == 0)
        {
            if (nextId == lastId)
            {
                nextId = AstUtil.allocateNodeBlock();
                lastId = nextId + AstUtil.BlockIdSize;
            }
            id = nextId + AstUtil.BlockIdOffset;
            nextId++;
            var prev = Interlocked.CompareExchange(ref node.id, id, 0);
            if (prev != 0)
            {
                id = prev;
            }
        }
        return id;
    }
}

/// <summary>Go: SymbolIdGenerator (block-allocated ids for a single-threaded owner).</summary>
public sealed class SymbolIdGenerator
{
    private ulong nextId;
    private ulong lastId;

    public SymbolId GetSymbolId(Symbol symbol)
    {
        var id = Volatile.Read(ref symbol.id);
        if (id == 0)
        {
            if (nextId == lastId)
            {
                nextId = AstUtil.allocateSymbolBlock();
                lastId = nextId + AstUtil.BlockIdSize;
            }
            id = nextId + AstUtil.BlockIdOffset;
            nextId++;
            var prev = Interlocked.CompareExchange(ref symbol.id, id, 0);
            if (prev != 0)
            {
                id = prev;
            }
        }
        return id;
    }
}
