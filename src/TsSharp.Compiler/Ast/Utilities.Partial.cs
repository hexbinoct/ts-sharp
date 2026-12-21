// Ported from TypeScript v7.1.2: tsc/internal/ast/utilities.go (ONLY the functions the already-ported ast files need;
// the rest of utilities.go is a later wave and must be added to this class, in Go order, when it is ported).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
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

    public const ulong BlockIdOffset = 0x1_0000_0000_0000;
    public const ulong BlockIdSize = CoreUtil.LinkPageSize;

    internal static ulong allocateNodeBlock() => Interlocked.Add(ref nextNodeBlockId, BlockIdSize) - BlockIdSize;

    internal static ulong allocateSymbolBlock() => Interlocked.Add(ref nextSymbolBlockId, BlockIdSize) - BlockIdSize;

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

    public static bool IsAccessExpression(Node node) =>
        node.Kind == Kind.PropertyAccessExpression || node.Kind == Kind.ElementAccessExpression;

    public static bool HasSyntacticModifier(Node node, ModifierFlags flags) => (node.ModifierFlags() & flags) != 0;

    public static bool IsBindingPattern(Node node) =>
        node.Kind == Kind.ObjectBindingPattern || node.Kind == Kind.ArrayBindingPattern;

    public static bool IsDeclaration(Node node)
    {
        if (node.Kind == Kind.TypeParameter)
        {
            return node.Parent != null;
        }
        return IsDeclarationNode(node);
    }

    public static bool IsJsxOpeningLikeElement(Node node) => IsJsxOpeningElement(node) || IsJsxSelfClosingElement(node);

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

    public static bool IsSourceFileJS(SourceFile file) => file.ScriptKind == ScriptKind.JS || file.ScriptKind == ScriptKind.JSX;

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

    public static bool IsJSDocTag(Node node) => node.Kind >= Kind.FirstJSDocTagNode && node.Kind <= Kind.LastJSDocTagNode;

    public static bool IsJSDocKind(Kind kind) => Kind.FirstJSDocNode <= kind && kind <= Kind.LastJSDocNode;

    public static bool IsTagName(Node node) => node.Parent != null && IsJSDocTag(node.Parent) && node.Parent.TagName() == node;

    public static bool IsThisIdentifier(Node node) => IsIdentifier(node) && node.Text() == "this";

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

    public static bool IsDeclarationName(Node name) =>
        !IsSourceFile(name) && !IsBindingPattern(name) && IsDeclaration(name.Parent) && name.Parent.Name() == name;

    internal static bool isArgumentOfElementAccessExpression(Node node) =>
        node != null && node.Parent != null &&
        node.Parent.Kind == Kind.ElementAccessExpression &&
        node.Parent.AsElementAccessExpression().ArgumentExpression == node;

    public static bool IsLiteralComputedPropertyDeclarationName(Node node) =>
        IsStringOrNumericLiteralLike(node) &&
        node.Parent.Kind == Kind.ComputedPropertyName &&
        IsDeclaration(node.Parent.Parent);

    internal static bool literalIsName(Node node) =>
        IsDeclarationName(node) ||
        node.Parent.Kind == Kind.ExternalModuleReference ||
        isArgumentOfElementAccessExpression(node) ||
        IsLiteralComputedPropertyDeclarationName(node);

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

    public static Node SkipParentheses(Node node) => SkipOuterExpressions(node, OuterExpressionKinds.OEKParentheses);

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

    public static bool IsJSDocTypeAssertion(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJSDocTypeAssertion");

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

    public static bool IsImportMeta(Node node)
    {
        if (node.Kind == Kind.MetaProperty)
        {
            return node.AsMetaProperty().KeywordToken == Kind.ImportKeyword && node.AsMetaProperty().Name().Text() == "meta";
        }
        return false;
    }

    // Not yet ported (deep dependency chains in utilities.go); they fail loudly instead of returning defaults.

    public static JSDeclarationKind GetAssignmentDeclarationKind(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetAssignmentDeclarationKind");

    public static bool ContainsObjectRestOrSpread(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ContainsObjectRestOrSpread");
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
