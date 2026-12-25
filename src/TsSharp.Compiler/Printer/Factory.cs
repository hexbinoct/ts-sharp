// Ported from TypeScript v7.1.2: tsc/internal/printer/factory.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// DIVERGENCE (structural): Go declares `type NodeFactory struct { ast.NodeFactory; emitContext *EmitContext }` in package
// printer. A second C# class named NodeFactory would be ambiguous (CS0104) in every transformer that imports both
// TsSharp.Ast and TsSharp.Printing, and ast's NodeFactory is sealed. So the printer factory IS the ast NodeFactory: the
// emit context lives in an extra field of TsSharp.Ast.NodeFactory (partial part below, only set by
// PrinterUtil.NewNodeFactory), and the printer.NodeFactory methods are C# extension members on it. Go code written
// against `*printer.NodeFactory` maps to `NodeFactory` with `using TsSharp.Printing;`.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.TsPath;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Ast
{
    public sealed partial class NodeFactory
    {
        /// <summary>Go: <c>printer.NodeFactory.emitContext</c>. Null for factories not created by PrinterUtil.NewNodeFactory.</summary>
        internal EmitContext emitContext;
    }
}

namespace TsSharp.Printing
{
    using TsSharp.Ast;

    public enum PrivateIdentifierKind
    {
        Field, // "f"
        Method, // "m"
        Accessor, // "a"
        Untransformed, // "untransformed"
    }

    public struct NameOptions
    {
        public bool AllowComments; // indicates whether comments may be emitted for the name.
        public bool AllowSourceMaps; // indicates whether source maps may be emitted for the name.
    }

    public struct AssignedNameOptions
    {
        public bool AllowComments; // indicates whether comments may be emitted for the name.
        public bool AllowSourceMaps; // indicates whether source maps may be emitted for the name.
        public bool IgnoreAssignedName; // indicates whether the assigned name of a declaration shouldn't be considered.
    }

    public static partial class PrinterUtil
    {
        public static NodeFactory NewNodeFactory(EmitContext context)
        {
            var f = AstUtil.NewNodeFactory(new NodeFactoryHooks
            {
                OnCreate = context.onCreate,
                OnUpdate = context.onUpdate,
                OnClone = context.onClone,
            });
            f.emitContext = context;
            return f;
        }

        /// <summary>Go: <c>string(PrivateIdentifierKind)</c>.</summary>
        public static string String(this PrivateIdentifierKind kind) => kind switch
        {
            PrivateIdentifierKind.Field => "f",
            PrivateIdentifierKind.Method => "m",
            PrivateIdentifierKind.Accessor => "a",
            _ => "untransformed",
        };

        internal static List<Node> flattenCommaElement(Node node, List<Node> expressions)
        {
            if (AstUtil.IsBinaryExpression(node) && AstUtil.NodeIsSynthesized(node) && node.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken)
            {
                expressions = flattenCommaElement(node.AsBinaryExpression().Left, expressions);
                expressions = flattenCommaElement(node.AsBinaryExpression().Right, expressions);
            }
            else
            {
                expressions.Add(node);
            }
            return expressions;
        }

        internal static List<Node> flattenCommaElements(ReadOnlySpan<Node> expressions)
        {
            var result = new List<Node>(expressions.Length);
            foreach (var expression in expressions)
            {
                result = flattenCommaElement(expression, result);
            }
            return result;
        }

        //
        // Utilities
        //

        public static Node CreateEntityNameFromExpression(NodeFactory f, Node node)
        {
            if (AstUtil.IsIdentifier(node))
            {
                return f.DeepCloneNode(node);
            }
            Debug.Assert(AstUtil.IsPropertyAccessExpression(node) && AstUtil.IsIdentifier(node.Name()));
            return f.NewQualifiedName(
                CreateEntityNameFromExpression(f, node.Expression()),
                f.DeepCloneNode(node.Name()));
        }
    }

    /// <summary>Go: the methods of <c>printer.NodeFactory</c>.</summary>
    public static class NodeFactoryExtensions
    {
        extension(NodeFactory f)
        {
            internal Node newGeneratedIdentifier(GeneratedIdentifierFlags kind, string text, Node node, AutoGenerateOptions options)
            {
                var id = PrinterUtil.NextAutoGenerateId();

                if (string.IsNullOrEmpty(text))
                {
                    if (node == null)
                    {
                        text = "(auto@" + id.ToString(CultureInfo.InvariantCulture) + ")";
                    }
                    else if (AstUtil.IsMemberName(node))
                    {
                        text = node.Text();
                    }
                    else
                    {
                        text = "(generated@" + AstUtil.GetNodeId(f.emitContext.getNodeForGeneratedNameWorker(node, id)).ToString(CultureInfo.InvariantCulture) + ")";
                    }
                    text = PrinterUtil.FormatGeneratedName(false /*privateName*/, options.Prefix, text, options.Suffix);
                }

                var name = f.NewIdentifier(text);
                var autoGenerate = new AutoGenerateInfo
                {
                    Id = id,
                    Flags = kind | (options.Flags & ~GeneratedIdentifierFlags.KindMask),
                    Prefix = options.Prefix,
                    Suffix = options.Suffix,
                    Node = node,
                };
                f.emitContext.autoGenerate ??= new Dictionary<Node, AutoGenerateInfo>();
                f.emitContext.autoGenerate[name] = autoGenerate;
                return name;
            }

            /// <summary>
            /// Allocates a new temp variable name, but does not record it in the environment. It is recommended to pass this to either
            /// `AddVariableDeclaration` or `AddLexicalDeclaration` to ensure it is properly tracked, if you are not otherwise handling
            /// it yourself.
            /// </summary>
            public Node NewTempVariable() => f.NewTempVariableEx(default);

            /// <summary>Allocates a new temp variable name, but does not record it in the environment.</summary>
            public Node NewTempVariableEx(AutoGenerateOptions options) =>
                f.newGeneratedIdentifier(GeneratedIdentifierFlags.Auto, "", null /*node*/, options);

            /// <summary>Allocates a new loop variable name.</summary>
            public Node NewLoopVariable() => f.NewLoopVariableEx(default);

            /// <summary>Allocates a new loop variable name.</summary>
            public Node NewLoopVariableEx(AutoGenerateOptions options) =>
                f.newGeneratedIdentifier(GeneratedIdentifierFlags.Loop, "", null /*node*/, options);

            /// <summary>Allocates a new unique name based on the provided text.</summary>
            public Node NewUniqueName(string text) => f.NewUniqueNameEx(text, default);

