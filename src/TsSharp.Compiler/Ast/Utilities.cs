// Ported from TypeScript v7.1.2: tsc/internal/ast/utilities.go (lines 1-1571, Go function order)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
        var id = readNodeId(node);
        if (id == 0)
        {
            // Worst case, we burn a few ids if we have to CAS.
            id = setNodeId(node, Interlocked.Increment(ref nextNodeId));
        }
        return id;
    }

    // Node.idAndKind has 46 bits for an id: 45 of a number, and one that tells a block-allocated id, which stands for
    // BlockIdOffset. The numbers are far below 2^45.

    private const int packedIdShift = 18;
    private const ulong packedBlockBit = 1UL << 63;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static NodeId readNodeId(Node node)
    {
        var word = Volatile.Read(ref node.idAndKind);
        var id = (word & ~packedBlockBit) >> packedIdShift;
        return (long)word < 0 ? id + BlockIdOffset : id;
    }

    /// <summary>Gives the node this id unless it has one, and returns the id that it has then.</summary>
    internal static NodeId setNodeId(Node node, NodeId id)
    {
        var packed = id >= BlockIdOffset ? (id - BlockIdOffset) << packedIdShift | packedBlockBit : id << packedIdShift;
        var word = Volatile.Read(ref node.idAndKind);
        while (word >> packedIdShift == 0)
        {
            var previous = Interlocked.CompareExchange(ref node.idAndKind, word | packed, word);
            if (previous == word)
            {
                return id;
            }
            word = previous; // another thread has assigned an id or set a mark
        }
        return readNodeId(node);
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

    /// <summary>Determines if a node is missing (either `nil` or empty)</summary>
    public static bool NodeIsMissing(Node node) =>
        node == null || node.Loc.Pos == node.Loc.End && node.Loc.Pos >= 0 && node.Kind != Kind.EndOfFile;

    /// <summary>Determines if a node is present</summary>
    public static bool NodeIsPresent(Node node) => !NodeIsMissing(node);

    /// <summary>Determines if a node contains synthetic positions</summary>
    public static bool NodeIsSynthesized(Node node) => PositionIsSynthesized(node.Loc.Pos) || PositionIsSynthesized(node.Loc.End);

    public static bool RangeIsSynthesized(TextRange loc) => PositionIsSynthesized(loc.Pos) || PositionIsSynthesized(loc.End);

    /// <summary>Determines whether a position is synthetic</summary>
    public static bool PositionIsSynthesized(int pos) => pos < 0;

    public static Node FindLastVisibleNode(ReadOnlySpan<Node> nodes)
    {
        var fromEnd = 1;
        while (fromEnd <= nodes.Length && (nodes[nodes.Length - fromEnd].Flags & NodeFlags.Reparsed) != 0)
        {
            fromEnd++;
        }
        if (fromEnd <= nodes.Length)
        {
            return nodes[nodes.Length - fromEnd];
        }
        return null;
    }

    public static bool NodeKindIs(Node node, params ReadOnlySpan<Kind> kinds) => kinds.Contains(node.Kind);

    public static bool IsModifier(Node node) => IsModifierKind(node.Kind);

    public static bool IsModifierLike(Node node) => IsModifier(node) || IsDecorator(node);

    public static bool IsCompoundAssignment(Kind token) => token >= Kind.FirstCompoundAssignment && token <= Kind.LastCompoundAssignment;

    public static bool IsAssignmentExpression(Node node, bool excludeCompoundAssignment)
    {
        if (node.Kind == Kind.BinaryExpression)
        {
            var expr = node.AsBinaryExpression();
            return (expr.OperatorToken.Kind == Kind.EqualsToken || !excludeCompoundAssignment && IsAssignmentOperator(expr.OperatorToken.Kind)) &&
                IsLeftHandSideExpression(expr.Left);
        }
        return false;
    }

    public static Node GetRightMostAssignedExpression(Node node)
    {
        while (IsAssignmentExpression(node, false /*excludeCompoundAssignment*/))
        {
            node = node.AsBinaryExpression().Right;
        }
        return node;
    }

    public static bool IsDestructuringAssignment(Node node)
    {
        if (IsAssignmentExpression(node, true /*excludeCompoundAssignment*/))
        {
            var kind = node.AsBinaryExpression().Left.Kind;
            return kind == Kind.ObjectLiteralExpression || kind == Kind.ArrayLiteralExpression;
        }
        return false;
    }

    public static bool IsObjectBindingOrAssignmentElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.BindingElement:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.SpreadAssignment:
                return true;
        }
        return false;
    }

    public static bool IsArrayBindingOrAssignmentElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.BindingElement:
            case Kind.OmittedExpression:
            case Kind.SpreadElement:
            case Kind.ArrayLiteralExpression:
            case Kind.ObjectLiteralExpression:
            case Kind.Identifier:
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
                return true;
        }
        return IsAssignmentExpression(node, true /*excludeCompoundAssignment*/);
    }

    public static bool IsBindingPattern(Node node) =>
        node.Kind == Kind.ObjectBindingPattern || node.Kind == Kind.ArrayBindingPattern;

    public static bool IsForInOrOfStatement(Node node) =>
        node != null && (node.Kind == Kind.ForInStatement || node.Kind == Kind.ForOfStatement);

    /// <summary>
    /// A node is an assignment target if it is on the left hand side of an '=' token, if it is parented by a property
    /// assignment in an object literal that is an assignment target, or if it is parented by an array literal that is
    /// an assignment target. Examples include 'a = xxx', '{ p: a } = xxx', '[{ a }] = xxx'.
    /// (Note that `p` is not a target in the above examples, only `a`.)
    /// </summary>
    public static bool IsAssignmentTarget(Node node) => GetAssignmentTarget(node) != null;

    /// <summary>
    /// Returns the BinaryExpression, PrefixUnaryExpression, PostfixUnaryExpression, or ForInOrOfStatement that references
    /// the given node as an assignment target
    /// </summary>
    public static Node GetAssignmentTarget(Node node)
    {
        while (true)
        {
            var parent = node.Parent;
            switch (parent.Kind)
            {
                case Kind.BinaryExpression:
                    if (IsAssignmentOperator(parent.AsBinaryExpression().OperatorToken.Kind) && parent.AsBinaryExpression().Left == node)
                    {
                        return parent;
                    }
                    return null;
                case Kind.PrefixUnaryExpression:
                    if (parent.AsPrefixUnaryExpression().Operator == Kind.PlusPlusToken || parent.AsPrefixUnaryExpression().Operator == Kind.MinusMinusToken)
                    {
                        return parent;
                    }
                    return null;
                case Kind.PostfixUnaryExpression:
                    if (parent.AsPostfixUnaryExpression().Operator == Kind.PlusPlusToken || parent.AsPostfixUnaryExpression().Operator == Kind.MinusMinusToken)
                    {
                        return parent;
                    }
                    return null;
                case Kind.ForInStatement:
                case Kind.ForOfStatement:
                    if (parent.Initializer() == node)
                    {
                        return parent;
                    }
                    return null;
                case Kind.ParenthesizedExpression:
                case Kind.ArrayLiteralExpression:
                case Kind.SpreadElement:
                case Kind.NonNullExpression:
                    node = parent;
                    break;
                case Kind.SpreadAssignment:
                    node = parent.Parent;
                    break;
                case Kind.ShorthandPropertyAssignment:
                    if (parent.AsShorthandPropertyAssignment().Name() != node)
                    {
                        return null;
                    }
                    node = parent.Parent;
                    break;
                case Kind.PropertyAssignment:
                    if (parent.AsPropertyAssignment().Name() == node)
                    {
                        return null;
                    }
                    node = parent.Parent;
                    break;
                default:
                    return null;
            }
        }
    }

    public static bool IsLogicalBinaryOperator(Kind token) => token == Kind.BarBarToken || token == Kind.AmpersandAmpersandToken;

    public static bool IsLogicalOrCoalescingBinaryOperator(Kind token) => IsLogicalBinaryOperator(token) || token == Kind.QuestionQuestionToken;

    public static bool IsLogicalOrCoalescingBinaryExpression(Node expr) =>
        IsBinaryExpression(expr) && IsLogicalOrCoalescingBinaryOperator(expr.AsBinaryExpression().OperatorToken.Kind);

    public static bool IsLogicalOrCoalescingAssignmentExpression(Node expr) =>
        IsBinaryExpression(expr) && IsLogicalOrCoalescingAssignmentOperator(expr.AsBinaryExpression().OperatorToken.Kind);

    public static bool IsLogicalExpression(Node node)
    {
        while (true)
        {
            if (node.Kind == Kind.ParenthesizedExpression)
            {
                node = node.Expression();
            }
            else if (node.Kind == Kind.PrefixUnaryExpression && node.AsPrefixUnaryExpression().Operator == Kind.ExclamationToken)
            {
                node = node.AsPrefixUnaryExpression().Operand;
            }
            else
            {
                return IsLogicalOrCoalescingBinaryExpression(node);
            }
        }
    }

    public static bool IsAccessor(Node node) => node.Kind == Kind.GetAccessor || node.Kind == Kind.SetAccessor;

    public static bool IsPropertyNameLiteral(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
                return true;
        }
        return false;
    }

    public static bool IsMemberName(Node node) => node.Kind == Kind.Identifier || node.Kind == Kind.PrivateIdentifier;

    public static bool IsEntityName(Node node) => node.Kind == Kind.Identifier || node.Kind == Kind.QualifiedName;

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

    /// <summary>Return true if the given identifier is classified as an IdentifierName by inspecting the parent of the node</summary>
    public static bool IsIdentifierName(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.EnumMember:
            case Kind.PropertyAssignment:
            case Kind.PropertyAccessExpression:
                return parent.Name() == node;
            case Kind.QualifiedName:
                return parent.AsQualifiedName().Right == node;
            case Kind.BindingElement:
                return parent.PropertyName() == node;
            case Kind.ImportSpecifier:
                return parent.PropertyName() == node;
            case Kind.ExportSpecifier:
            case Kind.JsxAttribute:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxOpeningElement:
            case Kind.JsxClosingElement:
                return true;
        }
        return false;
    }

    public static bool IsPushOrUnshiftIdentifier(Node node)
    {
        var text = node.Text();
        return text == "push" || text == "unshift";
    }

    public static bool IsBooleanLiteral(Node node) => node.Kind == Kind.TrueKeyword || node.Kind == Kind.FalseKeyword;

    public static bool IsLiteralExpression(Node node) => IsLiteralKind(node.Kind);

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

    public static bool IsSignedNumericLiteral(Node node)
    {
        if (node.Kind == Kind.PrefixUnaryExpression)
        {
            var unary = node.AsPrefixUnaryExpression();
            return (unary.Operator == Kind.PlusToken || unary.Operator == Kind.MinusToken) && IsNumericLiteral(unary.Operand);
        }
        return false;
    }

    /// <summary>Determines if a node is part of an OptionalChain</summary>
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

    internal static Node getQuestionDotToken(Node node) => node.QuestionDotToken();

    /// <summary>Determines if node is the root expression of an OptionalChain</summary>
    public static bool IsOptionalChainRoot(Node node) =>
        IsOptionalChain(node) && !IsNonNullExpression(node) && getQuestionDotToken(node) != null;

    /// <summary>
    /// Determines whether a node is the outermost `OptionalChain` in an ECMAScript `OptionalExpression`:
    ///
    ///  1. For `a?.b.c`, the outermost chain is `a?.b.c` (`c` is the end of the chain starting at `a?.`)
    ///  2. For `a?.b!`, the outermost chain is `a?.b` (`b` is the end of the chain starting at `a?.`)
    ///  3. For `(a?.b.c).d`, the outermost chain is `a?.b.c` (`c` is the end of the chain starting at `a?.` since parens end the chain)
    ///  4. For `a?.b.c?.d`, both `a?.b.c` and `a?.b.c?.d` are outermost (`c` is the end of the chain starting at `a?.`, and `d` is
    ///     the end of the chain starting at `c?.`)
    ///  5. For `a?.(b?.c).d`, both `b?.c` and `a?.(b?.c)d` are outermost (`c` is the end of the chain starting at `b`, and `d` is
    ///     the end of the chain starting at `a?.`)
    /// </summary>
    public static bool IsOutermostOptionalChain(Node node)
    {
        var parent = node.Parent;
        return !IsOptionalChain(parent) || // cases 1, 2, and 3
            IsOptionalChainRoot(parent) || // case 4
            node != parent.Expression(); // case 5
    }

    /// <summary>Determines whether a node is the expression preceding an optional chain (i.e. `a` in `a?.b`).</summary>
    public static bool IsExpressionOfOptionalChainRoot(Node node) =>
        IsOptionalChainRoot(node.Parent) && node.Parent.Expression() == node;

    public static bool IsNullishCoalesce(Node node) =>
        node.Kind == Kind.BinaryExpression && node.AsBinaryExpression().OperatorToken.Kind == Kind.QuestionQuestionToken;

    public static bool IsAssertionExpression(Node node)
    {
        var kind = node.Kind;
        return kind == Kind.TypeAssertionExpression || kind == Kind.AsExpression;
    }

    internal static bool isLeftHandSideExpressionKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            case Kind.NewExpression:
            case Kind.CallExpression:
            case Kind.JsxElement:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxFragment:
            case Kind.TaggedTemplateExpression:
            case Kind.ArrayLiteralExpression:
            case Kind.ParenthesizedExpression:
            case Kind.ObjectLiteralExpression:
            case Kind.ClassExpression:
            case Kind.FunctionExpression:
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.RegularExpressionLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateExpression:
            case Kind.FalseKeyword:
            case Kind.NullKeyword:
            case Kind.ThisKeyword:
            case Kind.TrueKeyword:
            case Kind.SuperKeyword:
            case Kind.NonNullExpression:
            case Kind.ExpressionWithTypeArguments:
            case Kind.MetaProperty:
            case Kind.ImportKeyword:
                return true;
        }
        return false;
    }

    /// <summary>Determines whether a node is a LeftHandSideExpression based only on its kind.</summary>
    public static bool IsLeftHandSideExpression(Node node) => isLeftHandSideExpressionKind(SkipPartiallyEmittedExpressions(node).Kind);

    internal static bool isUnaryExpressionKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.PrefixUnaryExpression:
            case Kind.PostfixUnaryExpression:
            case Kind.DeleteExpression:
            case Kind.TypeOfExpression:
            case Kind.VoidExpression:
            case Kind.AwaitExpression:
            case Kind.TypeAssertionExpression:
                return true;
        }
        return isLeftHandSideExpressionKind(kind);
    }

    /// <summary>Determines whether a node is a UnaryExpression based only on its kind.</summary>
    public static bool IsUnaryExpression(Node node) => isUnaryExpressionKind(SkipPartiallyEmittedExpressions(node).Kind);

    internal static bool isExpressionKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.ConditionalExpression:
            case Kind.YieldExpression:
            case Kind.ArrowFunction:
            case Kind.BinaryExpression:
            case Kind.SpreadElement:
            case Kind.AsExpression:
            case Kind.OmittedExpression:
            case Kind.PartiallyEmittedExpression:
            case Kind.SatisfiesExpression:
                return true;
        }
        return isUnaryExpressionKind(kind);
    }

    /// <summary>Determines whether a node is an expression based only on its kind.</summary>
    public static bool IsExpression(Node node) => isExpressionKind(SkipPartiallyEmittedExpressions(node).Kind);

    public static bool IsCommaExpression(Node node) =>
        node.Kind == Kind.BinaryExpression && node.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken;

    public static bool IsCommaSequence(Node node) => IsCommaExpression(node);

    public static bool IsIterationStatement(Node node, bool lookInLabeledStatements)
    {
        switch (node.Kind)
        {
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.DoStatement:
            case Kind.WhileStatement:
                return true;
            case Kind.LabeledStatement:
                return lookInLabeledStatements && IsIterationStatement(node.Statement(), lookInLabeledStatements);
        }

        return false;
    }

    /// <summary>Determines if a node is a property or element access expression</summary>
    public static bool IsAccessExpression(Node node) =>
        node.Kind == Kind.PropertyAccessExpression || node.Kind == Kind.ElementAccessExpression;

    internal static bool isFunctionLikeDeclarationKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.MethodDeclaration:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
                return true;
        }
        return false;
    }

    /// <summary>Determines if a node is function-like (but is not a signature declaration)</summary>
    public static bool IsFunctionLikeDeclaration(Node node) =>
        // TODO(rbuckton): Move `node != nil` test to call sites
        node != null && isFunctionLikeDeclarationKind(node.Kind);

    public static bool IsFunctionLikeKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.MethodSignature:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.IndexSignature:
            case Kind.FunctionType:
            case Kind.ConstructorType:
                return true;
        }
        return isFunctionLikeDeclarationKind(kind);
    }

    /// <summary>Determines if a node is function- or signature-like.</summary>
    public static bool IsFunctionLike(Node node) =>
        // TODO(rbuckton): Move `node != nil` test to call sites
        node != null && IsFunctionLikeKind(node.Kind);

    public static bool IsFunctionLikeOrClassStaticBlockDeclaration(Node node) =>
        node != null && (IsFunctionLike(node) || IsClassStaticBlockDeclaration(node));

    public static bool IsFunctionOrSourceFile(Node node) => IsFunctionLike(node) || IsSourceFile(node);

    public static bool IsClassLike(Node node) => node.Kind == Kind.ClassDeclaration || node.Kind == Kind.ClassExpression;

    public static bool IsClassOrInterfaceLike(Node node) =>
        node.Kind == Kind.ClassDeclaration || node.Kind == Kind.ClassExpression || node.Kind == Kind.InterfaceDeclaration;

    public static bool IsClassElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Constructor:
            case Kind.PropertyDeclaration:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.IndexSignature:
            case Kind.ClassStaticBlockDeclaration:
            case Kind.SemicolonClassElement:
                return true;
        }
        return false;
    }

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

    public static bool IsObjectLiteralOrClassExpressionMethodOrAccessor(Node node)
    {
        var kind = node.Kind;
        return (kind == Kind.MethodDeclaration || kind == Kind.GetAccessor || kind == Kind.SetAccessor) &&
            (node.Parent.Kind == Kind.ObjectLiteralExpression || node.Parent.Kind == Kind.ClassExpression);
    }

    public static bool IsTypeElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ConstructSignature:
            case Kind.CallSignature:
            case Kind.PropertySignature:
            case Kind.MethodSignature:
            case Kind.IndexSignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.NotEmittedTypeElement:
                return true;
        }
        return false;
    }

    public static bool IsObjectLiteralElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.SpreadAssignment:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return true;
        }
        return false;
    }

    public static bool IsObjectLiteralMethod(Node node) =>
        node != null && node.Kind == Kind.MethodDeclaration && node.Parent.Kind == Kind.ObjectLiteralExpression;

    public static bool IsAutoAccessorPropertyDeclaration(Node node) => IsPropertyDeclaration(node) && HasAccessorModifier(node);

    public static bool IsParameterPropertyDeclaration(Node node, Node parent) =>
        IsParameterDeclaration(node) && HasSyntacticModifier(node, ModifierFlags.ParameterPropertyModifier) && parent.Kind == Kind.Constructor;

    public static bool IsJsxChild(Node node)
    {
        switch (node.Kind)
        {
            case Kind.JsxElement:
            case Kind.JsxExpression:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxText:
            case Kind.JsxFragment:
                return true;
        }
        return false;
    }

    public static bool IsJsxAttributeLike(Node node) => IsJsxAttribute(node) || IsJsxSpreadAttribute(node);

    internal static bool isDeclarationStatementKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.FunctionDeclaration:
            case Kind.MissingDeclaration:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.EnumDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ImportEqualsDeclaration:
            case Kind.ExportDeclaration:
            case Kind.ExportAssignment:
            case Kind.NamespaceExportDeclaration:
                return true;
        }
        return false;
    }

    /// <summary>
    /// Determines whether a node is a DeclarationStatement. Ideally this does not use Parent pointers, but it may use them
    /// to rule out a Block node that is part of `try` or `catch` or is the Block-like body of a function.
    ///
    /// NOTE: ECMA262 would just call this a Declaration
    /// </summary>
    public static bool IsDeclarationStatement(Node node) => isDeclarationStatementKind(node.Kind);

    internal static bool isStatementKindButNotDeclarationKind(Kind kind)
    {
        switch (kind)
        {
            case Kind.BreakStatement:
            case Kind.ContinueStatement:
            case Kind.DebuggerStatement:
            case Kind.DoStatement:
            case Kind.ExpressionStatement:
            case Kind.EmptyStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.ForStatement:
            case Kind.IfStatement:
            case Kind.LabeledStatement:
            case Kind.ReturnStatement:
            case Kind.SwitchStatement:
            case Kind.ThrowStatement:
            case Kind.TryStatement:
            case Kind.VariableStatement:
            case Kind.WhileStatement:
            case Kind.WithStatement:
            case Kind.NotEmittedStatement:
                return true;
        }
        return false;
    }

    /// <summary>
    /// Determines whether a node is a Statement that is not also a Declaration. Ideally this does not use Parent pointers,
    /// but it may use them to rule out a Block node that is part of `try` or `catch` or is the Block-like body of a function.
    ///
    /// NOTE: ECMA262 would just call this a Statement
    /// </summary>
    public static bool IsStatementButNotDeclaration(Node node) => isStatementKindButNotDeclarationKind(node.Kind);

    /// <summary>
    /// Determines whether a node is a Statement. Ideally this does not use Parent pointers, but it may use
    /// them to rule out a Block node that is part of `try` or `catch` or is the Block-like body of a function.
    ///
    /// NOTE: ECMA262 would call this either a StatementListItem or ModuleListItem
    /// </summary>
    public static bool IsStatement(Node node)
    {
        var kind = node.Kind;
        return isStatementKindButNotDeclarationKind(kind) || isDeclarationStatementKind(kind) || isBlockStatement(node);
    }

    /// <summary>
    /// Determines whether a node is a BlockStatement. If parents are available, this ensures the Block is
    /// not part of a `try` statement, `catch` clause, or the Block-like body of a function
    /// </summary>
    internal static bool isBlockStatement(Node node)
    {
        if (node.Kind != Kind.Block)
        {
            return false;
        }
        if (node.Parent != null && (node.Parent.Kind == Kind.TryStatement || node.Parent.Kind == Kind.CatchClause))
        {
            return false;
        }
        return !IsFunctionBlock(node);
    }

    /// <summary>Determines whether a node is the Block-like body of a function by walking the parent of the node</summary>
    public static bool IsFunctionBlock(Node node) =>
        node != null && node.Kind == Kind.Block && node.Parent != null && IsFunctionLike(node.Parent);

    public static bool IsBlockOrCatchScoped(Node declaration) =>
        (GetCombinedNodeFlags(declaration) & NodeFlags.BlockScoped) != 0 || IsCatchClauseVariableDeclarationOrBindingElement(declaration);

    public static bool IsCatchClauseVariableDeclarationOrBindingElement(Node declaration)
    {
        var node = GetRootDeclaration(declaration);
        return node.Kind == Kind.VariableDeclaration && node.Parent.Kind == Kind.CatchClause;
    }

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

    public static bool IsJSDocKind(Kind kind) => Kind.FirstJSDocNode <= kind && kind <= Kind.LastJSDocNode;

    public static bool IsJSDocTypeAssertion(Node node)
    {
        if (node == null || !IsParenthesizedExpression(node) || !IsInJSFile(node))
        {
            return false;
        }
        var expr = node.Expression();
        return IsAsExpression(expr) && expr.Type() != null && (expr.Type().Flags & NodeFlags.Reparsed) != 0;
    }

    public static bool IsPrologueDirective(Node node) =>
        node.Kind == Kind.ExpressionStatement &&
        node.Expression().Kind == Kind.StringLiteral;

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

    /// <summary>Descends into an expression, skipping past "outer expressions" of the provided kinds</summary>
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

    /// <summary>Skips past the parentheses of an expression</summary>
    public static Node SkipParentheses(Node node) => SkipOuterExpressions(node, OuterExpressionKinds.OEKParentheses);

    public static Node SkipTypeParentheses(Node node)
    {
        while (IsParenthesizedTypeNode(node))
        {
            node = node.Type();
        }
        return node;
    }

    public static Node SkipPartiallyEmittedExpressions(Node node) => SkipOuterExpressions(node, OuterExpressionKinds.OEKPartiallyEmittedExpressions);

    /// <summary>Walks up the parents of a parenthesized expression to find the containing node</summary>
    public static Node WalkUpParenthesizedExpressions(Node node)
    {
        while (node != null && node.Kind == Kind.ParenthesizedExpression)
        {
            node = node.Parent;
        }
        return node;
    }

    /// <summary>Walks up the parents of a parenthesized type to find the containing node</summary>
    public static Node WalkUpParenthesizedTypes(Node node)
    {
        while (node != null && node.Kind == Kind.ParenthesizedType)
        {
            node = node.Parent;
        }
        return node;
    }

    /// <summary>Walks up the parents of a node to find the containing SourceFile</summary>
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

    /// <summary>Go: setParentInChildrenPool + newParentInChildrenSetter (pooled closure) → allocation-free struct visitor.</summary>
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

    /// <summary>This should never be called outside the parser</summary>
    public static void SetImportsOfSourceFile(SourceFile node, Node[] imports) => node.imports = imports;

    /// <summary>Walks up the parents of a node to find the ancestor that matches the callback</summary>
    public static Node FindAncestor(Node node, Func<Node, bool> callback)
    {
        while (node != null)
        {
            if (callback(node))
            {
                return node;
            }
            node = node.Parent;
        }
        return null;
    }

    /// <summary>
    /// <see cref="FindAncestor(Node, Func{Node, bool})"/> with the callback's captures passed as state, so callers
    /// can use a static lambda (no closure allocated per call).
    /// </summary>
    public static Node FindAncestor<TState>(Node node, TState state, Func<TState, Node, bool> callback)
    {
        while (node != null)
        {
            if (callback(state, node))
            {
                return node;
            }
            node = node.Parent;
        }
        return null;
    }

    public static Node[] FindManyAncestors(Node node, params ReadOnlySpan<Func<Node, bool>> callbacks)
    {
        var ancestors = new Node[callbacks.Length];
        FindManyAncestors(node, ancestors, callbacks);
        return ancestors;
    }

    /// <summary>
    /// <see cref="FindManyAncestors(Node, ReadOnlySpan{Func{Node, bool}})"/> into a caller-provided span (which must be
    /// cleared and at least as long as <paramref name="callbacks"/>), so the caller can keep the results off the heap.
    /// </summary>
    public static void FindManyAncestors(Node node, Span<Node> ancestors, params ReadOnlySpan<Func<Node, bool>> callbacks)
    {
        var found = 0;
        while (node != null)
        {
            for (var i = 0; i < callbacks.Length; i++)
            {
                if (ancestors[i] == null && callbacks[i](node))
                {
                    ancestors[i] = node;
                    found++;
                    if (found == callbacks.Length)
                    {
                        return;
                    }
                    break;
                }
            }
            node = node.Parent;
        }
    }

    /// <summary>Walks up the parents of a node to find the ancestor that matches the kind</summary>
    public static Node FindAncestorKind(Node node, Kind kind)
    {
        while (node != null)
        {
            if (node.Kind == kind)
            {
                return node;
            }
            node = node.Parent;
        }
        return null;
    }

    public static FindAncestorResult ToFindAncestorResult(bool b) => b ? FindAncestorResult.True : FindAncestorResult.False;

    /// <summary>Walks up the parents of a node to find the ancestor that matches the callback</summary>
    public static Node FindAncestorOrQuit(Node node, Func<Node, FindAncestorResult> callback)
    {
        while (node != null)
        {
            switch (callback(node))
            {
                case FindAncestorResult.Quit:
                    return null;
                case FindAncestorResult.True:
                    return node;
            }
            node = node.Parent;
        }
        return null;
    }

    /// <summary>
    /// <see cref="FindAncestorOrQuit(Node, Func{Node, FindAncestorResult})"/> with the callback's captures passed as
    /// state, so callers can use a static lambda (no closure allocated per call).
    /// </summary>
    public static Node FindAncestorOrQuit<TState>(Node node, TState state, Func<TState, Node, FindAncestorResult> callback)
    {
        while (node != null)
        {
            switch (callback(state, node))
            {
                case FindAncestorResult.Quit:
                    return null;
                case FindAncestorResult.True:
                    return node;
            }
            node = node.Parent;
        }
        return null;
    }

    public static bool IsNodeDescendantOf(Node node, Node ancestor)
    {
        while (node != null)
        {
            if (node == ancestor)
            {
                return true;
            }
            node = node.Parent;
        }
        return false;
    }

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

    public static ModifierFlags ModifiersToFlags(ReadOnlySpan<Node> modifiers)
    {
        ModifierFlags flags = 0;
        foreach (var modifier in modifiers)
        {
            flags |= ModifierToFlag(modifier.Kind);
        }
        return flags;
    }

    public static bool HasSyntacticModifier(Node node, ModifierFlags flags) => (node.ModifierFlags() & flags) != 0;

    public static bool HasAccessorModifier(Node node) => HasSyntacticModifier(node, ModifierFlags.Accessor);

    public static bool HasStaticModifier(Node node) => HasSyntacticModifier(node, ModifierFlags.Static);

    public static bool IsStatic(Node node) =>
        // https://tc39.es/ecma262/#sec-static-semantics-isstatic
        IsClassElement(node) && HasStaticModifier(node) || IsClassStaticBlockDeclaration(node);

    public static bool CanHaveSymbol(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ArrowFunction:
            case Kind.BinaryExpression:
            case Kind.BindingElement:
            case Kind.CallExpression:
            case Kind.CallSignature:
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.ClassStaticBlockDeclaration:
            case Kind.Constructor:
            case Kind.ConstructorType:
            case Kind.ConstructSignature:
            case Kind.ElementAccessExpression:
            case Kind.EnumDeclaration:
            case Kind.EnumMember:
            case Kind.ExportAssignment:
            case Kind.ExportDeclaration:
            case Kind.ExportSpecifier:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.FunctionType:
            case Kind.GetAccessor:
            case Kind.ImportClause:
            case Kind.ImportEqualsDeclaration:
            case Kind.ImportSpecifier:
            case Kind.IndexSignature:
            case Kind.InterfaceDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.JsxAttribute:
            case Kind.JsxAttributes:
            case Kind.JsxSpreadAttribute:
            case Kind.MappedType:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.ModuleDeclaration:
            case Kind.NamedTupleMember:
            case Kind.NamespaceExport:
            case Kind.NamespaceExportDeclaration:
            case Kind.NamespaceImport:
            case Kind.NewExpression:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
            case Kind.ObjectLiteralExpression:
            case Kind.Parameter:
            case Kind.PropertyAccessExpression:
            case Kind.PropertyAssignment:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.SetAccessor:
            case Kind.ShorthandPropertyAssignment:
            case Kind.SourceFile:
            case Kind.SpreadAssignment:
            case Kind.StringLiteral:
            case Kind.TypeAliasDeclaration:
            case Kind.TypeLiteral:
            case Kind.TypeParameter:
            case Kind.VariableDeclaration:
                return true;
        }
        return false;
    }

    public static bool CanHaveIllegalDecorators(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.FunctionDeclaration:
            case Kind.Constructor:
            case Kind.IndexSignature:
            case Kind.ClassStaticBlockDeclaration:
            case Kind.MissingDeclaration:
            case Kind.VariableStatement:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.EnumDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.ImportEqualsDeclaration:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.NamespaceExportDeclaration:
            case Kind.ExportDeclaration:
            case Kind.ExportAssignment:
                return true;
        }
        return false;
    }

    public static bool CanHaveIllegalModifiers(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ClassStaticBlockDeclaration:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.MissingDeclaration:
            case Kind.NamespaceExportDeclaration:
                return true;
        }
        return false;
    }

    public static bool CanHaveModifiers(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TypeParameter:
            case Kind.Parameter:
            case Kind.PropertySignature:
            case Kind.PropertyDeclaration:
            case Kind.MethodSignature:
            case Kind.MethodDeclaration:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.IndexSignature:
            case Kind.ConstructorType:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.ClassExpression:
            case Kind.VariableStatement:
            case Kind.FunctionDeclaration:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.EnumDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.ImportEqualsDeclaration:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ExportAssignment:
            case Kind.ExportDeclaration:
                return true;
        }
        return false;
    }

    public static bool CanHaveDecorators(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Parameter:
            case Kind.PropertyDeclaration:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.ClassExpression:
            case Kind.ClassDeclaration:
                return true;
        }
        return false;
    }

    public static bool IsFunctionOrModuleBlock(Node node) =>
        IsSourceFile(node) || IsModuleBlock(node) || IsBlock(node) && IsFunctionLike(node.Parent);

    public static bool IsFunctionExpressionOrArrowFunction(Node node) => IsFunctionExpression(node) || IsArrowFunction(node);

    /// <summary>Go: the recursive `traverse` closure of ForEachReturnStatement, as an allocation-free struct visitor.</summary>
    private struct ReturnStatementTraverser : INodeVisitor
    {
        internal Func<Node, bool> visitor;

        public bool Visit(Node node)
        {
            switch (node.Kind)
            {
                case Kind.ReturnStatement:
                    return visitor(node);
                case Kind.CaseBlock:
                case Kind.Block:
                case Kind.IfStatement:
                case Kind.DoStatement:
                case Kind.WhileStatement:
                case Kind.ForStatement:
                case Kind.ForInStatement:
                case Kind.ForOfStatement:
                case Kind.WithStatement:
                case Kind.SwitchStatement:
                case Kind.CaseClause:
                case Kind.DefaultClause:
                case Kind.LabeledStatement:
                case Kind.TryStatement:
                case Kind.CatchClause:
                    return node.ForEachChild(ref this);
            }
            return false;
        }
    }

    /// <summary>
    /// Warning: This has the same semantics as the forEach family of functions in that traversal terminates
    /// in the event that 'visitor' returns true.
    /// </summary>
    public static bool ForEachReturnStatement(Node body, Func<Node, bool> visitor)
    {
        // PERF: Go uses a recursive closure; a struct visitor avoids the closure allocation.
        var traverse = new ReturnStatementTraverser { visitor = visitor };
        return traverse.Visit(body);
    }

    public static Node GetRootDeclaration(Node node)
    {
        while (node.Kind == Kind.BindingElement)
        {
            node = node.Parent.Parent;
        }
        return node;
    }

    public static ModifierFlags GetCombinedModifierFlags(Node node)
    {
        node = GetRootDeclaration(node);
        var flags = node.ModifierFlags();
        if (node.Kind == Kind.VariableDeclaration)
        {
            node = node.Parent;
        }
        if (node != null && node.Kind == Kind.VariableDeclarationList)
        {
            flags |= node.ModifierFlags();
            node = node.Parent;
        }
        if (node != null && node.Kind == Kind.VariableStatement)
        {
            flags |= node.ModifierFlags();
        }
        return flags;
    }

    public static NodeFlags GetCombinedNodeFlags(Node node)
    {
        node = GetRootDeclaration(node);
        var flags = node.Flags;
        if (node.Kind == Kind.VariableDeclaration)
        {
            node = node.Parent;
        }
        if (node != null && node.Kind == Kind.VariableDeclarationList)
        {
            flags |= node.Flags;
            node = node.Parent;
        }
        if (node != null && node.Kind == Kind.VariableStatement)
        {
            flags |= node.Flags;
        }
        return flags;
    }

    /// <summary>Gets whether a bound `VariableDeclaration` or `VariableDeclarationList` is part of an `await using` declaration.</summary>
    public static bool IsVarAwaitUsing(Node node) => (GetCombinedNodeFlags(node) & NodeFlags.BlockScoped) == NodeFlags.AwaitUsing;

    /// <summary>Gets whether a bound `VariableDeclaration` or `VariableDeclarationList` is part of a `using` declaration.</summary>
    public static bool IsVarUsing(Node node) => (GetCombinedNodeFlags(node) & NodeFlags.BlockScoped) == NodeFlags.Using;

    /// <summary>GetJSDocDeprecatedTag returns the first @deprecated JSDoc tag for the given node, or nil if none exists.</summary>
    public static Node GetJSDocDeprecatedTag(Node node)
    {
        foreach (var jsdoc in (ReadOnlySpan<Node>)node.JSDoc(null))
        {
            var tags = jsdoc.AsJSDoc().Tags;
            if (tags != null)
            {
                foreach (var tag in tags.Nodes)
                {
                    if (IsJSDocDeprecatedTag(tag))
                    {
                        return tag;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>
    /// IsDeprecatedDeclaration reports whether the given declaration is marked as @deprecated.
    /// It checks NodeFlagsPossiblyContainsDeprecatedTag on combined node flags, then confirms
    /// by walking up to find the node with the flag and performing a JSDoc lookup.
    /// </summary>
    public static bool IsDeprecatedDeclaration(Node declaration) =>
        IsDeprecatedDeclarationWithCachedFlags(declaration, GetCombinedNodeFlags(declaration));

    /// <summary>
    /// IsDeprecatedDeclarationWithCachedFlags is the core logic for IsDeprecatedDeclaration,
    /// parameterized on pre-computed combined flags so the checker can supply cached flags.
    /// </summary>
    public static bool IsDeprecatedDeclarationWithCachedFlags(Node declaration, NodeFlags combinedFlags)
    {
        if ((combinedFlags & NodeFlags.PossiblyContainsDeprecatedTag) == 0)
        {
            return false;
        }
        // Walk up to find the node that directly has the flag, since JSDoc is
        // attached to that node (e.g. VariableStatement, not VariableDeclaration).
        for (var n = declaration; n != null; n = n.Parent)
        {
            if ((n.Flags & NodeFlags.PossiblyContainsDeprecatedTag) != 0)
            {
                return GetJSDocDeprecatedTag(n) != null;
            }
        }
        return false;
    }

    /// <summary>Gets whether a bound `VariableDeclaration` or `VariableDeclarationList` is part of a `const` declaration.</summary>
    public static bool IsVarConst(Node node) => (GetCombinedNodeFlags(node) & NodeFlags.BlockScoped) == NodeFlags.Const;

    /// <summary>Gets whether a bound `VariableDeclaration` or `VariableDeclarationList` is part of a `const`, `using` or `await using` declaration.</summary>
    public static bool IsVarConstLike(Node node)
    {
        switch (GetCombinedNodeFlags(node) & NodeFlags.BlockScoped)
        {
            case NodeFlags.Const:
            case NodeFlags.Using:
            case NodeFlags.AwaitUsing:
                return true;
        }
        return false;
    }

    /// <summary>Gets whether a bound `VariableDeclaration` or `VariableDeclarationList` is part of a `let` declaration.</summary>
    public static bool IsVarLet(Node node) => (GetCombinedNodeFlags(node) & NodeFlags.BlockScoped) == NodeFlags.Let;

    public static bool IsImportMeta(Node node)
    {
        if (node.Kind == Kind.MetaProperty)
        {
            return node.AsMetaProperty().KeywordToken == Kind.ImportKeyword && node.AsMetaProperty().Name().Text() == "meta";
        }
        return false;
    }

    public static Node WalkUpBindingElementsAndPatterns(Node binding)
    {
        var node = binding.Parent;
        while (IsBindingElement(node.Parent))
        {
            node = node.Parent.Parent;
        }
        return node.Parent;
    }

    public static bool IsSourceFileJS(SourceFile file) => file.ScriptKind == ScriptKind.JS || file.ScriptKind == ScriptKind.JSX;

    public static bool IsInJSFile(Node node) => node != null && (node.Flags & NodeFlags.JavaScriptFile) != 0;

    public static bool IsDeclaration(Node node)
    {
        if (node.Kind == Kind.TypeParameter)
        {
            return node.Parent != null;
        }
        return IsDeclarationNode(node);
    }

    /// <summary>True if `name` is the name of a declaration node</summary>
    public static bool IsDeclarationName(Node name) =>
        !IsSourceFile(name) && !IsBindingPattern(name) && IsDeclaration(name.Parent) && name.Parent.Name() == name;

    /// <summary>Like 'isDeclarationName', but returns true for LHS of `import { x as y }` or `export { x as y }`.</summary>
    public static bool IsDeclarationNameOrImportPropertyName(Node name)
    {
        switch (name.Parent.Kind)
        {
            case Kind.ImportSpecifier:
            case Kind.ExportSpecifier:
                return IsIdentifier(name) || name.Kind == Kind.StringLiteral;
            default:
                return IsDeclarationName(name);
        }
    }

    public static bool IsLiteralComputedPropertyDeclarationName(Node node) =>
        IsStringOrNumericLiteralLike(node) &&
        node.Parent.Kind == Kind.ComputedPropertyName &&
        IsDeclaration(node.Parent.Parent);

    public static bool IsExternalModuleImportEqualsDeclaration(Node node) =>
        node.Kind == Kind.ImportEqualsDeclaration && node.AsImportEqualsDeclaration().ModuleReference.Kind == Kind.ExternalModuleReference;

    public static bool IsModuleOrEnumDeclaration(Node node) => node.Kind == Kind.ModuleDeclaration || node.Kind == Kind.EnumDeclaration;

    public static bool IsLiteralImportTypeNode(Node node) =>
        IsImportTypeNode(node) && IsLiteralTypeNode(node.AsImportTypeNode().Argument) && IsStringLiteral(node.AsImportTypeNode().Argument.AsLiteralTypeNode().Literal);

    public static bool IsJsxTagName(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.JsxOpeningElement:
            case Kind.JsxClosingElement:
            case Kind.JsxSelfClosingElement:
                return parent.TagName() == node;
        }
        return false;
    }

    public static bool IsImportOrExportSpecifier(Node node) => IsImportSpecifier(node) || IsExportSpecifier(node);

    public static bool IsVoidZero(Node node) =>
        IsVoidExpression(node) && IsNumericLiteral(node.Expression()) && node.Expression().Text() == "0";

    public static bool IsExportsIdentifier(Node node) => IsIdentifier(node) && node.Text() == "exports";

    public static bool IsModuleIdentifier(Node node) => IsIdentifier(node) && node.Text() == "module";

    public static bool IsThisIdentifier(Node node) => IsIdentifier(node) && node.Text() == "this";

    public static bool IsThisParameter(Node node) => IsParameterDeclaration(node) && node.Name() != null && IsThisIdentifier(node.Name());

    public static bool IsBindableStaticAccessExpression(Node node, bool excludeThisKeyword) =>
        IsPropertyAccessExpression(node) &&
            (!excludeThisKeyword && node.Expression().Kind == Kind.ThisKeyword || IsIdentifier(node.Name()) && IsBindableStaticNameExpression(node.Expression(), true /*excludeThisKeyword*/)) ||
        IsBindableStaticElementAccessExpression(node, excludeThisKeyword);

    public static bool IsBindableStaticElementAccessExpression(Node node, bool excludeThisKeyword) =>
        IsLiteralLikeElementAccess(node) &&
        ((!excludeThisKeyword && node.Expression().Kind == Kind.ThisKeyword) ||
            IsEntityNameExpression(node.Expression()) ||
            IsBindableStaticAccessExpression(node.Expression(), true /*excludeThisKeyword*/));

    public static bool IsPrototypeAccess(Node node)
    {
        if (IsBindableStaticAccessExpression(node, false /*excludeThisKeyword*/))
        {
            var name = GetElementOrPropertyAccessName(node);
            if (name != null)
            {
                return name.Text() == "prototype";
            }
        }
        return false;
    }

    public static bool IsLiteralLikeElementAccess(Node node) =>
        IsElementAccessExpression(node) && IsStringOrNumericLiteralLike(node.AsElementAccessExpression().ArgumentExpression);

    public static bool IsBindableStaticNameExpression(Node node, bool excludeThisKeyword) =>
        IsEntityNameExpression(node) || IsBindableStaticAccessExpression(node, excludeThisKeyword);

    /// <summary>
    /// Does not handle signed numeric names like `a[+0]` - handling those would require handling prefix unary expressions
    /// throughout late binding handling as well, which is awkward (but ultimately probably doable if there is demand)
    /// </summary>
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

    public static Node GetInitializerOfBinaryExpression(BinaryExpression expr)
    {
        while (IsBinaryExpression(expr.Right))
        {
            expr = expr.Right.AsBinaryExpression();
        }
        return expr.Right.Expression();
    }

    public static bool IsExpressionWithTypeArgumentsInClassExtendsClause(Node node) =>
        TryGetClassExtendingExpressionWithTypeArguments(node) != null;

    public static Node TryGetClassExtendingExpressionWithTypeArguments(Node node)
    {
        if (!IsExpressionWithTypeArguments(node))
        {
            return null;
        }
        var (cls, isImplements) = TryGetClassImplementingOrExtendingHeritageClauseElement(node);
        if (cls != null && !isImplements)
        {
            return cls;
        }
        return null;
    }

    public static (Node @class, bool isImplements) TryGetClassImplementingOrExtendingHeritageClauseElement(Node node)
    {
        if ((IsExpressionWithTypeArguments(node) || IsTypeReferenceNode(node)) &&
            IsHeritageClause(node.Parent) && IsClassLike(node.Parent.Parent))
        {
            return (node.Parent.Parent, node.Parent.AsHeritageClause().Token == Kind.ImplementsKeyword);
        }
        return (null, false);
    }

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
        var id = AstUtil.readNodeId(node);
        if (id == 0)
        {
            if (nextId == lastId)
            {
                nextId = AstUtil.allocateNodeBlock();
                lastId = nextId + AstUtil.BlockIdSize;
            }
            id = AstUtil.setNodeId(node, nextId + AstUtil.BlockIdOffset);
            nextId++;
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
