// Ported from TypeScript v7.1.2: tsc/internal/ast/ast.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Nullability: the ast package is compiled in a nullable-oblivious context (#nullable disable). Go pointers can be
// nil anywhere; oblivious reference types give callers in nullable-enabled code Go's semantics (no `!` needed, no
// warnings when passing null). Members documented `// Optional` in the schema are the ones that are nil in
// well-formed trees.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Core;
using SF = TsSharp.Ast.SubtreeFacts;
using MF = TsSharp.Ast.ModifierFlags;

namespace TsSharp.Ast;

// Visitor

/// <summary>Go: <c>type Visitor func(*Node) bool</c>. Returning true stops the traversal.</summary>
public delegate bool Visitor(Node node);

/// <summary>
/// Struct visitor for allocation-free traversal: <c>node.ForEachChild(ref visitor)</c> dispatches to the same
/// generated child order as <see cref="Node.ForEachChild(Visitor)"/> without a delegate or closure.
/// Return true from <see cref="Visit"/> to stop.
/// </summary>
public interface INodeVisitor
{
    bool Visit(Node node);

    /// <summary>
    /// Whether <see cref="VisitList"/> receives the node lists (not the modifier lists) as a whole, like the VisitNodes
    /// hook of Go's NodeVisitor. A constant per visitor type, so visitors without it pay nothing.
    /// </summary>
    static virtual bool InterceptsLists => false;

    /// <summary>Visits a list; called only if <see cref="InterceptsLists"/> is true. Return true to stop.</summary>
    bool VisitList(NodeList list) => throw new NotSupportedException();
}

public struct NodeFactoryHooks
{
    public Action<Node> OnCreate; // Hooks the creation of a node.
    public Action<Node, Node> OnUpdate; // Hooks the updating of a node.
    public Action<Node, Node> OnClone; // Hooks the cloning of a node.
}

/// <summary>Go: <c>type NodeFactoryCoercible interface { AsNodeFactory() *NodeFactory }</c></summary>
public interface NodeFactoryCoercible
{
    NodeFactory AsNodeFactory();
}

public sealed partial class NodeFactory : NodeFactoryCoercible
{
    internal NodeFactoryHooks hooks;

    // PERF: Go keeps one core.Arena per frequently allocated node type here. C# allocates with `new`.
    internal int nodeCount;
    internal int textCount;

    /// <summary>Go: the zero value <c>NodeFactory{}</c>.</summary>
    public NodeFactory()
    {
    }

    internal Node newNode(Kind kind, Node n)
    {
        nodeCount++;
        return AstUtil.newNode(kind, n, hooks);
    }

    public int NodeCount() => nodeCount;

    public int TextCount() => textCount;

    public NodeFactory AsNodeFactory() => this;

    public NodeList NewNodeList(Node[] nodes)
    {
        var list = new NodeList();
        list.Loc = CoreUtil.UndefinedTextRange();
        list.Nodes = nodes ?? []; // DIVERGENCE: a nil Go slice becomes an empty array (len/range semantics are identical).
        return list;
    }

    public ModifierList NewModifierList(Node[] nodes)
    {
        var list = new ModifierList();
        list.Loc = CoreUtil.UndefinedTextRange();
        list.Nodes = nodes ?? [];
        list.ModifierFlags = AstUtil.ModifiersToFlags(nodes);
        return list;
    }

    public Node NewModifier(Kind kind) => NewToken(kind);

    public void ReleaseArenas()
    {
        // Go resets the arenas but keeps hooks and counters. There are no arenas in C#.
    }
}

public static partial class AstUtil
{
    // parseJSDocForNode is the package-level function for lazily parsing JSDoc.
    // It is set by the parser package.
    internal static Func<SourceFile, Node, Node[]> parseJSDocForNode;

    /// <summary>Registers the lazy JSDoc parse function. Called from the parser's initialization.</summary>
    public static void SetParseJSDocForNode(Func<SourceFile, Node, Node[]> fn) => parseJSDocForNode = fn;

    internal static bool visit(Visitor v, Node node)
    {
        if (node != null)
        {
            return v(node);
        }
        return false;
    }