            /// <summary>Allocates a new unique name based on the provided text.</summary>
            public Node NewUniqueNameEx(string text, AutoGenerateOptions options) =>
                f.newGeneratedIdentifier(GeneratedIdentifierFlags.Unique, text, null /*node*/, options);

            /// <summary>Allocates a new unique name based on the provided node.</summary>
            public Node NewGeneratedNameForNode(Node node) => f.NewGeneratedNameForNodeEx(node, default);

            /// <summary>Allocates a new unique name based on the provided node.</summary>
            public Node NewGeneratedNameForNodeEx(Node node, AutoGenerateOptions options)
            {
                if (!string.IsNullOrEmpty(options.Prefix) || !string.IsNullOrEmpty(options.Suffix))
                {
                    options.Flags |= GeneratedIdentifierFlags.Optimistic;
                }

                return f.newGeneratedIdentifier(GeneratedIdentifierFlags.Node, "", node, options);
            }

            internal Node newGeneratedPrivateIdentifier(GeneratedIdentifierFlags kind, string text, Node node, AutoGenerateOptions options)
            {
                var id = PrinterUtil.NextAutoGenerateId();

                if (string.IsNullOrEmpty(text))
                {
                    if (node == null)
                    {
                        text = "(auto@" + id.ToString(CultureInfo.InvariantCulture) + ")";
                    }
                    else if (AstUtil.IsMemberName(node))
                    {
                        text = node.Text();
                    }
                    else
                    {
                        text = "(generated@" + AstUtil.GetNodeId(f.emitContext.getNodeForGeneratedNameWorker(node, id)).ToString(CultureInfo.InvariantCulture) + ")";
                    }
                    text = PrinterUtil.FormatGeneratedName(true /*privateName*/, options.Prefix, text, options.Suffix);
                }
                else if (!text.StartsWith('#'))
                {
                    throw new InvalidOperationException("First character of private identifier must be #: " + text);
                }

                var name = f.NewPrivateIdentifier(text);
                var autoGenerate = new AutoGenerateInfo
                {
                    Id = id,
                    Flags = kind | (options.Flags & ~GeneratedIdentifierFlags.KindMask),
                    Prefix = options.Prefix,
                    Suffix = options.Suffix,
                    Node = node,
                };
                f.emitContext.autoGenerate ??= new Dictionary<Node, AutoGenerateInfo>();
                f.emitContext.autoGenerate[name] = autoGenerate;
                return name;
            }

            /// <summary>Allocates a new unique private name based on the provided text.</summary>
            public Node NewUniquePrivateName(string text) => f.NewUniquePrivateNameEx(text, default);

            /// <summary>Allocates a new unique private name based on the provided text.</summary>
            public Node NewUniquePrivateNameEx(string text, AutoGenerateOptions options) =>
                f.newGeneratedPrivateIdentifier(GeneratedIdentifierFlags.Unique, text, null /*node*/, options);

            /// <summary>Allocates a new unique private name based on the provided node.</summary>
            public Node NewGeneratedPrivateNameForNode(Node node) => f.NewGeneratedPrivateNameForNodeEx(node, default);

            /// <summary>Allocates a new unique private name based on the provided node.</summary>
            public Node NewGeneratedPrivateNameForNodeEx(Node node, AutoGenerateOptions options)
            {
                if (!string.IsNullOrEmpty(options.Prefix) || !string.IsNullOrEmpty(options.Suffix))
                {
                    options.Flags |= GeneratedIdentifierFlags.Optimistic;
                }

                return f.newGeneratedPrivateIdentifier(GeneratedIdentifierFlags.Node, "", node, options);
            }

            /// <summary>
            /// Allocates a new StringLiteral whose source text is derived from the provided node. This is often used to create a
            /// string representation of an Identifier or NumericLiteral.
            /// </summary>
            public Node NewStringLiteralFromNode(Node textSourceNode)
            {
                var text = "";
                switch (textSourceNode.Kind)
                {
                    case Kind.Identifier:
                    case Kind.PrivateIdentifier:
                    case Kind.JsxNamespacedName:
                    case Kind.StringLiteral:
                    case Kind.NumericLiteral:
                    case Kind.BigIntLiteral:
                    case Kind.NoSubstitutionTemplateLiteral:
                    case Kind.TemplateHead:
                    case Kind.TemplateMiddle:
                    case Kind.TemplateTail:
                    case Kind.RegularExpressionLiteral:
                        text = textSourceNode.Text();
                        break;
                }
                var node = f.NewStringLiteral(text, TokenFlags.None);
                f.emitContext.textSource ??= new Dictionary<Node, Node>();
                f.emitContext.textSource[node] = textSourceNode;
                return node;
            }

            //
            // Common Tokens
            //

            public Node NewThisExpression() => f.NewKeywordExpression(Kind.ThisKeyword);

            public Node NewTrueExpression() => f.NewKeywordExpression(Kind.TrueKeyword);

            public Node NewFalseExpression() => f.NewKeywordExpression(Kind.FalseKeyword);

            //
            // Common Operators
            //

            public Node NewCommaExpression(Node left, Node right) =>
                f.NewBinaryExpression(null /*modifiers*/, left, null /*typeNode*/, f.NewToken(Kind.CommaToken), right);

            public Node NewAssignmentExpression(Node left, Node right) =>
                f.NewBinaryExpression(null /*modifiers*/, left, null /*typeNode*/, f.NewToken(Kind.EqualsToken), right);

            public Node NewLogicalORExpression(Node left, Node right) =>
                f.NewBinaryExpression(null /*modifiers*/, left, null /*typeNode*/, f.NewToken(Kind.BarBarToken), right);

            public Node NewLogicalANDExpression(Node left, Node right) =>
                f.NewBinaryExpression(null /*modifiers*/, left, null /*typeNode*/, f.NewToken(Kind.AmpersandAmpersandToken), right);

            public Node NewStrictEqualityExpression(Node left, Node right) =>
                f.NewBinaryExpression(null /*modifiers*/, left, null /*typeNode*/, f.NewToken(Kind.EqualsEqualsEqualsToken), right);

            public Node NewStrictInequalityExpression(Node left, Node right) =>
                f.NewBinaryExpression(null /*modifiers*/, left, null /*typeNode*/, f.NewToken(Kind.ExclamationEqualsEqualsToken), right);

            //
            // Compound Nodes
            //

            public Node NewVoidZeroExpression() => f.NewVoidExpression(f.NewNumericLiteral("0", TokenFlags.None));

            /// <summary>Converts a slice of expressions into a single comma-delimited expression. Returns nil if expressions is nil or empty.</summary>
            public Node InlineExpressions(ReadOnlySpan<Node> expressions)
            {
                if (expressions.Length == 0)
                {
                    return null;
                }
                if (expressions.Length == 1)
                {
                    return expressions[0];
                }
                var flattened = PrinterUtil.flattenCommaElements(expressions);
                var expression = flattened[0];
                for (var i = 1; i < flattened.Count; i++)
                {
                    expression = f.NewCommaExpression(expression, flattened[i]);
                }
                return expression;
            }

            //
            // Utilities
            //

            public Node CreateExpressionFromEntityName(Node node)
            {
                if (AstUtil.IsQualifiedName(node))
                {
                    var left = f.CreateExpressionFromEntityName(node.AsQualifiedName().Left);
                    var right = node.AsQualifiedName().Right.Clone(f.AsNodeFactory());
                    right.Loc = node.AsQualifiedName().Right.Loc;
                    // TODO(rbuckton): Does this need to be parented?
                    right.Parent = node.AsQualifiedName().Right.Parent;
                    var propAccess = f.NewPropertyAccessExpression(left, null, right, NodeFlags.None);
                    propAccess.Loc = node.Loc;
                    return propAccess;
                }
                var res = node.Clone(f.AsNodeFactory());
                res.Loc = node.Loc;
                // TODO(rbuckton): Does this need to be parented?
                res.Parent = node.Parent;
                return res;
            }

            public Node RestoreEnclosingLabel(Node node, LabeledStatement outermostLabeledStatement)
            {
                if (outermostLabeledStatement == null)
                {
                    return node;
                }
                var innerLabel = node;
                if (AstUtil.IsLabeledStatement(outermostLabeledStatement.Statement))
                {
                    innerLabel = f.RestoreEnclosingLabel(node, outermostLabeledStatement.Statement.AsLabeledStatement());
                }
                return f.UpdateLabeledStatement(
                    outermostLabeledStatement,
                    outermostLabeledStatement.Label,
                    innerLabel);
            }

            /// <summary>CreateForOfBindingStatement creates a statement to bind the iteration value.</summary>
            public Node CreateForOfBindingStatement(Node node, Node boundValue)
            {
                if (AstUtil.IsVariableDeclarationList(node))
                {
                    var firstDeclaration = node.AsVariableDeclarationList().Declarations.Nodes[0];
                    var updatedDeclaration = f.UpdateVariableDeclaration(
                        firstDeclaration.AsVariableDeclaration(),
                        firstDeclaration.Name(),
                        null, /*exclamationToken*/
                        null, /*type*/
                        boundValue);
                    var statement = f.NewVariableStatement(
                        null,
                        f.UpdateVariableDeclarationList(
                            node.AsVariableDeclarationList(),
                            f.NewNodeList([updatedDeclaration]),
                            node.AsVariableDeclarationList().Flags));
                    statement.Loc = node.Loc;
                    return statement;
                }
                var updatedExpression = f.NewAssignmentExpression(node, boundValue);
                updatedExpression.Loc = node.Loc;
                var exprStatement = f.NewExpressionStatement(updatedExpression);
                exprStatement.Loc = node.Loc;
                return exprStatement;
            }

            public Node NewTypeCheck(Node value, string tag)
            {
                if (tag == "null")
                {
                    return f.NewStrictEqualityExpression(value, f.NewKeywordExpression(Kind.NullKeyword));
                }
                else if (tag == "undefined")
                {
                    return f.NewStrictEqualityExpression(value, f.NewVoidZeroExpression());
                }
                else
                {
                    return f.NewStrictEqualityExpression(f.NewTypeOfExpression(value), f.NewStringLiteral(tag, TokenFlags.None));
                }
            }

            public Node NewMethodCall(Node @object, Node methodName, NodeSlice argumentsList)
            {
                // Preserve the optionality of `object`.
                if (AstUtil.IsCallExpression(@object) && (@object.Flags & NodeFlags.OptionalChain) != 0)
                {
                    return f.NewCallExpression(
                        f.NewPropertyAccessExpression(@object, null, methodName, NodeFlags.None),
                        null,
                        null,
                        f.NewNodeList(argumentsList),
                        NodeFlags.OptionalChain);
                }
                return f.NewCallExpression(
                    f.NewPropertyAccessExpression(@object, null, methodName, NodeFlags.None),
                    null,
                    null,
                    f.NewNodeList(argumentsList),
                    NodeFlags.None);
            }

            public Node NewGlobalMethodCall(string globalObjectName, string methodName, NodeSlice argumentsList) =>
                f.NewMethodCall(f.NewIdentifier(globalObjectName), f.NewIdentifier(methodName), argumentsList);

            public Node NewFunctionCallCall(Node target, Node thisArg, NodeSlice argumentsList)
            {
                if (thisArg == null)
                {
                    throw new InvalidOperationException("Attempted to construct function call call without this argument expression");
                }
                Node[] args = [thisArg, .. (argumentsList)];
                return f.NewMethodCall(target, f.NewIdentifier("call"), args);
            }

            public Node NewArraySliceCall(Node array, int start)
            {
                Node[] args = null;
                if (start != 0)
                {
                    args = [f.NewNumericLiteral(start.ToString(CultureInfo.InvariantCulture), TokenFlags.None)];
                }
                return f.NewMethodCall(array, f.NewIdentifier("slice"), args);
            }

            /// <summary>
            /// Determines whether a node is a parenthesized expression that can be ignored when recreating outer expressions.
            ///
            /// A parenthesized expression can be ignored when all of the following are true:
            ///
            /// - It's `pos` and `end` are not -1
            /// - It does not have a custom source map range
            /// - It does not have a custom comment range
            /// - It does not have synthetic leading or trailing comments
            ///
            /// If an outermost parenthesized expression is ignored, but the containing expression requires a parentheses around
            /// the expression to maintain precedence, a new parenthesized expression should be created automatically when
            /// the containing expression is created/updated.
            /// </summary>
            internal bool isIgnorableParen(Node node)
            {
                return AstUtil.IsParenthesizedExpression(node) &&
                    AstUtil.NodeIsSynthesized(node) &&
                    AstUtil.RangeIsSynthesized(f.emitContext.SourceMapRange(node)) &&
                    AstUtil.RangeIsSynthesized(f.emitContext.CommentRange(node)); // &&
                // len(emitContext.SyntheticLeadingComments(node)) == 0 &&
                // len(emitContext.SyntheticTrailingComments(node)) == 0
            }