    internal static bool visitNodes(Visitor v, Node[] nodes)
    {
        if (nodes == null)
        {
            return false;
        }
        foreach (var node in nodes)
        {
            if (v(node))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool visitNodeList(Visitor v, NodeList nodeList)
    {
        if (nodeList != null)
        {
            return visitNodes(v, nodeList.Nodes);
        }
        return false;
    }

    internal static bool visitModifiers(Visitor v, ModifierList modifiers)
    {
        if (modifiers != null)
        {
            return visitNodes(v, modifiers.Nodes);
        }
        return false;
    }

    // Struct-visitor overloads (no delegate, no closure).

    internal static bool visit<TVisitor>(ref TVisitor v, Node node) where TVisitor : struct, INodeVisitor, allows ref struct =>
        node != null && v.Visit(node);

    internal static bool visitNodes<TVisitor>(ref TVisitor v, Node[] nodes) where TVisitor : struct, INodeVisitor, allows ref struct
    {
        if (nodes == null)
        {
            return false;
        }
        foreach (var node in nodes)
        {
            if (v.Visit(node))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool visitNodeList<TVisitor>(ref TVisitor v, NodeList nodeList) where TVisitor : struct, INodeVisitor, allows ref struct =>
        nodeList != null && (TVisitor.InterceptsLists ? v.VisitList(nodeList) : visitNodes(ref v, nodeList.Nodes));

    internal static bool visitModifiers<TVisitor>(ref TVisitor v, ModifierList modifiers) where TVisitor : struct, INodeVisitor, allows ref struct =>
        modifiers != null && visitNodes(ref v, modifiers.Nodes);

    public static NodeFactory NewNodeFactory(NodeFactoryHooks hooks) => new() { hooks = hooks };

    internal static Node newNode(Kind kind, Node n, NodeFactoryHooks hooks)
    {
        n.Loc = CoreUtil.UndefinedTextRange();
        n.Kind = kind;
        hooks.OnCreate?.Invoke(n);
        return n;
    }

    internal static Node updateNode(Node updated, Node original, NodeFactoryHooks hooks)
    {
        if (updated != original)
        {
            updated.Flags = original.Flags;
            updated.Loc = original.Loc;
            hooks.OnUpdate?.Invoke(updated, original);
        }
        return updated;
    }

    internal static Node cloneNode(Node updated, Node original, NodeFactoryHooks hooks)
    {
        updateNode(updated, original, hooks);
        if (updated != original && hooks.OnClone != null)
        {
            hooks.OnClone(updated, original);
        }
        return updated;
    }

    /// <summary>Go: <c>core.Same</c> for slices (same length and, if non-empty, the same backing array).</summary>
    internal static bool sameSlice<T>(T[] s1, T[] s2)
    {
        var l1 = s1 == null ? 0 : s1.Length;
        var l2 = s2 == null ? 0 : s2.Length;
        if (l1 == l2)
        {
            return l1 == 0 || ReferenceEquals(s1, s2);
        }
        return false;
    }

    /// <summary>
    /// Go: <c>core.SameMap(nodes, func(n *Node) *Node { return requiredChild(n, v.visitNode(n)) })</c>, used by the
    /// generated VisitEachChild of raw node slices (written out to avoid a closure).
    /// </summary>
    internal static Node[] sameMapRequiredVisitNode(Node[] slice, NodeVisitor v)
    {
        if (slice == null)
        {
            return null;
        }
        for (var i = 0; i < slice.Length; i++)
        {
            var value = slice[i];
            var mapped = requiredChild(value, v.visitNode(value));
            if (mapped != value)
            {
                var result = new Node[slice.Length];
                Array.Copy(slice, result, i);
                result[i] = mapped;
                for (var j = i + 1; j < slice.Length; j++)
                {
                    result[j] = requiredChild(slice[j], v.visitNode(slice[j]));
                }
                return result;
            }
        }
        return slice;
    }

    internal static Node[] filterNodes(Node[] slice, Func<Node, bool> f)
    {
        // Go: core.Filter (returns the input slice when every element is kept).
        if (slice == null)
        {
            return null;
        }
        for (var i = 0; i < slice.Length; i++)
        {
            if (!f(slice[i]))
            {
                var result = new List<Node>(slice.Length - 1);
                for (var k = 0; k < i; k++) result.Add(slice[k]);
                for (var j = i + 1; j < slice.Length; j++)
                {
                    if (f(slice[j])) result.Add(slice[j]);
                }
                return result.ToArray();
            }
        }
        return slice;
    }
}

// NodeList

public class NodeList
{
    public TextRange Loc;
    public Node[] Nodes;

    public int Pos() => Loc.Pos;

    public int End() => Loc.End;

    /// <summary>The nodes as a span (empty for an empty list).</summary>
    public ReadOnlySpan<Node> Span => Nodes;

    public bool HasTrailingComma()
    {
        if (Nodes == null || Nodes.Length == 0)
        {
            return false;
        }
        var last = Nodes[^1];
        return last.End() < End();
    }

    public NodeList Clone(NodeFactoryCoercible f)
    {
        var result = f.AsNodeFactory().NewNodeList(Nodes);
        result.Loc = Loc;
        return result;
    }
}

// ModifierList

public sealed class ModifierList : NodeList
{
    public ModifierFlags ModifierFlags;

    public ModifierList Clone(NodeFactory f)
    {
        var res = new ModifierList();
        res.Loc = Loc;
        res.Nodes = Nodes;
        res.ModifierFlags = ModifierFlags;
        return res;
    }
}

/// <summary>C#-only: bits of <see cref="Node.idAndKind"/> that tell that a side table may know the node.</summary>
[Flags]
internal enum NodeMark : ulong
{
    HasOriginal = 1UL << 16, // EmitContext.original
    HasEmitData = 1UL << 17, // any other table of EmitContext
}

/// <summary>
/// Every concrete AST node derives from Node. Kind identifies the concrete class; Kind is set only by the
/// factory (Go: newNode; the protectedfield lint rejects other writes).
/// </summary>
public abstract partial class Node : NodeBase
{
    // PERF: the lazily assigned node id (Go: id atomic.Uint64) in the upper 46 bits, two marks (NodeMark), and the Kind in the
    // lower 16. Ids need no more: the sequential and the block-allocated ones each have 2^45 (see AstUtil.setNodeId). There are
    // more nodes than anything else in memory, so the size of this class matters.
    internal ulong idAndKind;

    /// <summary>
    /// C#-only: whether the node was ever marked with <paramref name="mark"/>. If not, no table that is filled under that mark
    /// has an entry for it, which saves the lookup for almost all nodes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool HasMark(NodeMark mark) => (idAndKind & (ulong)mark) != 0;

    // Atomic, because several threads may use the node: they can assign its id, or emit the same file for different targets.
    internal void SetMark(NodeMark mark)
    {
        if (!HasMark(mark))
        {
            Interlocked.Or(ref idAndKind, (ulong)mark);
        }
    }

    public Kind Kind
    {
        get => Unsafe.As<ulong, Kind>(ref idAndKind); // little-endian: a load of the two bytes
        internal set => idAndKind = idAndKind & ~0xFFFFUL | (ushort)value;
    }

    public NodeFlags Flags;

    /// <summary>
    /// Go: CompositeBase.facts. It is here for all nodes, since it takes no room beside Flags (a field of its own takes 8 bytes
    /// in the class of a node). Literals, which are not composite, keep their TokenFlags in it.
    /// </summary>
    internal uint facts;

    public TextRange Loc;
    public Node Parent;

    // Shared node accessors dispatch on Kind to the enclosing concrete node.

    public Node AsNode() => this;

    public int Pos() => Loc.Pos;

    public int End() => Loc.End;

    /// <summary>Go: IterChildren() iter.Seq[*Node]. Collects the children first (not for hot paths).</summary>
    public IEnumerable<Node> IterChildren()
    {
        var children = new List<Node>();
        ForEachChild(child =>
        {
            children.Add(child);
            return false;
        });
        return children;
    }

    public NodeList ParameterList() => FunctionLikeData().Parameters;

    public Node[] Parameters() => ParameterList().Nodes;

    public string KindString() => Kind.String();

    public short KindValue() => (short)Kind;

    public Node[] Decorators()
    {
        if (Modifiers() == null)
        {
            return null;
        }
        return AstUtil.filterNodes(Modifiers().Nodes, AstUtil.IsDecorator);
    }

    public MutableNode AsMutable() => new(this);

    public Symbol Symbol()
    {
        var data = DeclarationData();
        if (data != null)
        {
            return data.Symbol;
        }
        return null;
    }

    public Symbol LocalSymbol()
    {
        var data = ExportableData();
        if (data != null)
        {
            return data.LocalSymbol;
        }
        return null;
    }

    public SymbolTable Locals()
    {
        var data = LocalsContainerData();
        if (data != null)
        {
            return data.Locals;
        }
        return null;
    }

    public Node Body()
    {
        var data = BodyData();
        if (data != null)
        {
            return data.Body;
        }
        return null;
    }

    public string Text()
    {
        switch (Kind)
        {
            case Kind.Identifier:
                return AsIdentifier().Text;
            case Kind.PrivateIdentifier:
                return AsPrivateIdentifier().Text;
            case Kind.StringLiteral:
                return AsStringLiteral().Text;
            case Kind.NumericLiteral:
                return AsNumericLiteral().Text;
            case Kind.BigIntLiteral:
                return AsBigIntLiteral().Text;
            case Kind.MetaProperty:
                return AsMetaProperty().Name().Text();
            case Kind.NoSubstitutionTemplateLiteral:
                return AsNoSubstitutionTemplateLiteral().Text;
            case Kind.TemplateHead:
                return AsTemplateHead().Text;
            case Kind.TemplateMiddle:
                return AsTemplateMiddle().Text;
            case Kind.TemplateTail:
                return AsTemplateTail().Text;
            case Kind.JsxNamespacedName:
                return AsJsxNamespacedName().Namespace.Text() + ":" + AsJsxNamespacedName().name.Text();
            case Kind.RegularExpressionLiteral:
                return AsRegularExpressionLiteral().Text;
            case Kind.JSDocText:
                return string.Concat(AsJSDocText().text);
            case Kind.JSDocLink:
                return string.Concat(AsJSDocLink().text);
            case Kind.JSDocLinkCode:
                return string.Concat(AsJSDocLinkCode().text);
            case Kind.JSDocLinkPlain:
                return string.Concat(AsJSDocLinkPlain().text);
        }
        throw new InvalidOperationException("Unhandled case in Node.Text: " + Kind.String());
    }

    public Node Expression()
    {
        switch (Kind)
        {
            case Kind.PropertyAccessExpression:
                return AsPropertyAccessExpression().Expression;
            case Kind.ElementAccessExpression:
                return AsElementAccessExpression().Expression;
            case Kind.ParenthesizedExpression:
                return AsParenthesizedExpression().Expression;
            case Kind.CallExpression:
                return AsCallExpression().Expression;
            case Kind.NewExpression:
                return AsNewExpression().Expression;
            case Kind.ExpressionWithTypeArguments:
                return AsExpressionWithTypeArguments().Expression;
            case Kind.ComputedPropertyName:
                return AsComputedPropertyName().Expression;
            case Kind.NonNullExpression:
                return AsNonNullExpression().Expression;
            case Kind.TypeAssertionExpression:
                return AsTypeAssertion().Expression;
            case Kind.AsExpression:
                return AsAsExpression().Expression;
            case Kind.SatisfiesExpression:
                return AsSatisfiesExpression().Expression;
            case Kind.TypeOfExpression:
                return AsTypeOfExpression().Expression;
            case Kind.SpreadAssignment:
                return AsSpreadAssignment().Expression;
            case Kind.SpreadElement:
                return AsSpreadElement().Expression;
            case Kind.TemplateSpan:
                return AsTemplateSpan().Expression;
            case Kind.DeleteExpression:
                return AsDeleteExpression().Expression;
            case Kind.VoidExpression:
                return AsVoidExpression().Expression;
            case Kind.AwaitExpression:
                return AsAwaitExpression().Expression;
            case Kind.YieldExpression:
                return AsYieldExpression().Expression;
            case Kind.PartiallyEmittedExpression:
                return AsPartiallyEmittedExpression().Expression;
            case Kind.IfStatement:
                return AsIfStatement().Expression;
            case Kind.DoStatement:
                return AsDoStatement().Expression;
            case Kind.WhileStatement:
                return AsWhileStatement().Expression;
            case Kind.WithStatement:
                return AsWithStatement().Expression;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                return AsForInOrOfStatement().Expression;
            case Kind.SwitchStatement:
                return AsSwitchStatement().Expression;
            case Kind.CaseClause:
                return AsCaseClause().Expression;
            case Kind.ExpressionStatement:
                return AsExpressionStatement().Expression;
            case Kind.ReturnStatement:
                return AsReturnStatement().Expression;
            case Kind.ThrowStatement:
                return AsThrowStatement().Expression;
            case Kind.ExternalModuleReference:
                return AsExternalModuleReference().Expression;
            case Kind.ExportAssignment:
                return AsExportAssignment().Expression;
            case Kind.Decorator:
                return AsDecorator().Expression;
            case Kind.JsxExpression:
                return AsJsxExpression().Expression;
            case Kind.JsxSpreadAttribute:
                return AsJsxSpreadAttribute().Expression;
        }
        throw new InvalidOperationException("Unhandled case in Node.Expression: " + Kind.String());
    }

    public string RawText()
    {
        switch (Kind)
        {
            case Kind.TemplateHead:
                return AsTemplateHead().RawText;
            case Kind.TemplateMiddle:
                return AsTemplateMiddle().RawText;
            case Kind.TemplateTail:
                return AsTemplateTail().RawText;
        }
        throw new InvalidOperationException("Unhandled case in Node.RawText: " + Kind.String());
    }

    public NodeList ArgumentList()
    {
        switch (Kind)
        {
            case Kind.CallExpression:
                return AsCallExpression().Arguments;
            case Kind.NewExpression:
                return AsNewExpression().Arguments;
        }
        throw new InvalidOperationException("Unhandled case in Node.Arguments: " + Kind.String());
    }

    public Node[] Arguments()
    {
        var list = ArgumentList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public NodeList TypeArgumentList()
    {
        switch (Kind)
        {
            case Kind.CallExpression:
                return AsCallExpression().TypeArguments;
            case Kind.NewExpression:
                return AsNewExpression().TypeArguments;
            case Kind.TaggedTemplateExpression:
                return AsTaggedTemplateExpression().TypeArguments;
            case Kind.TypeReference:
                return AsTypeReferenceNode().TypeArguments;
            case Kind.ExpressionWithTypeArguments:
                return AsExpressionWithTypeArguments().TypeArguments;
            case Kind.ImportType:
                return AsImportTypeNode().TypeArguments;
            case Kind.TypeQuery:
                return AsTypeQueryNode().TypeArguments;
            case Kind.JsxOpeningElement:
                return AsJsxOpeningElement().TypeArguments;
            case Kind.JsxSelfClosingElement:
                return AsJsxSelfClosingElement().TypeArguments;
        }
        throw new InvalidOperationException("Unhandled case in Node.TypeArguments");
    }

    public Node[] TypeArguments()
    {
        var list = TypeArgumentList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public NodeList TypeParameterList()
    {
        switch (Kind)
        {
            case Kind.ClassDeclaration:
                return AsClassDeclaration().TypeParameters;
            case Kind.ClassExpression:
                return AsClassExpression().TypeParameters;
            case Kind.InterfaceDeclaration:
                return AsInterfaceDeclaration().TypeParameters;
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                return AsTypeAliasDeclaration().TypeParameters;
            case Kind.JSDocTemplateTag:
                return AsJSDocTemplateTag().TypeParameters;
            default:
                var funcLike = FunctionLikeData();
                if (funcLike != null)
                {
                    return funcLike.TypeParameters;
                }
                break;
        }
        throw new InvalidOperationException("Unhandled case in Node.TypeParameterList");
    }

    public Node[] TypeParameters()
    {
        var list = TypeParameterList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public NodeList MemberList()
    {
        switch (Kind)
        {
            case Kind.ClassDeclaration:
                return AsClassDeclaration().Members;
            case Kind.ClassExpression:
                return AsClassExpression().Members;
            case Kind.InterfaceDeclaration:
                return AsInterfaceDeclaration().Members;
            case Kind.EnumDeclaration:
                return AsEnumDeclaration().Members;
            case Kind.TypeLiteral:
                return AsTypeLiteralNode().Members;
            case Kind.MappedType:
                return AsMappedTypeNode().Members;
        }
        throw new InvalidOperationException("Unhandled case in Node.MemberList: " + Kind.String());
    }

    public Node[] Members()
    {
        var list = MemberList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public NodeList StatementList()
    {
        switch (Kind)
        {
            case Kind.SourceFile:
                return AsSourceFile().Statements;
            case Kind.Block:
                return AsBlock().Statements;
            case Kind.ModuleBlock:
                return AsModuleBlock().Statements;
            case Kind.CaseClause:
            case Kind.DefaultClause:
                return CaseOrDefaultClauseData().Statements;
        }
        throw new InvalidOperationException("Unhandled case in Node.StatementList: " + Kind.String());
    }

    public Node[] Statements()
    {
        var list = StatementList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public bool CanHaveStatements()
    {
        switch (Kind)
        {
            case Kind.SourceFile:
            case Kind.Block:
            case Kind.ModuleBlock:
            case Kind.CaseClause:
            case Kind.DefaultClause:
                return true;
            default:
                return false;
        }
    }

    public ModifierFlags ModifierFlags()
    {
        var modifiers = Modifiers();
        if (modifiers != null)
        {
            return modifiers.ModifierFlags;
        }
        return MF.None;
    }

    public Node[] ModifierNodes()
    {
        var modifiers = Modifiers();
        if (modifiers != null)
        {
            return modifiers.Nodes;
        }
        return null;
    }

    public Node Type()
    {
        switch (Kind)
        {
            case Kind.VariableDeclaration:
                return AsVariableDeclaration().Type;
            case Kind.Parameter:
                return AsParameterDeclaration().Type;
            case Kind.PropertySignature:
                return AsPropertySignatureDeclaration().Type;
            case Kind.PropertyDeclaration:
                return AsPropertyDeclaration().Type;
            case Kind.PropertyAssignment:
                return AsPropertyAssignment().Type;
            case Kind.ShorthandPropertyAssignment:
                return AsShorthandPropertyAssignment().Type;
            case Kind.TypePredicate:
                return AsTypePredicateNode().Type;
            case Kind.ParenthesizedType:
                return AsParenthesizedTypeNode().Type;
            case Kind.TypeOperator:
                return AsTypeOperatorNode().Type;
            case Kind.MappedType:
                return AsMappedTypeNode().Type;
            case Kind.TypeAssertionExpression:
                return AsTypeAssertion().Type;
            case Kind.AsExpression:
                return AsAsExpression().Type;
            case Kind.SatisfiesExpression:
                return AsSatisfiesExpression().Type;
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                return AsTypeAliasDeclaration().Type;
            case Kind.NamedTupleMember:
                return AsNamedTupleMember().Type;
            case Kind.OptionalType:
                return AsOptionalTypeNode().Type;
            case Kind.RestType:
                return AsRestTypeNode().Type;
            case Kind.TemplateLiteralTypeSpan:
                return AsTemplateLiteralTypeSpan().Type;
            case Kind.JSDocTypeExpression:
                return AsJSDocTypeExpression().Type;
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                return AsJSDocParameterOrPropertyTag().TypeExpression;
            case Kind.JSDocNullableType:
                return AsJSDocNullableType().Type;
            case Kind.JSDocNonNullableType:
                return AsJSDocNonNullableType().Type;
            case Kind.JSDocOptionalType:
                return AsJSDocOptionalType().Type;
            case Kind.ExportAssignment:
                return AsExportAssignment().Type;
            case Kind.BinaryExpression:
                return AsBinaryExpression().Type;
            default:
                var funcLike = FunctionLikeData();
                if (funcLike != null)
                {
                    return funcLike.Type;
                }
                break;
        }
        return null;
    }

    public Node Initializer()
    {
        switch (Kind)
        {
            case Kind.VariableDeclaration:
                return AsVariableDeclaration().Initializer;
            case Kind.Parameter:
                return AsParameterDeclaration().Initializer;
            case Kind.BindingElement:
                return AsBindingElement().Initializer;
            case Kind.PropertyDeclaration:
                return AsPropertyDeclaration().Initializer;
            case Kind.PropertySignature:
                return AsPropertySignatureDeclaration().Initializer;
            case Kind.PropertyAssignment:
                return AsPropertyAssignment().Initializer;
            case Kind.EnumMember:
                return AsEnumMember().Initializer;
            case Kind.ForStatement:
                return AsForStatement().Initializer;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                return AsForInOrOfStatement().Initializer;
            case Kind.JsxAttribute:
                return AsJsxAttribute().Initializer;
        }
        throw new InvalidOperationException("Unhandled case in Node.Initializer");
    }

    public Node TagName()
    {
        switch (Kind)
        {
            case Kind.JsxOpeningElement:
                return AsJsxOpeningElement().TagName;
            case Kind.JsxClosingElement:
                return AsJsxClosingElement().TagName;
            case Kind.JsxSelfClosingElement:
                return AsJsxSelfClosingElement().TagName;
            case Kind.JSDocUnknownTag:
                return AsJSDocUnknownTag().TagName;
            case Kind.JSDocAugmentsTag:
                return AsJSDocAugmentsTag().TagName;
            case Kind.JSDocImplementsTag:
                return AsJSDocImplementsTag().TagName;
            case Kind.JSDocDeprecatedTag:
                return AsJSDocDeprecatedTag().TagName;
            case Kind.JSDocPublicTag:
                return AsJSDocPublicTag().TagName;
            case Kind.JSDocPrivateTag:
                return AsJSDocPrivateTag().TagName;
            case Kind.JSDocProtectedTag:
                return AsJSDocProtectedTag().TagName;
            case Kind.JSDocReadonlyTag:
                return AsJSDocReadonlyTag().TagName;
            case Kind.JSDocOverrideTag:
                return AsJSDocOverrideTag().TagName;
            case Kind.JSDocCallbackTag:
                return AsJSDocCallbackTag().TagName;
            case Kind.JSDocOverloadTag:
                return AsJSDocOverloadTag().TagName;
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                return AsJSDocParameterOrPropertyTag().TagName;
            case Kind.JSDocReturnTag:
                return AsJSDocReturnTag().TagName;
            case Kind.JSDocThisTag:
                return AsJSDocThisTag().TagName;
            case Kind.JSDocTypeTag:
                return AsJSDocTypeTag().TagName;
            case Kind.JSDocTemplateTag:
                return AsJSDocTemplateTag().TagName;
            case Kind.JSDocTypedefTag:
                return AsJSDocTypedefTag().TagName;
            case Kind.JSDocSeeTag:
                return AsJSDocSeeTag().TagName;
            case Kind.JSDocSatisfiesTag:
                return AsJSDocSatisfiesTag().TagName;
            case Kind.JSDocThrowsTag:
                return AsJSDocThrowsTag().TagName;
            case Kind.JSDocImportTag:
                return AsJSDocImportTag().TagName;
        }
        throw new InvalidOperationException("Unhandled case in Node.TagName: " + Kind.String());
    }

    public Node PropertyName()
    {
        switch (Kind)
        {
            case Kind.ImportSpecifier:
                return AsImportSpecifier().PropertyName;
            case Kind.ExportSpecifier:
                return AsExportSpecifier().PropertyName;
            case Kind.BindingElement:
                return AsBindingElement().PropertyName;
        }
        return null;
    }

    public Node PropertyNameOrName()
    {
        var name = PropertyName();
        if (name == null)
        {
            name = Name();
        }
        return name;
    }

    public bool IsTypeOnly()
    {
        switch (Kind)
        {
            case Kind.ImportEqualsDeclaration:
                return AsImportEqualsDeclaration().IsTypeOnly;
            case Kind.ImportSpecifier:
                return AsImportSpecifier().IsTypeOnly;
            case Kind.ImportClause:
                return AsImportClause().PhaseModifier == Kind.TypeKeyword;
            case Kind.ExportDeclaration:
                return AsExportDeclaration().IsTypeOnly;
            case Kind.ExportSpecifier:
                return AsExportSpecifier().IsTypeOnly;
        }
        return false;
    }

    // If updating this function, also update `hasComment`.
    public NodeList CommentList()
    {
        switch (Kind)
        {
            case Kind.JSDoc:
                return AsJSDoc().Comment;
            case Kind.JSDocUnknownTag:
                return AsJSDocUnknownTag().Comment;
            case Kind.JSDocAugmentsTag:
                return AsJSDocAugmentsTag().Comment;
            case Kind.JSDocImplementsTag:
                return AsJSDocImplementsTag().Comment;
            case Kind.JSDocDeprecatedTag:
                return AsJSDocDeprecatedTag().Comment;
            case Kind.JSDocPublicTag:
                return AsJSDocPublicTag().Comment;
            case Kind.JSDocPrivateTag:
                return AsJSDocPrivateTag().Comment;
            case Kind.JSDocProtectedTag:
                return AsJSDocProtectedTag().Comment;
            case Kind.JSDocReadonlyTag:
                return AsJSDocReadonlyTag().Comment;
            case Kind.JSDocOverrideTag:
                return AsJSDocOverrideTag().Comment;
            case Kind.JSDocCallbackTag:
                return AsJSDocCallbackTag().Comment;
            case Kind.JSDocOverloadTag:
                return AsJSDocOverloadTag().Comment;
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                return AsJSDocParameterOrPropertyTag().Comment;
            case Kind.JSDocReturnTag:
                return AsJSDocReturnTag().Comment;
            case Kind.JSDocThisTag:
                return AsJSDocThisTag().Comment;
            case Kind.JSDocTypeTag:
                return AsJSDocTypeTag().Comment;
            case Kind.JSDocTemplateTag:
                return AsJSDocTemplateTag().Comment;
            case Kind.JSDocTypedefTag:
                return AsJSDocTypedefTag().Comment;
            case Kind.JSDocSeeTag:
                return AsJSDocSeeTag().Comment;
            case Kind.JSDocSatisfiesTag:
                return AsJSDocSatisfiesTag().Comment;
            case Kind.JSDocThrowsTag:
                return AsJSDocThrowsTag().Comment;
            case Kind.JSDocImportTag:
                return AsJSDocImportTag().Comment;
        }
        throw new InvalidOperationException("Unhandled case in Node.CommentList: " + Kind.String());
    }

    public Node[] Comments()
    {
        var list = CommentList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public Node Label()
    {
        switch (Kind)
        {
            case Kind.LabeledStatement:
                return AsLabeledStatement().Label;
            case Kind.BreakStatement:
                return AsBreakStatement().Label;
            case Kind.ContinueStatement:
                return AsContinueStatement().Label;
        }
        throw new InvalidOperationException("Unhandled case in Node.Label: " + Kind.String());
    }

    public Node Attributes()
    {
        switch (Kind)
        {
            case Kind.JsxOpeningElement:
                return AsJsxOpeningElement().Attributes;
            case Kind.JsxSelfClosingElement:
                return AsJsxSelfClosingElement().Attributes;
            case Kind.ModuleDeclaration:
                return AsModuleDeclaration().Attributes;
        }
        throw new InvalidOperationException("Unhandled case in Node.Attributes: " + Kind.String());
    }

    public NodeList Children()
    {
        switch (Kind)
        {
            case Kind.JsxElement:
                return AsJsxElement().Children;
            case Kind.JsxFragment:
                return AsJsxFragment().Children;
        }
        throw new InvalidOperationException("Unhandled case in Node.Children: " + Kind.String());
    }

    public Node ModuleSpecifier()
    {
        switch (Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                return AsImportDeclaration().ModuleSpecifier;
            case Kind.ExportDeclaration:
                return AsExportDeclaration().ModuleSpecifier;
            case Kind.JSDocImportTag:
                return AsJSDocImportTag().ModuleSpecifier;
        }
        throw new InvalidOperationException("Unhandled case in Node.ModuleSpecifier: " + Kind.String());
    }

    public Node ImportClause()
    {
        switch (Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                return AsImportDeclaration().ImportClause;
            case Kind.JSDocImportTag:
                return AsJSDocImportTag().ImportClause;
        }
        throw new InvalidOperationException("Unhandled case in Node.ImportClause: " + Kind.String());
    }

    public Node Statement()
    {
        switch (Kind)
        {
            case Kind.DoStatement:
                return AsDoStatement().Statement;
            case Kind.WhileStatement:
                return AsWhileStatement().Statement;
            case Kind.ForStatement:
                return AsForStatement().Statement;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                return AsForInOrOfStatement().Statement;
            case Kind.WithStatement:
                return AsWithStatement().Statement;
            case Kind.LabeledStatement:
                return AsLabeledStatement().Statement;
        }
        throw new InvalidOperationException("Unhandled case in Node.Statement: " + Kind.String());
    }

    public NodeList PropertyList()
    {
        switch (Kind)
        {
            case Kind.ObjectLiteralExpression:
                return AsObjectLiteralExpression().Properties;
            case Kind.JsxAttributes:
                return AsJsxAttributes().Properties;
        }
        throw new InvalidOperationException("Unhandled case in Node.PropertyList: " + Kind.String());
    }

    public Node[] Properties()
    {
        var list = PropertyList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public NodeList ElementList()
    {
        switch (Kind)
        {
            case Kind.NamedImports:
                return AsNamedImports().Elements;
            case Kind.NamedExports:
                return AsNamedExports().Elements;
            case Kind.ObjectBindingPattern:
            case Kind.ArrayBindingPattern:
                return AsBindingPattern().Elements;
            case Kind.ArrayLiteralExpression:
                return AsArrayLiteralExpression().Elements;
            case Kind.TupleType:
                return AsTupleTypeNode().Elements;
        }
        throw new InvalidOperationException("Unhandled case in Node.ElementList: " + Kind.String());
    }

    public Node[] Elements()
    {
        var list = ElementList();
        if (list != null)
        {
            return list.Nodes;
        }
        return null;
    }

    public Node PostfixToken()
    {
        switch (Kind)
        {
            case Kind.MethodDeclaration:
                return AsMethodDeclaration().PostfixToken;
            case Kind.ShorthandPropertyAssignment:
                return AsShorthandPropertyAssignment().PostfixToken;
            case Kind.MethodSignature:
                return AsMethodSignatureDeclaration().PostfixToken;
            case Kind.PropertySignature:
                return AsPropertySignatureDeclaration().PostfixToken;
            case Kind.PropertyAssignment:
                return AsPropertyAssignment().PostfixToken;
            case Kind.PropertyDeclaration:
                return AsPropertyDeclaration().PostfixToken;
            case Kind.EnumMember:
                return AsEnumMember().PostfixToken;
            case Kind.GetAccessor:
                return AsGetAccessorDeclaration().PostfixToken;
            case Kind.SetAccessor:
                return AsSetAccessorDeclaration().PostfixToken;
        }
        return null;
    }

    public Node QuestionToken()
    {
        switch (Kind)
        {
            case Kind.Parameter:
                return AsParameterDeclaration().QuestionToken;
            case Kind.ConditionalExpression:
                return AsConditionalExpression().QuestionToken;
            case Kind.MappedType:
                return AsMappedTypeNode().QuestionToken;
            case Kind.NamedTupleMember:
                return AsNamedTupleMember().QuestionToken;
        }
        var postfix = PostfixToken();
        if (postfix != null && postfix.Kind == Kind.QuestionToken)
        {
            return postfix;
        }
        return null;
    }

    public Node QuestionDotToken()
    {
        switch (Kind)
        {
            case Kind.ElementAccessExpression:
                return AsElementAccessExpression().QuestionDotToken;
            case Kind.PropertyAccessExpression:
                return AsPropertyAccessExpression().QuestionDotToken;
            case Kind.CallExpression:
                return AsCallExpression().QuestionDotToken;
            case Kind.TaggedTemplateExpression:
                return AsTaggedTemplateExpression().QuestionDotToken;
        }
        throw new InvalidOperationException("Unhandled case in Node.QuestionDotToken: " + Kind.String());
    }

    public Node TypeExpression()
    {
        switch (Kind)
        {
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                return AsJSDocParameterOrPropertyTag().TypeExpression;
            case Kind.JSDocReturnTag:
                return AsJSDocReturnTag().TypeExpression;
            case Kind.JSDocTypeTag:
                return AsJSDocTypeTag().TypeExpression;
            case Kind.JSDocTypedefTag:
                return AsJSDocTypedefTag().TypeExpression;
            case Kind.JSDocCallbackTag:
                return AsJSDocCallbackTag().TypeExpression;
            case Kind.JSDocSatisfiesTag:
                return AsJSDocSatisfiesTag().TypeExpression;
            case Kind.JSDocThrowsTag:
                return AsJSDocThrowsTag().TypeExpression;
        }
        throw new InvalidOperationException("Unhandled case in Node.TypeExpression: " + Kind.String());
    }

    public Node ClassName()
    {
        switch (Kind)
        {
            case Kind.JSDocAugmentsTag:
                return AsJSDocAugmentsTag().ClassName;
            case Kind.JSDocImplementsTag:
                return AsJSDocImplementsTag().ClassName;
        }
        throw new InvalidOperationException("Unhandled case in Node.ClassName: " + Kind.String());
    }

    /// <summary>
    /// Determines if `n` contains `descendant` by walking up the `Parent` pointers from `descendant`. This method
    /// panics if `descendant` or one of its ancestors is not parented except when that node is a `SourceFile`.
    /// </summary>
    public bool Contains(Node descendant)
    {
        while (descendant != null)
        {
            if (descendant == this)
            {
                return true;
            }
            var parent = descendant.Parent;
            if (parent == null && !AstUtil.IsSourceFile(descendant))
            {
                throw new InvalidOperationException("descendant is not parented");
            }
            descendant = parent;
        }
        return false;
    }

    // Node casts

    public FlowSwitchClauseData AsFlowSwitchClauseData()
    {
        if (Kind != Kind.kindFlowSwitchClauseData)
        {
            throw new InvalidOperationException("Invalid node cast to FlowSwitchClauseData");
        }
        return Unsafe.As<FlowSwitchClauseData>(this);
    }

    public FlowReduceLabelData AsFlowReduceLabelData()
    {
        if (Kind != Kind.kindFlowReduceLabelData)
        {
            throw new InvalidOperationException("Invalid node cast to FlowReduceLabelData");
        }
        return Unsafe.As<FlowReduceLabelData>(this);
    }

    // NodeDefault: Go keeps these methods one promotion level below the base fields; in C# they are the Node
    // defaults that node classes override (the generator computes Go's method selection per node).

    internal virtual SF computeSubtreeFacts() => SF.None;

    internal virtual SF propagateSubtreeFacts() => SubtreeFacts() & ~SF.SubtreeExclusionsNode;

    /// <summary>
    /// Go dispatches on Kind: CompositeBase nodes cache their facts (subtreeFactsWorker), other nodes compute them.
    /// </summary>
    public virtual SF SubtreeFacts() => computeSubtreeFacts();

    /// <summary>if you provide null for file, this code will walk to the root of the tree to find the file</summary>
    public Node[] JSDoc(SourceFile file)
    {
        if ((Flags & NodeFlags.HasJSDoc) == 0)
        {
            return null;
        }
        if (file == null)
        {
            file = AstUtil.GetSourceFileOfNode(this);
            if (file == null)
            {
                return null;
            }
        }
        if (file.hasLazyJSDoc)
        {
            return file.resolveJSDoc(this);
        }
        return file.jsdocCacheGet(this);
    }

    /// <summary>
    /// EagerJSDoc returns JSDoc nodes that have already been parsed and cached, without triggering lazy JSDoc parsing.
    /// </summary>
    public Node[] EagerJSDoc(SourceFile file)
    {
        if ((Flags & NodeFlags.HasJSDoc) == 0)
        {
            return null;
        }
        if (file == null)
        {
            file = AstUtil.GetSourceFileOfNode(this);
            if (file == null)
            {
                return null;
            }
        }
        if (file.hasLazyJSDoc)
        {
            file.jsdocMu.EnterReadLock();
            try
            {
                return file.jsdocCacheGet(this);
            }
            finally
            {
                file.jsdocMu.ExitReadLock();
            }
        }
        return file.jsdocCacheGet(this);
    }

    public bool IsJSDoc() => Kind == Kind.JSDoc;
}

/// <summary>Go: <c>type MutableNode Node</c> — the same node viewed through its mutation methods.</summary>
public readonly partial struct MutableNode
{
    private readonly Node n;

    internal MutableNode(Node node) => n = node;

    public Node Node => n;

    public void SetExpression(Node expr)
    {
        switch (n.Kind)
        {
            case Kind.PropertyAccessExpression:
                n.AsPropertyAccessExpression().Expression = expr;
                break;
            case Kind.ElementAccessExpression:
                n.AsElementAccessExpression().Expression = expr;
                break;
            case Kind.ParenthesizedExpression:
                n.AsParenthesizedExpression().Expression = expr;
                break;
            case Kind.CallExpression:
                n.AsCallExpression().Expression = expr;
                break;
            case Kind.NewExpression:
                n.AsNewExpression().Expression = expr;
                break;
            case Kind.ExpressionWithTypeArguments:
                n.AsExpressionWithTypeArguments().Expression = expr;
                break;
            case Kind.ComputedPropertyName:
                n.AsComputedPropertyName().Expression = expr;
                break;
            case Kind.NonNullExpression:
                n.AsNonNullExpression().Expression = expr;
                break;
            case Kind.TypeAssertionExpression:
                n.AsTypeAssertion().Expression = expr;
                break;
            case Kind.AsExpression:
                n.AsAsExpression().Expression = expr;
                break;
            case Kind.SatisfiesExpression:
                n.AsSatisfiesExpression().Expression = expr;
                break;
            case Kind.TypeOfExpression:
                n.AsTypeOfExpression().Expression = expr;
                break;
            case Kind.SpreadAssignment:
                n.AsSpreadAssignment().Expression = expr;
                break;
            case Kind.SpreadElement:
                n.AsSpreadElement().Expression = expr;
                break;
            case Kind.TemplateSpan:
                n.AsTemplateSpan().Expression = expr;
                break;
            case Kind.DeleteExpression:
                n.AsDeleteExpression().Expression = expr;
                break;
            case Kind.VoidExpression:
                n.AsVoidExpression().Expression = expr;
                break;
            case Kind.AwaitExpression:
                n.AsAwaitExpression().Expression = expr;
                break;
            case Kind.YieldExpression:
                n.AsYieldExpression().Expression = expr;
                break;
            case Kind.PartiallyEmittedExpression:
                n.AsPartiallyEmittedExpression().Expression = expr;
                break;
            case Kind.IfStatement:
                n.AsIfStatement().Expression = expr;
                break;
            case Kind.DoStatement:
                n.AsDoStatement().Expression = expr;
                break;
            case Kind.WhileStatement:
                n.AsWhileStatement().Expression = expr;
                break;
            case Kind.WithStatement:
                n.AsWithStatement().Expression = expr;
                break;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                n.AsForInOrOfStatement().Expression = expr;
                break;
            case Kind.SwitchStatement:
                n.AsSwitchStatement().Expression = expr;
                break;
            case Kind.CaseClause:
                n.AsCaseClause().Expression = expr;
                break;
            case Kind.ExpressionStatement:
                n.AsExpressionStatement().Expression = expr;
                break;
            case Kind.ReturnStatement:
                n.AsReturnStatement().Expression = expr;
                break;
            case Kind.ThrowStatement:
                n.AsThrowStatement().Expression = expr;
                break;
            case Kind.ExternalModuleReference:
                n.AsExternalModuleReference().Expression = expr;
                break;
            case Kind.ExportAssignment:
                n.AsExportAssignment().Expression = expr;
                break;
            case Kind.Decorator:
                n.AsDecorator().Expression = expr;
                break;
            case Kind.JsxExpression:
                n.AsJsxExpression().Expression = expr;
                break;
            case Kind.JsxSpreadAttribute:
                n.AsJsxSpreadAttribute().Expression = expr;
                break;
            default:
                throw new InvalidOperationException("Unhandled case in mutableNode.SetExpression: " + n.Kind.String());
        }
    }

    public void SetType(Node t)
    {
        switch (n.Kind)
        {
            case Kind.VariableDeclaration:
                n.AsVariableDeclaration().Type = t;
                break;
            case Kind.Parameter:
                n.AsParameterDeclaration().Type = t;
                break;
            case Kind.PropertySignature:
                n.AsPropertySignatureDeclaration().Type = t;
                break;
            case Kind.PropertyDeclaration:
                n.AsPropertyDeclaration().Type = t;
                break;
            case Kind.PropertyAssignment:
                n.AsPropertyAssignment().Type = t;
                break;
            case Kind.ShorthandPropertyAssignment:
                n.AsShorthandPropertyAssignment().Type = t;
                break;
            case Kind.TypePredicate:
                n.AsTypePredicateNode().Type = t;
                break;
            case Kind.ParenthesizedType:
                n.AsParenthesizedTypeNode().Type = t;
                break;
            case Kind.TypeOperator:
                n.AsTypeOperatorNode().Type = t;
                break;
            case Kind.MappedType:
                n.AsMappedTypeNode().Type = t;
                break;
            case Kind.TypeAssertionExpression:
                n.AsTypeAssertion().Type = t;
                break;
            case Kind.AsExpression:
                n.AsAsExpression().Type = t;
                break;
            case Kind.SatisfiesExpression:
                n.AsSatisfiesExpression().Type = t;
                break;
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                n.AsTypeAliasDeclaration().Type = t;
                break;
            case Kind.NamedTupleMember:
                n.AsNamedTupleMember().Type = t;
                break;
            case Kind.OptionalType:
                n.AsOptionalTypeNode().Type = t;
                break;
            case Kind.RestType:
                n.AsRestTypeNode().Type = t;
                break;
            case Kind.TemplateLiteralTypeSpan:
                n.AsTemplateLiteralTypeSpan().Type = t;
                break;
            case Kind.JSDocTypeExpression:
                n.AsJSDocTypeExpression().Type = t;
                break;
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                n.AsJSDocParameterOrPropertyTag().TypeExpression = t;
                break;
            case Kind.JSDocNullableType:
                n.AsJSDocNullableType().Type = t;
                break;
            case Kind.JSDocNonNullableType:
                n.AsJSDocNonNullableType().Type = t;
                break;
            case Kind.JSDocOptionalType:
                n.AsJSDocOptionalType().Type = t;
                break;
            case Kind.ExportAssignment:
                n.AsExportAssignment().Type = t;
                break;
            case Kind.BinaryExpression:
                n.AsBinaryExpression().Type = t;
                break;
            default:
                var funcLike = n.FunctionLikeData();
                if (funcLike != null)
                {
                    funcLike.Type = t;
                }
                else
                {
                    throw new InvalidOperationException("Unhandled case in mutableNode.SetType: " + n.Kind.String());
                }
                break;
        }
    }

    public void SetInitializer(Node initializer)
    {
        switch (n.Kind)
        {
            case Kind.VariableDeclaration:
                n.AsVariableDeclaration().Initializer = initializer;
                break;
            case Kind.Parameter:
                n.AsParameterDeclaration().Initializer = initializer;
                break;
            case Kind.BindingElement:
                n.AsBindingElement().Initializer = initializer;
                break;
            case Kind.PropertyDeclaration:
                n.AsPropertyDeclaration().Initializer = initializer;
                break;
            case Kind.PropertySignature:
                n.AsPropertySignatureDeclaration().Initializer = initializer;
                break;
            case Kind.PropertyAssignment:
                n.AsPropertyAssignment().Initializer = initializer;
                break;
            case Kind.EnumMember:
                n.AsEnumMember().Initializer = initializer;
                break;
            case Kind.ForStatement:
                n.AsForStatement().Initializer = initializer;
                break;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                n.AsForInOrOfStatement().Initializer = initializer;
                break;
            case Kind.JsxAttribute:
                n.AsJsxAttribute().Initializer = initializer;
                break;
            default:
                throw new InvalidOperationException("Unhandled case in mutableNode.SetInitializer");
        }
    }
}

public enum AccessKind
{
    Read = 0, // Only reads from a variable
    Write = 1, // Only writes to a variable without ever reading it. E.g.: `x=1;`.
    ReadWrite = 2, // Reads from and writes to a variable. E.g.: `f(x++);`, `x/=1`.
}

// Aliases for Node unions not covered by ast_generated.go (NamedMember, AnyValidImportOrReExport,
// ValidImportTypeNode, TypeOnlyImportDeclaration, StringLiteralLike, ObjectLiteralLike,
// AnyImportOrRequireStatement) are all plain Node in C#.

public static partial class AstUtil
{
    public static bool IsWriteOnlyAccess(Node node) => accessKind(node) == AccessKind.Write;

    public static bool IsWriteAccess(Node node) => accessKind(node) != AccessKind.Read;

    public static bool IsWriteAccessForReference(Node node)
    {
        var decl = GetDeclarationFromName(node);
        return (decl != null && declarationIsWriteAccess(decl)) || node.Kind == Kind.DefaultKeyword || IsWriteAccess(node);
    }

    public static Node GetDeclarationFromName(Node name)
    {
        if (name == null || name.Parent == null)
        {
            return null;
        }
        var parent = name.Parent;
        switch (name.Kind)
        {
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
                if (IsComputedPropertyName(parent))
                {
                    return parent.Parent;
                }
                goto case Kind.Identifier;
            case Kind.Identifier:
                if (IsDeclaration(parent))
                {
                    if (parent.Name() == name)
                    {
                        return parent;
                    }
                    return null;
                }
                if (IsQualifiedName(parent))
                {
                    var tag = parent.Parent;
                    if (IsJSDocParameterTag(tag) && tag.Name() == parent)
                    {
                        return tag;
                    }
                    return null;
                }
                var binExp = parent.Parent;
                if (IsBinaryExpression(binExp) && GetAssignmentDeclarationKind(binExp) != JSDeclarationKind.None)
                {
                    // (binExp.left as BindableStaticNameExpression).symbol || binExp.symbol
                    var leftHasSymbol = false;
                    if (binExp.AsBinaryExpression().Left != null && binExp.AsBinaryExpression().Left.Symbol() != null)
                    {
                        leftHasSymbol = true;
                    }
                    if (leftHasSymbol || binExp.Symbol() != null)
                    {
                        if (GetNameOfDeclaration(binExp) == name)
                        {
                            return binExp;
                        }
                    }
                }
                break;
            case Kind.PrivateIdentifier:
                if (IsDeclaration(parent) && parent.Name() == name)
                {
                    return parent;
                }
                break;
        }
        return null;
    }

    internal static bool declarationIsWriteAccess(Node decl)
    {
        if (decl == null)
        {
            return false;
        }
        // Consider anything in an ambient declaration to be a write access since it may be coming from JS.
        if ((decl.Flags & NodeFlags.Ambient) != 0)
        {
            return true;
        }

        switch (decl.Kind)
        {
            case Kind.BinaryExpression:
            case Kind.BindingElement:
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.DefaultKeyword:
            case Kind.EnumDeclaration:
            case Kind.EnumMember:
            case Kind.ExportSpecifier:
            case Kind.ImportClause: // default import
            case Kind.ImportEqualsDeclaration:
            case Kind.ImportSpecifier:
            case Kind.InterfaceDeclaration:
            case Kind.JSDocCallbackTag:
            case Kind.JSDocTypedefTag:
            case Kind.JsxAttribute:
            case Kind.ModuleDeclaration:
            case Kind.NamespaceExportDeclaration:
            case Kind.NamespaceImport:
            case Kind.NamespaceExport:
            case Kind.Parameter:
            case Kind.ShorthandPropertyAssignment:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.TypeParameter:
                return true;

            case Kind.PropertyAssignment:
                // In `({ x: y } = 0);`, `x` is not a write access.
                return !IsArrayLiteralOrObjectLiteralDestructuringPattern(decl.Parent);

            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.Constructor:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                // functions considered write if they provide a value (have a body)
                switch (decl.Kind)
                {
                    case Kind.FunctionDeclaration:
                        return decl.AsFunctionDeclaration().Body != null;
                    case Kind.FunctionExpression:
                        return decl.AsFunctionExpression().Body != null;
                    case Kind.Constructor:
                        // constructor node stores body on the parent? treat same as others
                        return decl.AsConstructorDeclaration().Body != null;
                    case Kind.MethodDeclaration:
                        return decl.AsMethodDeclaration().Body != null;
                    case Kind.GetAccessor:
                        return decl.AsGetAccessorDeclaration().Body != null;
                    case Kind.SetAccessor:
                        return decl.AsSetAccessorDeclaration().Body != null;
                }
                return false;

            case Kind.VariableDeclaration:
            case Kind.PropertyDeclaration:
                // variable/property write if initializer present or is in catch clause
                var hasInit = false;
                switch (decl.Kind)
                {
                    case Kind.VariableDeclaration:
                        hasInit = decl.AsVariableDeclaration().Initializer != null;
                        break;
                    case Kind.PropertyDeclaration:
                        hasInit = decl.AsPropertyDeclaration().Initializer != null;
                        break;
                }
                return hasInit || IsCatchClause(decl.Parent);

            case Kind.MethodSignature:
            case Kind.PropertySignature:
            case Kind.JSDocPropertyTag:
            case Kind.JSDocParameterTag:
                return false;

            default:
                // preserve TS behavior: crash on unexpected kinds
                throw new InvalidOperationException("Unhandled case in declarationIsWriteAccess");
        }
    }

    public static bool IsArrayLiteralOrObjectLiteralDestructuringPattern(Node node)
    {
        if (!(IsArrayLiteralExpression(node) || IsObjectLiteralExpression(node)))
        {
            return false;
        }
        var parent = node.Parent;
        // [a,b,c] from:
        // [a, b, c] = someExpression;
        if (IsBinaryExpression(parent) && parent.AsBinaryExpression().Left == node && parent.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken)
        {
            return true;
        }
        // [a, b, c] from:
        // for([a, b, c] of expression)
        if (IsForOfStatement(parent) && parent.Initializer() == node)
        {
            return true;
        }
        // {x, a: {a, b, c} } = someExpression
        if (IsPropertyAssignment(parent))
        {
            return IsArrayLiteralOrObjectLiteralDestructuringPattern(parent.Parent);
        }
        // [a, b, c] of
        // [x, [a, b, c] ] = someExpression
        return IsArrayLiteralOrObjectLiteralDestructuringPattern(parent);
    }

    internal static AccessKind accessKind(Node node)
    {
        var parent = node.Parent;
        if (parent == null)
        {
            return AccessKind.Read;
        }
        switch (parent.Kind)
        {
            case Kind.ParenthesizedExpression:
                return accessKind(parent);
            case Kind.PrefixUnaryExpression:
            {
                var @operator = parent.AsPrefixUnaryExpression().Operator;
                if (@operator == Kind.PlusPlusToken || @operator == Kind.MinusMinusToken)
                {
                    return AccessKind.ReadWrite;
                }
                return AccessKind.Read;
            }
            case Kind.PostfixUnaryExpression:
            {
                var @operator = parent.AsPostfixUnaryExpression().Operator;
                if (@operator == Kind.PlusPlusToken || @operator == Kind.MinusMinusToken)
                {
                    return AccessKind.ReadWrite;
                }
                return AccessKind.Read;
            }
            case Kind.BinaryExpression:
                if (parent.AsBinaryExpression().Left == node)
                {
                    var @operator = parent.AsBinaryExpression().OperatorToken;
                    if (IsAssignmentOperator(@operator.Kind))
                    {
                        if (@operator.Kind == Kind.EqualsToken)
                        {
                            return AccessKind.Write;
                        }
                        return AccessKind.ReadWrite;
                    }
                }
                return AccessKind.Read;
            case Kind.PropertyAccessExpression:
                if (parent.AsPropertyAccessExpression().Name() != node)
                {
                    return AccessKind.Read;
                }
                return accessKind(parent);
            case Kind.PropertyAssignment:
            {
                var parentAccess = accessKind(parent.Parent);
                // In `({ x: varname }) = { x: 1 }`, the left `x` is a read, the right `x` is a write.
                if (node == parent.AsPropertyAssignment().Name())
                {
                    return reverseAccessKind(parentAccess);
                }
                return parentAccess;
            }
            case Kind.ShorthandPropertyAssignment:
                // Assume it's the local variable being accessed, since we don't check public properties for --noUnusedLocals.
                if (node == parent.AsShorthandPropertyAssignment().ObjectAssignmentInitializer)
                {
                    return AccessKind.Read;
                }
                return accessKind(parent.Parent);
            case Kind.ArrayLiteralExpression:
                return accessKind(parent);
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                if (node == parent.AsForInOrOfStatement().Initializer)
                {
                    return AccessKind.Write;
                }
                return AccessKind.Read;
            default:
                return AccessKind.Read;
        }
    }

    internal static AccessKind reverseAccessKind(AccessKind a)
    {
        switch (a)
        {
            case AccessKind.Read:
                return AccessKind.Write;
            case AccessKind.Write:
                return AccessKind.Read;
            case AccessKind.ReadWrite:
                return AccessKind.ReadWrite;
        }
        throw new InvalidOperationException("Unhandled case in reverseAccessKind");
    }

    // DeclarationBase

    public static bool IsDeclarationNode(Node node) => node.DeclarationData() != null;

    // LocalsContainerBase

    public static bool IsLocalsContainer(Node node) => node.LocalsContainerData() != null;

    public static bool IsTypeOrJSTypeAliasDeclaration(Node node) =>
        node.Kind == Kind.TypeAliasDeclaration || node.Kind == Kind.JSTypeAliasDeclaration;

    public static bool IsImportDeclarationOrJSImportDeclaration(Node node) =>
        node.Kind == Kind.ImportDeclaration || node.Kind == Kind.JSImportDeclaration;

    public static bool IsAnyExportAssignment(Node node) => node.Kind == Kind.ExportAssignment;

    // Hand-written visitor implementations for nodes with runtime-dependent
    // child ordering. Generated code in Nodes.Generated.cs delegates to these.

    internal static bool forEachChild_JSDocParameterOrPropertyTag(JSDocParameterOrPropertyTag node, Visitor v) =>
        visit(v, node.TagName) ||
        (node.IsNameFirst &&
            (visit(v, node.name) || visit(v, node.TypeExpression))) ||
        (!node.IsNameFirst &&
            (visit(v, node.TypeExpression) || visit(v, node.name))) ||
        visitNodeList(v, node.Comment);

    internal static bool forEachChild_JSDocParameterOrPropertyTag<TVisitor>(JSDocParameterOrPropertyTag node, ref TVisitor v)
        where TVisitor : struct, INodeVisitor, allows ref struct =>
        visit(ref v, node.TagName) ||
        (node.IsNameFirst &&
            (visit(ref v, node.name) || visit(ref v, node.TypeExpression))) ||
        (!node.IsNameFirst &&
            (visit(ref v, node.TypeExpression) || visit(ref v, node.name))) ||
        visitNodeList(ref v, node.Comment);

    internal static Node visitEachChild_JSDocParameterOrPropertyTag(JSDocParameterOrPropertyTag node, NodeVisitor v)
    {
        var tagName = v.visitNode(node.TagName);
        Node name, typeExpression;
        if (node.IsNameFirst)
        {
            name = v.visitNode(node.name);
            typeExpression = v.visitNode(node.TypeExpression);
        }
        else
        {
            typeExpression = v.visitNode(node.TypeExpression);
            name = v.visitNode(node.name);
        }
        return v.Factory.UpdateJSDocParameterOrPropertyTag(node, requiredChild(node.TagName, tagName), requiredChild(node.name, name), node.IsBracketed, typeExpression, node.IsNameFirst, v.visitNodes(node.Comment));
    }
}

/// <summary>Go: the grammarErrorOnNode callback of GetResolutionModeOverride.</summary>
public delegate bool GrammarErrorOnNode(Node node, TsSharp.DiagnosticMessages.Message message, params ReadOnlySpan<object> args);

public static class NodeExtensions
{
    /// <summary>Go: <c>func (node *ImportAttributesNode) GetResolutionModeOverride(...)</c> (nil receiver allowed).</summary>
    public static (ModuleKind mode, bool ok) GetResolutionModeOverride(this Node node, GrammarErrorOnNode grammarErrorOnNode)
    {
        if (node == null)
        {
            return (ResolutionMode.None, false);
        }

        var attributes = node.AsImportAttributes().Attributes;

        Node attribute = null;
        foreach (var a in attributes.Nodes)
        {
            if (a.Name().Text() == "resolution-mode")
            {
                attribute = a;
                break;
            }
        }
        if (attribute == null)
        {
            return (ResolutionMode.None, false);
        }

        var elem = attribute.AsImportAttribute();
        if (!AstUtil.IsStringLiteralLike(elem.Value))
        {
            return (ResolutionMode.None, false);
        }
        if (elem.Value.Text() != "import" && elem.Value.Text() != "require")
        {
            grammarErrorOnNode?.Invoke(elem.Value, TsSharp.DiagnosticMessages.Diagnostics.X_resolution_mode_should_be_either_require_or_import);
            return (ResolutionMode.None, false);
        }
        if (elem.Value.Text() == "import")
        {
            return (ResolutionMode.ESM, true);
        }
        else
        {
            return (ModuleKind.CommonJS, true);
        }
    }
}