            internal Node updateOuterExpression(Node outerExpression /*OuterExpression*/, Node expression)
            {
                switch (outerExpression.Kind)
                {
                    case Kind.ParenthesizedExpression:
                        return f.UpdateParenthesizedExpression(outerExpression.AsParenthesizedExpression(), expression);
                    case Kind.TypeAssertionExpression:
                        return f.UpdateTypeAssertion(outerExpression.AsTypeAssertion(), outerExpression.Type(), expression);
                    case Kind.AsExpression:
                        return f.UpdateAsExpression(outerExpression.AsAsExpression(), expression, outerExpression.Type());
                    case Kind.SatisfiesExpression:
                        return f.UpdateSatisfiesExpression(outerExpression.AsSatisfiesExpression(), expression, outerExpression.Type());
                    case Kind.NonNullExpression:
                        return f.UpdateNonNullExpression(outerExpression.AsNonNullExpression(), expression, outerExpression.Flags);
                    case Kind.ExpressionWithTypeArguments:
                        return f.UpdateExpressionWithTypeArguments(outerExpression.AsExpressionWithTypeArguments(), expression, outerExpression.TypeArgumentList());
                    case Kind.PartiallyEmittedExpression:
                        return f.UpdatePartiallyEmittedExpression(outerExpression.AsPartiallyEmittedExpression(), expression);
                    default:
                        throw new InvalidOperationException("Unexpected outer expression kind: " + outerExpression.Kind.String());
                }
            }

            public Node RestoreOuterExpressions(Node outerExpression, Node innerExpression, OuterExpressionKinds kinds)
            {
                if (outerExpression != null && AstUtil.IsOuterExpression(outerExpression, kinds) && !f.isIgnorableParen(outerExpression))
                {
                    return f.updateOuterExpression(
                        outerExpression,
                        f.RestoreOuterExpressions(outerExpression.Expression(), innerExpression, OuterExpressionKinds.OEKAll));
                }
                return innerExpression;
            }

            /// <summary>Ensures `"use strict"` is the first statement of a slice of statements.</summary>
            public Node[] EnsureUseStrict(NodeSlice statements)
            {
                if (statements != null && statements.Length > 0)
                {
                    var statement = statements[0];
                    if (AstUtil.IsPrologueDirective(statement) && statement.Expression().Text() == "use strict")
                    {
                        return statements;
                    }
                }
                var useStrictPrologue = f.NewExpressionStatement(f.NewStringLiteral("use strict", TokenFlags.None));
                return [useStrictPrologue, .. (statements)];
            }

            /// <summary>Splits a slice of statements into two parts: standard prologue statements and the rest of the statements.</summary>
            public (NodeSlice prologue, NodeSlice rest) SplitStandardPrologue(NodeSlice source)
            {
                if (source != null)
                {
                    for (var i = 0; i < source.Length; i++)
                    {
                        if (!AstUtil.IsPrologueDirective(source[i]))
                        {
                            return (source[..i], source[i..]);
                        }
                    }
                }
                return (source, null);
            }

            /// <summary>Splits a slice of statements into two parts: custom prologue statements (e.g., with `EFCustomPrologue` set) and the rest of the statements.</summary>
            public (NodeSlice prologue, NodeSlice rest) SplitCustomPrologue(NodeSlice source)
            {
                if (source != null)
                {
                    for (var i = 0; i < source.Length; i++)
                    {
                        var statement = source[i];
                        if (AstUtil.IsPrologueDirective(statement) || (f.emitContext.EmitFlags(statement) & EFCustomPrologue) == 0)
                        {
                            return (source[..i], source[i..]);
                        }
                    }
                }
                return (null, source);
            }

            //
            // Declaration Names
            //

            internal Node getName(Node node, EmitFlags emitFlags, AssignedNameOptions opts)
            {
                Node nodeName = null;
                if (node != null)
                {
                    if (opts.IgnoreAssignedName)
                    {
                        nodeName = AstUtil.GetNonAssignedNameOfDeclaration(node);
                    }
                    else
                    {
                        nodeName = AstUtil.GetNameOfDeclaration(node);
                    }
                }

                if (nodeName != null)
                {
                    var name = nodeName.Clone(f);
                    if (!opts.AllowComments)
                    {
                        emitFlags |= EFNoComments;
                    }
                    if (!opts.AllowSourceMaps)
                    {
                        emitFlags |= EFNoSourceMap;
                    }
                    f.emitContext.AddEmitFlags(name, emitFlags);
                    return name;
                }

                return f.NewGeneratedNameForNode(node);
            }

            /// <summary>
            /// Gets the local name of a declaration. This is primarily used for declarations that can be referred to by name in the
            /// declaration's immediate scope (classes, enums, namespaces). A local name will *never* be prefixed with a module or
            /// namespace export modifier like "exports." when emitted as an expression.
            /// </summary>
            public Node GetLocalName(Node node) => f.GetLocalNameEx(node, default);

            /// <summary>Gets the local name of a declaration.</summary>
            public Node GetLocalNameEx(Node node, AssignedNameOptions opts) => f.getName(node, EFLocalName, opts);

            /// <summary>
            /// Gets the export name of a declaration. This is primarily used for declarations that can be
            /// referred to by name in the declaration's immediate scope (classes, enums, namespaces). An
            /// export name will *always* be prefixed with an module or namespace export modifier like
            /// `"exports."` when emitted as an expression if the name points to an exported symbol.
            /// </summary>
            public Node GetExportName(Node node) => f.GetExportNameEx(node, default);

            /// <summary>Gets the export name of a declaration.</summary>
            public Node GetExportNameEx(Node node, AssignedNameOptions opts) => f.getName(node, EFExportName, opts);

            /// <summary>Gets the name of a declaration to use during emit.</summary>
            public Node GetDeclarationName(Node node) => f.GetDeclarationNameEx(node, default);

            /// <summary>Gets the name of a declaration to use during emit.</summary>
            public Node GetDeclarationNameEx(Node node, NameOptions opts) =>
                f.getName(node, EFNone, new AssignedNameOptions { AllowComments = opts.AllowComments, AllowSourceMaps = opts.AllowSourceMaps });

            public Node GetNamespaceMemberName(Node ns, Node name, NameOptions opts)
            {
                if (!f.emitContext.HasAutoGenerateInfo(name))
                {
                    name = name.Clone(f);
                }
                var qualifiedName = f.NewPropertyAccessExpression(ns, null /*questionDotToken*/, name, NodeFlags.None);
                f.emitContext.AssignCommentAndSourceMapRanges(qualifiedName, name);
                if (!opts.AllowComments)
                {
                    f.emitContext.AddEmitFlags(qualifiedName, EFNoComments);
                }
                if (!opts.AllowSourceMaps)
                {
                    f.emitContext.AddEmitFlags(qualifiedName, EFNoSourceMap);
                }
                return qualifiedName;
            }

            /// <summary>
            /// Gets the export name of a declaration for use in expressions.
            ///
            /// An export name will *always* be prefixed with a module or namespace export modifier like
            /// `"exports."` when emitted as an expression if the name points to an exported symbol.
            /// </summary>
            public Node GetExternalModuleOrNamespaceExportName(Node ns, Node node, bool allowComments, bool allowSourceMaps)
            {
                if (ns != null && AstUtil.HasSyntacticModifier(node, ModifierFlags.Export))
                {
                    var nameOpts = new NameOptions { AllowComments = allowComments, AllowSourceMaps = allowSourceMaps };
                    return f.GetNamespaceMemberName(ns, f.GetDeclarationNameEx(node, nameOpts), nameOpts);
                }
                return f.GetExportNameEx(node, new AssignedNameOptions { AllowComments = allowComments, AllowSourceMaps = allowSourceMaps });
            }

            //
            // Emit Helpers
            //

            /// <summary>Allocates a new Identifier representing a reference to a helper function.</summary>
            public Node NewUnscopedHelperName(string name)
            {
                var node = f.NewIdentifier(name);
                f.emitContext.SetEmitFlags(node, EFHelperName);
                return node;
            }

            internal Node newHelperCall(string helperName, params ReadOnlySpan<Node> arguments) =>
                f.NewCallExpression(
                    f.NewUnscopedHelperName(helperName),
                    null, /*questionDotToken*/
                    null, /*typeArguments*/
                    f.NewNodeList(arguments.ToArray()),
                    NodeFlags.None);

            // TypeScript Helpers

            public Node NewDecorateHelper(NodeSlice decoratorExpressions, Node target, Node memberName, Node descriptor)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.decorateHelper);

                var argumentsArray = new List<Node>(4);
                argumentsArray.Add(f.NewArrayLiteralExpression(f.NewNodeList(decoratorExpressions), true));
                argumentsArray.Add(target);
                if (memberName != null)
                {
                    argumentsArray.Add(memberName);
                    if (descriptor != null)
                    {
                        argumentsArray.Add(descriptor);
                    }
                }

                return f.newHelperCall("__decorate", argumentsArray.ToArray());
            }

            public Node NewMetadataHelper(string metadataKey, Node metadataValue)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.metadataHelper);
                return f.newHelperCall("__metadata", f.NewStringLiteral(metadataKey, TokenFlags.None), metadataValue);
            }

            public Node NewParamHelper(Node expression, int parameterOffset, TextRange location)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.paramHelper);
                var helper = f.newHelperCall("__param", f.NewNumericLiteral(parameterOffset.ToString(CultureInfo.InvariantCulture), TokenFlags.None), expression);
                helper.Loc = location;
                return helper;
            }

            // ESNext Helpers

            public Node NewAddDisposableResourceHelper(Node envBinding, Node value, bool async)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.addDisposableResourceHelper);
                return f.newHelperCall("__addDisposableResource", envBinding, value, f.NewKeywordExpression(async ? Kind.TrueKeyword : Kind.FalseKeyword));
            }

            public Node NewDisposeResourcesHelper(Node envBinding)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.disposeResourcesHelper);
                return f.newHelperCall("__disposeResources", envBinding);
            }

            // Class Fields Helpers

            public Node NewClassPrivateFieldGetHelper(Node receiver, Node state, PrivateIdentifierKind kind, Node fn)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.classPrivateFieldGetHelper);
                Node[] args;
                if (fn == null)
                {
                    args = [receiver, state, f.NewStringLiteral(kind.String(), TokenFlags.None)];
                }
                else
                {
                    args = [receiver, state, f.NewStringLiteral(kind.String(), TokenFlags.None), fn];
                }
                return f.newHelperCall("__classPrivateFieldGet", args);
            }

            public Node NewClassPrivateFieldSetHelper(Node receiver, Node state, Node value, PrivateIdentifierKind kind, Node fn)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.classPrivateFieldSetHelper);
                Node[] args;
                if (fn == null)
                {
                    args = [receiver, state, value, f.NewStringLiteral(kind.String(), TokenFlags.None)];
                }
                else
                {
                    args = [receiver, state, value, f.NewStringLiteral(kind.String(), TokenFlags.None), fn];
                }
                return f.newHelperCall("__classPrivateFieldSet", args);
            }

            public Node NewClassPrivateFieldInHelper(Node state, Node receiver)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.classPrivateFieldInHelper);
                return f.newHelperCall("__classPrivateFieldIn", state, receiver);
            }

            /// <summary>Creates `Object.defineProperty(target, name, descriptor)`.</summary>
            public Node NewObjectDefinePropertyCall(Node target, Node name, Node descriptor) =>
                f.NewCallExpression(
                    f.NewPropertyAccessExpression(f.NewIdentifier("Object"), null, f.NewIdentifier("defineProperty"), NodeFlags.None),
                    null, /*questionDotToken*/
                    null, /*typeArguments*/
                    f.NewNodeList([target, name, descriptor]),
                    NodeFlags.None);

            /// <summary>Creates `Reflect.get(target, propertyKey, receiver)`.</summary>
            public Node NewReflectGetCall(Node target, Node propertyKey, Node receiver) =>
                f.NewCallExpression(
                    f.NewPropertyAccessExpression(f.NewIdentifier("Reflect"), null, f.NewIdentifier("get"), NodeFlags.None),
                    null, /*questionDotToken*/
                    null, /*typeArguments*/
                    f.NewNodeList([target, propertyKey, receiver]),
                    NodeFlags.None);

            /// <summary>Creates `Reflect.set(target, propertyKey, value, receiver)`.</summary>
            public Node NewReflectSetCall(Node target, Node propertyKey, Node value, Node receiver) =>
                f.NewCallExpression(
                    f.NewPropertyAccessExpression(f.NewIdentifier("Reflect"), null, f.NewIdentifier("set"), NodeFlags.None),
                    null, /*questionDotToken*/
                    null, /*typeArguments*/
                    f.NewNodeList([target, propertyKey, value, receiver]),
                    NodeFlags.None);

            /// <summary>Creates `target.bind(thisArg, ...args)`.</summary>
            public Node NewFunctionBindCall(Node target, Node thisArg, NodeSlice argumentsList)
            {
                Node[] args = [thisArg, .. (argumentsList)];
                return f.NewMethodCall(target, f.NewIdentifier("bind"), args);
            }

            /// <summary>Creates `(() => { ...statements })()` — an immediately invoked arrow function.</summary>
            public Node NewImmediatelyInvokedArrowFunction(NodeSlice statements)
            {
                var arrow = f.NewArrowFunction(
                    null, /*modifiers*/
                    null, /*typeParameters*/
                    f.NewNodeList([]), /*parameters*/
                    null, /*returnType*/
                    null, /*fullSignature*/
                    f.NewToken(Kind.EqualsGreaterThanToken), /*equalsGreaterThanToken*/
                    f.NewBlock(f.NewNodeList(statements), true));
                return f.NewCallExpression(
                    f.NewParenthesizedExpression(arrow),
                    null, /*questionDotToken*/
                    null, /*typeArguments*/
                    f.NewNodeList([]),
                    NodeFlags.None);
            }

            /// <summary>Creates `export default &lt;expression&gt;;`.</summary>
            public Node NewExportDefault(Node expression) => f.NewExportAssignment(null, false, null, expression);

            /// <summary>Creates `export { &lt;name&gt; };`.</summary>
            public Node NewExternalModuleExport(Node name)
            {
                var specifier = f.NewExportSpecifier(false, null, name);
                var namedExports = f.NewNamedExports(f.NewNodeList([specifier]));
                return f.NewExportDeclaration(null, false, namedExports, null, null);
            }

            // ES2018 Helpers
            /// <summary>Chains a sequence of expressions using the __assign helper or Object.assign if available in the target.</summary>
            public Node NewAssignHelper(NodeSlice attributesSegments, ScriptTarget scriptTarget) =>
                f.NewCallExpression(f.NewPropertyAccessExpression(f.NewIdentifier("Object"), null, f.NewIdentifier("assign"), NodeFlags.None), null, null, f.NewNodeList(attributesSegments), NodeFlags.None);

            // ES2018 Destructuring Helpers

            public Node NewRestHelper(Node value, NodeSlice elements, NodeSlice computedTempVariables, TextRange location)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.restHelper);
                List<Node> propertyNames = null;
                var computedTempVariableOffset = 0;
                for (var i = 0; i < elements.Length; i++)
                {
                    var element = elements[i];
                    if (i == elements.Length - 1)
                    {
                        break;
                    }
                    var propertyName = AstUtil.TryGetPropertyNameOfBindingOrAssignmentElement(element);
                    if (propertyName != null)
                    {
                        propertyNames ??= [];
                        if (AstUtil.IsComputedPropertyName(propertyName))
                        {
                            Debug.Assert(computedTempVariables != null, "Encountered computed property name but 'computedTempVariables' argument was not provided.");
                            var temp = computedTempVariables[computedTempVariableOffset];
                            computedTempVariableOffset++;
                            // typeof _tmp === "symbol" ? _tmp : _tmp + ""
                            propertyNames.Add(f.NewConditionalExpression(
                                f.NewTypeCheck(temp, "symbol"),
                                f.NewToken(Kind.QuestionToken),
                                temp,
                                f.NewToken(Kind.ColonToken),
                                f.NewBinaryExpression(null, temp, null, f.NewToken(Kind.PlusToken), f.NewStringLiteral("", TokenFlags.None))));
                        }
                        else
                        {
                            propertyNames.Add(f.NewStringLiteralFromNode(propertyName));
                        }
                    }
                }
                var propNames = f.NewArrayLiteralExpression(f.NewNodeList(propertyNames?.ToArray()), false);
                propNames.Loc = location;
                return f.newHelperCall("__rest", value, propNames);
            }

            // ES2018 Helpers

            /// <summary>Allocates a new Call expression to the `__await` helper.</summary>
            public Node NewAwaitHelper(Node expression)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.awaitHelper);
                return f.newHelperCall("__await", expression);
            }

            /// <summary>Allocates a new Call expression to the `__asyncGenerator` helper.</summary>
            public Node NewAsyncGeneratorHelper(Node generatorFunc, bool hasLexicalThis)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.awaitHelper);
                f.emitContext.RequestEmitHelper(PrinterUtil.asyncGeneratorHelper);

                // Mark this node as originally an async function body
                f.emitContext.AddEmitFlags(generatorFunc, EFAsyncFunctionBody | EFReuseTempVariableScope);

                Node thisArg;
                if (hasLexicalThis)
                {
                    thisArg = f.NewKeywordExpression(Kind.ThisKeyword);
                }
                else
                {
                    thisArg = f.NewVoidZeroExpression();
                }

                return f.newHelperCall("__asyncGenerator", thisArg, f.NewIdentifier("arguments"), generatorFunc);
            }

            /// <summary>Allocates a new Call expression to the `__asyncDelegator` helper.</summary>
            public Node NewAsyncDelegatorHelper(Node expression)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.awaitHelper);
                f.emitContext.RequestEmitHelper(PrinterUtil.asyncDelegatorHelper);
                return f.newHelperCall("__asyncDelegator", expression);
            }

            /// <summary>Allocates a new Call expression to the `__asyncValues` helper.</summary>
            public Node NewAsyncValuesHelper(Node expression)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.asyncValuesHelper);
                return f.newHelperCall("__asyncValues", expression);
            }

            // !!! ES2017 Helpers

            /// <summary>Allocates a new Call expression to the `__awaiter` helper.</summary>
            public Node NewAwaiterHelper(bool hasLexicalThis, Node argumentsExpression, NodeList parameters, Node body)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.awaiterHelper);

                NodeList @params;
                if (parameters != null)
                {
                    @params = parameters;
                }
                else
                {
                    @params = f.NewNodeList([]);
                }

                var generatorFunc = f.NewFunctionExpression(
                    null, /*modifiers*/
                    f.NewToken(Kind.AsteriskToken),
                    null, /*name*/
                    null, /*typeParameters*/
                    @params,
                    null, /*returnType*/
                    null, /*fullSignature*/
                    body);

                // Mark this node as originally an async function body
                f.emitContext.AddEmitFlags(generatorFunc, EFAsyncFunctionBody | EFReuseTempVariableScope);

                Node thisArg;
                if (hasLexicalThis)
                {
                    thisArg = f.NewKeywordExpression(Kind.ThisKeyword);
                }
                else
                {
                    thisArg = f.NewVoidZeroExpression();
                }

                Node argsArg;
                if (argumentsExpression != null)
                {
                    argsArg = argumentsExpression;
                }
                else
                {
                    argsArg = f.NewVoidZeroExpression();
                }

                return f.newHelperCall("__awaiter", thisArg, argsArg, f.NewVoidZeroExpression(), generatorFunc);
            }

            // ES Decorator Helpers

            public Node NewESDecorateClassContextObject(Node nameExpr, Node metadata)
            {
                Node[] props =
                [
                    f.NewPropertyAssignment(null, f.NewIdentifier("kind"), null, null, f.NewStringLiteral("class", 0)),
                    f.NewPropertyAssignment(null, f.NewIdentifier("name"), null, null, nameExpr),
                    f.NewPropertyAssignment(null, f.NewIdentifier("metadata"), null, null, metadata),
                ];
                return f.NewObjectLiteralExpression(f.NewNodeList(props), false);
            }

            public Node NewESDecorateClassElementAccessGetMethod(bool nameComputed, Node nameExpr)
            {
                Node accessor;
                if (nameComputed)
                {
                    accessor = f.NewElementAccessExpression(f.NewIdentifier("obj"), null, nameExpr, NodeFlags.None);
                }
                else
                {
                    accessor = f.NewPropertyAccessExpression(f.NewIdentifier("obj"), null, nameExpr, NodeFlags.None);
                }

                var objParam = f.NewParameterDeclaration(null, null, f.NewIdentifier("obj"), null, null, null);

                var arrow = f.NewArrowFunction(
                    null, null,
                    f.NewNodeList([objParam]),
                    null, null,
                    f.NewToken(Kind.EqualsGreaterThanToken),
                    accessor);

                return f.NewPropertyAssignment(null, f.NewIdentifier("get"), null, null, arrow);
            }

            public Node NewESDecorateClassElementAccessSetMethod(bool nameComputed, Node nameExpr)
            {
                Node accessor;
                if (nameComputed)
                {
                    accessor = f.NewElementAccessExpression(f.NewIdentifier("obj"), null, nameExpr, NodeFlags.None);
                }
                else
                {
                    accessor = f.NewPropertyAccessExpression(f.NewIdentifier("obj"), null, nameExpr, NodeFlags.None);
                }

                var assignment = f.NewAssignmentExpression(accessor, f.NewIdentifier("value"));
                var stmt = f.NewExpressionStatement(assignment);
                var body = f.NewBlock(f.NewNodeList([stmt]), false);

                var objParam = f.NewParameterDeclaration(null, null, f.NewIdentifier("obj"), null, null, null);
                var valueParam = f.NewParameterDeclaration(null, null, f.NewIdentifier("value"), null, null, null);

                var arrow = f.NewArrowFunction(
                    null, null,
                    f.NewNodeList([objParam, valueParam]),
                    null, null,
                    f.NewToken(Kind.EqualsGreaterThanToken),
                    body);

                return f.NewPropertyAssignment(null, f.NewIdentifier("set"), null, null, arrow);
            }

            public Node NewESDecorateClassElementAccessHasMethod(bool nameComputed, Node nameExpr)
            {
                // The property name for the "in" expression
                Node propertyName;
                if (!nameComputed && nameExpr != null && AstUtil.IsIdentifier(nameExpr))
                {
                    propertyName = f.NewStringLiteralFromNode(nameExpr);
                }
                else
                {
                    propertyName = nameExpr;
                }

                var objParam = f.NewParameterDeclaration(null, null, f.NewIdentifier("obj"), null, null, null);
                var inExpr = f.NewBinaryExpression(null, propertyName, null, f.NewToken(Kind.InKeyword), f.NewIdentifier("obj"));

                var arrow = f.NewArrowFunction(
                    null, null,
                    f.NewNodeList([objParam]),
                    null, null,
                    f.NewToken(Kind.EqualsGreaterThanToken),
                    inExpr);

                return f.NewPropertyAssignment(null, f.NewIdentifier("has"), null, null, arrow);
            }

            /// <summary>
            /// Creates the "access" object for a class element decorator context.
            ///
            /// 15.7.3 CreateDecoratorAccessObject (kind, name)
            ///
            ///  2. If _kind_ is ~field~, ~method~, ~accessor~, or ~getter~, then
            ///     a. Let _getAccess_ be a new Abstract Closure with parameters (_object_) that captures _kind_ and _name_ ...
            ///     b. Perform ! CreateDataPropertyOrThrow(_access_, "get", _getAccess_).
            ///  3. If _kind_ is ~field~, ~accessor~, or ~setter~, then
            ///     a. Let _setAccess_ be a new Abstract Closure with parameters (_object_, _value_) that captures _kind_ and _name_ ...
            ///     b. Perform ! CreateDataPropertyOrThrow(_access_, "set", _setAccess_).
            /// </summary>
            public Node NewESDecorateClassElementAccessObject(bool nameComputed, Node nameExpr, bool hasGet, bool hasSet)
            {
                var accessProps = new List<Node>(3);

                // "has" method: obj => name in obj
                accessProps.Add(f.NewESDecorateClassElementAccessHasMethod(nameComputed, nameExpr));

                // "get" method: obj => obj.name or obj => obj[name]
                if (hasGet)
                {
                    accessProps.Add(f.NewESDecorateClassElementAccessGetMethod(nameComputed, nameExpr));
                }

                // "set" method: (obj, value) => { obj.name = value; } or (obj, value) => { obj[name] = value; }
                if (hasSet)
                {
                    accessProps.Add(f.NewESDecorateClassElementAccessSetMethod(nameComputed, nameExpr));
                }

                return f.NewObjectLiteralExpression(f.NewNodeList(accessProps.ToArray()), false);
            }

            public Node NewESDecorateClassElementContextObject(
                string kind,
                bool nameComputed,
                Node nameExpr,
                bool isStatic,
                bool isPrivate,
                bool hasGet,
                bool hasSet,
                Node metadata)
            {
                // Build the name value for the context's "name" property
                Node nameValue;
                if (!nameComputed && nameExpr != null && (AstUtil.IsPrivateIdentifier(nameExpr) || AstUtil.IsIdentifier(nameExpr)))
                {
                    nameValue = f.NewStringLiteralFromNode(nameExpr);
                }
                else
                {
                    nameValue = nameExpr;
                }

                // Build the access object with has/get/set arrow functions
                var accessObj = f.NewESDecorateClassElementAccessObject(nameComputed, nameExpr, hasGet, hasSet);

                Node staticExpr;
                if (isStatic)
                {
                    staticExpr = f.NewTrueExpression();
                }
                else
                {
                    staticExpr = f.NewFalseExpression();
                }

                Node privateExpr;
                if (isPrivate)
                {
                    privateExpr = f.NewTrueExpression();
                }
                else
                {
                    privateExpr = f.NewFalseExpression();
                }

                Node[] props =
                [
                    f.NewPropertyAssignment(null, f.NewIdentifier("kind"), null, null, f.NewStringLiteral(kind, 0)),
                    f.NewPropertyAssignment(null, f.NewIdentifier("name"), null, null, nameValue),
                    f.NewPropertyAssignment(null, f.NewIdentifier("static"), null, null, staticExpr),
                    f.NewPropertyAssignment(null, f.NewIdentifier("private"), null, null, privateExpr),
                    f.NewPropertyAssignment(null, f.NewIdentifier("access"), null, null, accessObj),
                    f.NewPropertyAssignment(null, f.NewIdentifier("metadata"), null, null, metadata),
                ];
                return f.NewObjectLiteralExpression(f.NewNodeList(props), false);
            }

            public Node NewESDecorateHelper(Node ctor, Node descriptorIn, Node decorators, Node contextIn, Node initializers, Node extraInitializers)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.esDecorateHelper);
                return f.newHelperCall("__esDecorate", ctor, descriptorIn, decorators, contextIn, initializers, extraInitializers);
            }

            public Node NewRunInitializersHelper(Node thisArg, Node initializers, Node value)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.runInitializersHelper);
                Node[] arguments;
                if (value != null)
                {
                    arguments = [thisArg, initializers, value];
                }
                else
                {
                    arguments = [thisArg, initializers];
                }
                return f.newHelperCall("__runInitializers", arguments);
            }

            // ES2015 Helpers

            public Node NewTemplateObjectHelper(Node cookedArray, Node rawArray)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.makeTemplateObjectHelper);
                return f.newHelperCall("__makeTemplateObject", cookedArray, rawArray);
            }

            public Node NewPropKeyHelper(Node expr)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.propKeyHelper);
                return f.newHelperCall("__propKey", expr);
            }

            public Node NewSetFunctionNameHelper(Node fn, Node name, string prefix)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.setFunctionNameHelper);
                Node[] arguments;
                if (!string.IsNullOrEmpty(prefix))
                {
                    arguments = [fn, name, f.NewStringLiteral(prefix, TokenFlags.None)];
                }
                else
                {
                    arguments = [fn, name];
                }
                return f.newHelperCall("__setFunctionName", arguments);
            }

            // ES Module Helpers

            /// <summary>Allocates a new Call expression to the `__importDefault` helper.</summary>
            public Node NewImportDefaultHelper(Node expression)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.importDefaultHelper);
                return f.newHelperCall("__importDefault", expression);
            }

            /// <summary>Allocates a new Call expression to the `__importStar` helper.</summary>
            public Node NewImportStarHelper(Node expression)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.importStarHelper);
                return f.newHelperCall("__importStar", expression);
            }

            /// <summary>Allocates a new Call expression to the `__exportStar` helper.</summary>
            public Node NewExportStarHelper(Node moduleExpression, Node exportsExpression)
            {
                f.emitContext.RequestEmitHelper(PrinterUtil.exportStarHelper);
                return f.newHelperCall("__exportStar", moduleExpression, exportsExpression);
            }

            public Node NewAssignmentTargetWrapper(Node paramName, Node expression)
            {
                var setAccessor = f.NewSetAccessorDeclaration(
                    null, /*modifiers*/
                    f.NewIdentifier("value"),
                    null, /*typeParameters*/
                    f.NewNodeList([f.NewParameterDeclaration(null, null, paramName, null, null, null)]),
                    null, /*returnType*/
                    null, /*fullSignature*/
                    f.NewBlock(f.NewNodeList([f.NewExpressionStatement(expression)]), false));
                var objLiteral = f.NewObjectLiteralExpression(f.NewNodeList([setAccessor]), false);
                // Explicit parens required because of v8 regression (https://bugs.chromium.org/p/v8/issues/detail?id=9560)
                return f.NewPropertyAccessExpression(
                    f.NewParenthesizedExpression(objLiteral),
                    null, /*questionDotToken*/
                    f.NewIdentifier("value"),
                    NodeFlags.None);
            }

            /// <summary>Allocates a new Call expression to the `__rewriteRelativeImportExtension` helper.</summary>
            public Node NewRewriteRelativeImportExtensionsHelper(Node firstArgument, bool preserveJsx, ExtensionRewrite[] extraExtensions, CaseSensitivity caseSensitivity)
            {
                if (!TsPathUtil.HasRuntimeExtensionRewrites(extraExtensions))
                {
                    f.emitContext.RequestEmitHelper(PrinterUtil.rewriteRelativeImportExtensionsHelper);
                    Node[] simpleArguments;
                    if (preserveJsx)
                    {
                        simpleArguments = [firstArgument, f.NewToken(Kind.TrueKeyword)];
                    }
                    else
                    {
                        simpleArguments = [firstArgument];
                    }
                    return f.newHelperCall("__rewriteRelativeImportExtension", simpleArguments);
                }
                f.emitContext.RequestEmitHelper(PrinterUtil.rewriteRelativeImportExtensionsHelper);
                var arguments = new List<Node>(4) { firstArgument };
                arguments.Add(f.NewToken(preserveJsx ? Kind.TrueKeyword : Kind.FalseKeyword));
                var properties = new List<Node>(extraExtensions.Length);
                foreach (var extension in extraExtensions)
                {
                    if (!extension.Runtime)
                    {
                        continue;
                    }
                    properties.Add(f.NewPropertyAssignment(
                        null,
                        f.NewStringLiteral(extension.Source, TokenFlags.None),
                        null,
                        null,
                        f.NewStringLiteral(extension.Target, TokenFlags.None)));
                }
                arguments.Add(f.NewObjectLiteralExpression(f.NewNodeList(properties.ToArray()), false));
                if (caseSensitivity.IsCaseInsensitive())
                {
                    arguments.Add(f.NewToken(Kind.TrueKeyword));
                }
                return f.newHelperCall("__rewriteRelativeImportExtension", arguments.ToArray());
            }
        }
    }
}
