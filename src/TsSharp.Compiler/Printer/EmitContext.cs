// Ported from TypeScript v7.1.2: tsc/internal/printer/emitcontext.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Printing;

/// <summary>
/// Stores side-table information used during transformation that can be read by the printer to customize emit.
/// NOTE: EmitContext is not guaranteed to be thread-safe.
/// </summary>
public sealed class EmitContext
{
    public NodeFactory Factory; // Required. The NodeFactory to use to create new nodes
    // PERF, DIVERGENCE: Go has a map for each of these, and the printer looks up every node in all of them. Few nodes have an entry,
    // and the tables mark those (NodeMark), so that most lookups only read the node. A new map of Go belongs here as a NodeTable.
    internal NodeTable<AutoGenerateInfo> autoGenerate = new(NodeMark.HasEmitData);
    internal NodeTable<Node> textSource = new(NodeMark.HasEmitData);
    internal NodeTable<Node> original = new(NodeMark.HasOriginal);
    internal NodeTable<emitNode> emitNodes = new(NodeMark.HasEmitData);
    internal NodeTable<NodeList> display = new(NodeMark.HasEmitData);
    internal NodeTable<Node> assignedName = new(NodeMark.HasEmitData);
    internal NodeTable<Node> classThis = new(NodeMark.HasEmitData);
    internal readonly TsSharp.Core.Stack<varScope> varScopeStack = new();
    internal readonly TsSharp.Core.Stack<varScope> letScopeStack = new();
    internal readonly OrderedSet<EmitHelper> emitHelpers = new();

    /// <summary>C#-only: forgets everything about the nodes, once their file is written. The tables are used again for the next file.</summary>
    internal void Release()
    {
        autoGenerate.Release();
        textSource.Release();
        original.Release();
        emitNodes.Release();
        display.Release();
        assignedName.Release();
        classThis.Release();
    }

    internal void onCreate(Node node)
    {
        node.Flags |= NodeFlags.Synthesized;
    }

    internal void onUpdate(Node updated, Node original)
    {
        SetOriginal(updated, original);
    }

    internal void onClone(Node updated, Node original)
    {
        SetOriginal(updated, original);
        if (AstUtil.IsIdentifier(updated) || AstUtil.IsPrivateIdentifier(updated))
        {
            var autoGenerateInfo = autoGenerate[original];
            if (autoGenerateInfo != null)
            {
                var autoGenerateCopy = autoGenerateInfo.Copy();
                autoGenerate[updated] = autoGenerateCopy;
            }
        }
    }

    /// <summary>Creates a new NodeVisitor attached to this EmitContext.</summary>
    public NodeVisitor NewNodeVisitor(Func<Node, Node> visit)
    {
        return AstUtil.NewNodeVisitor(visit, Factory.AsNodeFactory(), new NodeVisitorHooks
        {
            VisitParameters = VisitParameters,
            VisitFunctionBody = VisitFunctionBody,
            VisitIterationBody = VisitIterationBody,
            VisitTopLevelStatements = VisitVariableEnvironment,
            VisitEmbeddedStatement = VisitEmbeddedStatement,
        });
    }

    //
    // Environment tracking
    //

    /// <summary>
    /// Starts a new VariableEnvironment used to track hoisted `var` statements and function declarations.
    /// NOTE: This is the equivalent of `transformContext.startLexicalEnvironment` in Strada.
    /// </summary>
    public void StartVariableEnvironment()
    {
        varScopeStack.Push(new varScope());
        StartLexicalEnvironment();
    }

    /// <summary>
    /// Ends the current VariableEnvironment, returning a list of statements that should be emitted at the start of the current scope.
    /// NOTE: This is the equivalent of `transformContext.endLexicalEnvironment` in Strada.
    /// </summary>
    public Node[] EndVariableEnvironment()
    {
        var scope = varScopeStack.Pop();
        var statements = new List<Node>();
        if (scope.functions.Count > 0)
        {
            statements.AddRange(scope.functions);
        }
        if (scope.variables.Count > 0)
        {
            var varDeclList = Factory.NewVariableDeclarationList(Factory.NewNodeList(scope.variables.ToArray()), NodeFlags.None);
            var varStatement = Factory.NewVariableStatement(null /*modifiers*/, varDeclList);
            SetEmitFlags(varStatement, EFCustomPrologue);
            statements.Add(varStatement);
        }
        if (scope.initializationStatements.Count > 0)
        {
            statements.AddRange(scope.initializationStatements);
        }
        var lexical = EndLexicalEnvironment();
        if (lexical != null)
        {
            statements.AddRange(lexical);
        }
        // Go returns a nil slice when nothing was collected.
        return statements.Count == 0 ? null : statements.ToArray();
    }

    /// <summary>Invokes EndVariableEnvironment() and merges the results into `statements`.</summary>
    public NodeList EndAndMergeVariableEnvironmentList(NodeList statements)
    {
        Node[] nodes = null;
        if (statements != null)
        {
            nodes = statements.Nodes;
        }

        var (result, changed) = endAndMergeVariableEnvironment(nodes);
        if (changed)
        {
            var list = Factory.NewNodeList(result);
            list.Loc = statements.Loc;
            return list;
        }

        return statements;
    }

    /// <summary>Invokes EndVariableEnvironment() and merges the results into `statements`.</summary>
    public Node[] EndAndMergeVariableEnvironment(Node[] statements)
    {
        var (result, _) = endAndMergeVariableEnvironment(statements);
        return result;
    }

    internal (Node[], bool) endAndMergeVariableEnvironment(Node[] statements)
    {
        return mergeEnvironment(statements, EndVariableEnvironment());
    }

    /// <summary>
    /// Adds a `var` declaration to the current VariableEnvironment.
    /// NOTE: This is the equivalent of `transformContext.hoistVariableDeclaration` in Strada.
    /// </summary>
    public void AddVariableDeclaration(Node name)
    {
        var varDecl = Factory.NewVariableDeclaration(name, null /*exclamationToken*/, null /*typeNode*/, null /*initializer*/);
        SetEmitFlags(varDecl, EFNoNestedSourceMaps);
        var scope = varScopeStack.Peek();
        scope.variables.Add(varDecl);
        if ((scope.flags & environmentFlags.InParameters) != 0)
        {
            scope.flags |= environmentFlags.VariablesHoistedInParameters;
        }
    }

    /// <summary>
    /// Adds a hoisted function declaration to the current VariableEnvironment.
    /// NOTE: This is the equivalent of `transformContext.hoistFunctionDeclaration` in Strada.
    /// </summary>
    public void AddHoistedFunctionDeclaration(Node node)
    {
        SetEmitFlags(node, EFCustomPrologue);
        var scope = varScopeStack.Peek();
        scope.functions.Add(node);
    }

    /// <summary>
    /// Starts a new LexicalEnvironment used to track block-scoped `let`, `const`, and `using` declarations.
    /// NOTE: This is the equivalent of `transformContext.startBlockScope` in Strada.
    /// NOTE: This is *not* the same as `startLexicalEnvironment` in Strada as that method is incorrectly named.
    /// </summary>
    public void StartLexicalEnvironment()
    {
        letScopeStack.Push(new varScope());
    }

    /// <summary>
    /// Ends the current EndLexicalEnvironment, returning a list of statements that should be emitted at the start of the current scope.
    /// NOTE: This is the equivalent of `transformContext.endLexicalEnvironment` in Strada.
    /// NOTE: This is *not* the same as `endLexicalEnvironment` in Strada as that method is incorrectly named.
    /// </summary>
    public Node[] EndLexicalEnvironment()
    {
        var scope = letScopeStack.Pop();
        if (scope.variables.Count > 0)
        {
            var varDeclList = Factory.NewVariableDeclarationList(Factory.NewNodeList(scope.variables.ToArray()), NodeFlags.Let);
            var varStatement = Factory.NewVariableStatement(null /*modifiers*/, varDeclList);
            SetEmitFlags(varStatement, EFCustomPrologue);
            return [varStatement];
        }
        return null;
    }

    /// <summary>Invokes EndLexicalEnvironment() and merges the results into `statements`.</summary>
    public NodeList EndAndMergeLexicalEnvironmentList(NodeList statements)
    {
        Node[] nodes = null;
        if (statements != null)
        {
            nodes = statements.Nodes;
        }

        var (result, changed) = endAndMergeLexicalEnvironment(nodes);
        if (changed)
        {
            var list = Factory.NewNodeList(result);
            list.Loc = statements.Loc;
            return list;
        }

        return statements;
    }

    /// <summary>Invokes EndLexicalEnvironment() and merges the results into `statements`.</summary>
    public Node[] EndAndMergeLexicalEnvironment(Node[] statements)
    {
        var (result, _) = endAndMergeLexicalEnvironment(statements);
        return result;
    }

    internal (Node[], bool) endAndMergeLexicalEnvironment(Node[] statements)
    {
        return mergeEnvironment(statements, EndLexicalEnvironment());
    }

    /// <summary>Adds a `let` declaration to the current LexicalEnvironment.</summary>
    public void AddLexicalDeclaration(Node name)
    {
        var varDecl = Factory.NewVariableDeclaration(name, null /*exclamationToken*/, null /*typeNode*/, null /*initializer*/);
        SetEmitFlags(varDecl, EFNoNestedSourceMaps);
        var scope = letScopeStack.Peek();
        scope.variables.Add(varDecl);
    }

    /// <summary>Merges declarations produced by EndVariableEnvironment() or EndLexicalEnvironment() into a statement list.</summary>
    public NodeList MergeEnvironmentList(NodeList statements, Node[] declarations)
    {
        var (result, changed) = mergeEnvironment(statements.Nodes, declarations);
        if (changed)
        {
            var list = Factory.NewNodeList(result);
            list.Loc = statements.Loc;
            return list;
        }
        return statements;
    }

    /// <summary>Merges declarations produced by EndVariableEnvironment() or EndLexicalEnvironment() into a slice of statements.</summary>
    public Node[] MergeEnvironment(Node[] statements, Node[] declarations)
    {
        var (result, _) = mergeEnvironment(statements, declarations);
        return result;
    }

    internal (Node[], bool) mergeEnvironment(Node[] statements, Node[] declarations)
    {
        if (declarations == null || declarations.Length == 0)
        {
            return (statements, false);
        }

        // When we merge new lexical statements into an existing statement list, we merge them in the following manner:
        //
        // Given:
        //
        // | Left                               | Right                               |
        // |------------------------------------|-------------------------------------|
        // | [standard prologues (left)]        | [standard prologues (right)]        |
        // | [hoisted functions (left)]         | [hoisted functions (right)]         |
        // | [hoisted variables (left)]         | [hoisted variables (right)]         |
        // | [lexical init statements (left)]   | [lexical init statements (right)]   |
        // | [other statements (left)]          |                                     |
        //
        // The resulting statement list will be:
        //
        // | Result                              |
        // |-------------------------------------|
        // | [standard prologues (right)]        |
        // | [standard prologues (left)]         |
        // | [hoisted functions (right)]         |
        // | [hoisted functions (left)]          |
        // | [hoisted variables (right)]         |
        // | [hoisted variables (left)]          |
        // | [lexical init statements (right)]   |
        // | [lexical init statements (left)]    |
        // | [other statements (left)]           |
        //
        // NOTE: It is expected that new lexical init statements must be evaluated before existing lexical init statements,
        // as the prior transformation may depend on the evaluation of the lexical init statements to be in the correct state.

        var changed = false;

        // find standard prologues on left in the following order: standard directives, hoisted functions, hoisted variables, other custom
        var leftStandardPrologueEnd = PrinterUtil.findSpanEnd(statements, AstUtil.IsPrologueDirective, 0);
        var leftHoistedFunctionsEnd = PrinterUtil.findSpanEndWithEmitContext(this, statements, static (c, n) => c.isHoistedFunction(n), leftStandardPrologueEnd);
        var leftHoistedVariablesEnd = PrinterUtil.findSpanEndWithEmitContext(this, statements, static (c, n) => c.isHoistedVariableStatement(n), leftHoistedFunctionsEnd);

        // find standard prologues on right in the following order: standard directives, hoisted functions, hoisted variables, other custom
        var rightStandardPrologueEnd = PrinterUtil.findSpanEnd(declarations, AstUtil.IsPrologueDirective, 0);
        var rightHoistedFunctionsEnd = PrinterUtil.findSpanEndWithEmitContext(this, declarations, static (c, n) => c.isHoistedFunction(n), rightStandardPrologueEnd);
        var rightHoistedVariablesEnd = PrinterUtil.findSpanEndWithEmitContext(this, declarations, static (c, n) => c.isHoistedVariableStatement(n), rightHoistedFunctionsEnd);
        var rightCustomPrologueEnd = PrinterUtil.findSpanEndWithEmitContext(this, declarations, static (c, n) => c.isCustomPrologue(n), rightHoistedVariablesEnd);
        if (rightCustomPrologueEnd != declarations.Length)
        {
            throw new InvalidOperationException("Expected declarations to be valid standard or custom prologues");
        }

        var left = statements;

        // splice other custom prologues from right into left
        if (rightCustomPrologueEnd > rightHoistedVariablesEnd)
        {
            left = CoreUtil.Splice(left, leftHoistedVariablesEnd, 0, declarations.AsSpan(rightHoistedVariablesEnd, rightCustomPrologueEnd - rightHoistedVariablesEnd));
            changed = true;
        }

        // splice hoisted variables from right into left
        if (rightHoistedVariablesEnd > rightHoistedFunctionsEnd)
        {
            left = CoreUtil.Splice(left, leftHoistedFunctionsEnd, 0, declarations.AsSpan(rightHoistedFunctionsEnd, rightHoistedVariablesEnd - rightHoistedFunctionsEnd));
            changed = true;
        }

        // splice hoisted functions from right into left
        if (rightHoistedFunctionsEnd > rightStandardPrologueEnd)
        {
            left = CoreUtil.Splice(left, leftStandardPrologueEnd, 0, declarations.AsSpan(rightStandardPrologueEnd, rightHoistedFunctionsEnd - rightStandardPrologueEnd));
            changed = true;
        }

        // splice standard prologues from right into left (that are not already in left)
        if (rightStandardPrologueEnd > 0)
        {
            if (leftStandardPrologueEnd == 0)
            {
                left = CoreUtil.Splice(left, 0, 0, declarations.AsSpan(0, rightStandardPrologueEnd));
                changed = true;
            }
            else
            {
                var leftPrologues = new HashSet<string>();
                for (var i = 0; i < leftStandardPrologueEnd; i++)
                {
                    var leftPrologue = statements[i];
                    leftPrologues.Add(leftPrologue.Expression().Text());
                }
                for (var i = rightStandardPrologueEnd - 1; i >= 0; i--)
                {
                    var rightPrologue = declarations[i];
                    if (!leftPrologues.Contains(rightPrologue.Expression().Text()))
                    {
                        left = CoreUtil.Concatenate([rightPrologue], left);
                        changed = true;
                    }
                }
            }
        }

        return (left, changed);
    }

    internal bool isCustomPrologue(Node node)
    {
        return (EmitFlags(node) & EFCustomPrologue) != 0;
    }

    internal bool isHoistedFunction(Node node)
    {
        return isCustomPrologue(node) && AstUtil.IsFunctionDeclaration(node);
    }

    internal static bool isHoistedVariable(Node node)
    {
        return AstUtil.IsIdentifier(node.Name()) && node.Initializer() == null;
    }

    internal bool isHoistedVariableStatement(Node node)
    {
        if (!isCustomPrologue(node) || !AstUtil.IsVariableStatement(node))
        {
            return false;
        }
        foreach (var decl in node.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
        {
            if (!isHoistedVariable(decl))
            {
                return false;
            }
        }
        return true;
    }

    //
    // Name Generation
    //

    /// <summary>Gets whether a given name has an associated AutoGenerateInfo entry.</summary>
    public bool HasAutoGenerateInfo(Node node)
    {
        if (node != null)
        {
            return autoGenerate[node] != null;
        }
        return false;
    }

    /// <summary>Gets the associated AutoGenerateInfo entry for a given name.</summary>
    public AutoGenerateInfo GetAutoGenerateInfo(Node name)
    {
        if (name == null)
        {
            return null;
        }
        return getAutoGenerate(name);
    }

    internal AutoGenerateInfo getAutoGenerate(Node name) =>
        autoGenerate[name];

    /// <summary>Walks the associated AutoGenerateInfo entries of a name to find the root Node from which the name should be generated.</summary>
    public Node GetNodeForGeneratedName(Node name)
    {
        var autoGenerateInfo = getAutoGenerate(name);
        if (autoGenerateInfo != null && autoGenerateInfo.Flags.IsNode())
        {
            return getNodeForGeneratedNameWorker(autoGenerateInfo.Node, autoGenerateInfo.Id);
        }
        return name;
    }

    internal Node getNodeForGeneratedNameWorker(Node node, uint autoGenerateId)
    {
        var original = Original(node);
        while (original != null)
        {
            node = original;
            if (AstUtil.IsMemberName(node))
            {
                // if "node" is a different generated name (having a different "autoGenerateId"), use it and stop traversing.
                var autoGenerateInfo = getAutoGenerate(node);
                if (autoGenerateInfo == null || autoGenerateInfo.Flags.IsNode() && autoGenerateInfo.Id != autoGenerateId)
                {
                    break;
                }
                if (autoGenerateInfo.Flags.IsNode())
                {
                    original = autoGenerateInfo.Node;
                    continue;
                }
            }
            original = Original(node);
        }
        return node;
    }

    //
    // Original Node Tracking
    //

    /// <summary>
    /// Sets the original node for a given node.
    /// NOTE: This is the equivalent to `setOriginalNode` in Strada.
    /// </summary>
    public void SetOriginal(Node node, Node original)
    {
        SetOriginalEx(node, original, false);
    }

    public void UnsetOriginal(Node node)
    {
        if (original[node] != null)
        {
            original[node] = null;
        }
    }

    public void SetOriginalEx(Node node, Node original, bool allowOverwrite)
    {
        if (original == null)
        {
            throw new InvalidOperationException("Original cannot be nil.");
        }

        var existing = this.original[node];
        if (existing == null)
        {
            this.original[node] = original;
            var originalEmitNode = emitNodes[original];
            if (originalEmitNode != null)
            {
                getEmitNode(node).copyFrom(originalEmitNode);
            }
            var typeArguments = display[original];
            if (typeArguments != null)
            {
                display[node] = typeArguments;
            }
        }
        else if (!allowOverwrite && existing != original)
        {
            throw new InvalidOperationException("Original node already set.");
        }
        else if (allowOverwrite)
        {
            this.original[node] = original;
        }
    }

    /// <summary>
    /// Gets the original node for a given node.
    /// NOTE: This is the equivalent to reading `node.original` in Strada.
    /// </summary>
    public Node Original(Node node)
    {
        return original[node];
    }

    /// <summary>
    /// Gets the most original node associated with this node by walking Original pointers.
    /// NOTE: This method is analogous to `getOriginalNode` in the old compiler, but the name has changed to avoid accidental
    /// conflation with `SetOriginal`/`Original`
    /// </summary>
    public Node MostOriginal(Node node)
    {
        if (node != null)
        {
            var orig = Original(node);
            while (orig != null)
            {
                node = orig;
                orig = Original(node);
            }
        }
        return node;
    }

    /// <summary>
    /// Gets the original parse tree node for a given node.
    /// NOTE: This is the equivalent to `getParseTreeNode` in Strada.
    /// </summary>
    public Node ParseNode(Node node)
    {
        node = MostOriginal(node);
        if (node != null && AstUtil.IsParseTreeNode(node))
        {
            return node;
        }
        return null;
    }

    public bool IsFileLevelUniqueName(SourceFile sourceFile, string name, Func<string, bool> hasGlobalName)
    {
        if (hasGlobalName != null && hasGlobalName(name))
        {
            return false;
        }
        sourceFile = MostOriginal(sourceFile.AsNode()).AsSourceFile();
        return !sourceFile.HasIdentifier(name);
    }

    //
    // Emit-related Data
    //

    /// <summary>
    /// DisplayTypeArguments returns type arguments shown with node: after an
    /// identifier in an entity name or property access, as in C&lt;string&gt;.x, or in
    /// place of a signature's type parameters, as in &lt;string&gt;(value: string). They
    /// may include type parameter declarations, as in
    /// C&lt;out T extends string = "a"&gt;.prototype.
    /// </summary>
    public NodeList DisplayTypeArguments(Node node)
    {
        return display[node];
    }

    public void SetDisplayTypeArguments(Node node, NodeList typeArguments)
    {
        display[node] = typeArguments;
    }

    /// <summary>
    /// ClearDisplayTypeArguments removes all display type arguments, so they are
    /// not retained once their nodes have been printed.
    /// </summary>
    public void ClearDisplayTypeArguments()
    {
        display = new(NodeMark.HasEmitData);
    }

    /// <summary>Go: <c>c.emitNodes.Get(node)</c> (creates the entry on first use).</summary>
    internal emitNode getEmitNode(Node node)
    {
        var emitNode = emitNodes[node];
        if (emitNode == null)
        {
            emitNode = new emitNode();
            emitNodes[node] = emitNode;
        }
        return emitNode;
    }

    public EmitFlags EmitFlags(Node node)
    {
        if (node == null)
        {
            return EFNone; // Go: a map lookup with a nil key finds nothing.
        }
        var emitNode = emitNodes[node];
        if (emitNode != null)
        {
            return emitNode.emitFlags;
        }
        return EFNone;
    }

    public void SetEmitFlags(Node node, EmitFlags flags)
    {
        getEmitNode(node).emitFlags = flags;
    }

    public void AddEmitFlags(Node node, EmitFlags flags)
    {
        getEmitNode(node).emitFlags |= flags;
    }

    public SnippetElement? SnippetElement(Node node)
    {
        var emitNode = emitNodes[node];
        if (emitNode != null)
        {
            return emitNode.snippetElement;
        }
        return null;
    }

    public void SetSnippetElement(Node node, SnippetElement snippetElement)
    {
        getEmitNode(node).snippetElement = snippetElement;
    }

    /// <summary>Gets the range to use for a node when emitting comments.</summary>
    public TextRange CommentRange(Node node)
    {
        var emitNode = emitNodes[node];
        if (emitNode != null && (emitNode.flags & emitNodeFlags.hasCommentRange) != 0)
        {
            return emitNode.commentRange;
        }
        return node.Loc;
    }

    /// <summary>Sets the range to use for a node when emitting comments.</summary>
    public void SetCommentRange(Node node, TextRange loc)
    {
        var emitNode = getEmitNode(node);
        emitNode.commentRange = loc;
        emitNode.flags |= emitNodeFlags.hasCommentRange;
    }

    /// <summary>Sets the range to use for a node when emitting comments.</summary>
    public void AssignCommentRange(Node to, Node from)
    {
        SetCommentRange(to, CommentRange(from));
    }

    /// <summary>Gets the range to use for a node when emitting source maps.</summary>
    public TextRange SourceMapRange(Node node)
    {
        var emitNode = emitNodes[node];
        if (emitNode != null && (emitNode.flags & emitNodeFlags.hasSourceMapRange) != 0)
        {
            return emitNode.sourceMapRange;
        }
        return node.Loc;
    }

    /// <summary>Sets the range to use for a node when emitting source maps.</summary>
    public void SetSourceMapRange(Node node, TextRange loc)
    {
        var emitNode = getEmitNode(node);
        emitNode.sourceMapRange = loc;
        emitNode.flags |= emitNodeFlags.hasSourceMapRange;
    }

    /// <summary>Sets the range to use for a node when emitting source maps.</summary>
    public void AssignSourceMapRange(Node to, Node from)
    {
        SetSourceMapRange(to, SourceMapRange(from));
    }

    /// <summary>Sets the range to use for a node when emitting comments and source maps.</summary>
    public void AssignCommentAndSourceMapRanges(Node to, Node from)
    {
        var emitNode = getEmitNode(to);
        var commentRange = CommentRange(from);
        var sourceMapRange = SourceMapRange(from);
        emitNode.commentRange = commentRange;
        emitNode.sourceMapRange = sourceMapRange;
        emitNode.flags |= emitNodeFlags.hasCommentRange | emitNodeFlags.hasSourceMapRange;
    }

    /// <summary>Gets the range for a token of a node when emitting source maps.</summary>
    public (TextRange, bool) TokenSourceMapRange(Node node, Kind kind)
    {
        var emitNode = emitNodes[node];
        if (emitNode != null && emitNode.tokenSourceMapRanges != null)
        {
            if (emitNode.tokenSourceMapRanges.TryGetValue(kind, out var loc))
            {
                return (loc, true);
            }
        }
        return (default, false);
    }

    /// <summary>Sets the range for a token of a node when emitting source maps.</summary>
    public void SetTokenSourceMapRange(Node node, Kind kind, TextRange loc)
    {
        var emitNode = getEmitNode(node);
        emitNode.tokenSourceMapRanges ??= new Dictionary<Kind, TextRange>();
        emitNode.tokenSourceMapRanges[kind] = loc;
    }

    public Node AssignedName(Node node)
    {
        return assignedName[node];
    }

    public Node TextSource(Node node)
    {
        return textSource[node];
    }

    public void SetAssignedName(Node node, Node name)
    {
        assignedName[node] = name;
    }

    public Node ClassThis(Node node)
    {
        return classThis[node];
    }

    public void SetClassThis(Node node, Node classThisNode)
    {
        classThis[node] = classThisNode;
    }

    public void RequestEmitHelper(EmitHelper helper)
    {
        if (helper.Scoped)
        {
            throw new InvalidOperationException("Cannot request a scoped emit helper");
        }
        if (helper.Dependencies != null)
        {
            foreach (var h in helper.Dependencies)
            {
                RequestEmitHelper(h);
            }
        }
        emitHelpers.Add(helper);
    }

    public EmitHelper[] ReadEmitHelpers()
    {
        var helpers = emitHelpers.ValuesSpan.ToArray();
        emitHelpers.Clear();
        return helpers;
    }

    public void AddEmitHelper(Node node, params ReadOnlySpan<EmitHelper> helper)
    {
        var emitNode = getEmitNode(node);
        foreach (var h in helper)
        {
            emitNode.helpers = CoreUtil.AppendIfUnique(emitNode.helpers, h);
        }
    }

    public void MoveEmitHelpers(Node source, Node target, Func<EmitHelper, bool> predicate)
    {
        var sourceEmitNode = emitNodes[source];
        if (sourceEmitNode == null)
        {
            return;
        }
        var sourceEmitHelpers = sourceEmitNode.helpers;
        if (sourceEmitHelpers == null || sourceEmitHelpers.Count == 0)
        {
            return;
        }

        var targetEmitNode = getEmitNode(target);
        var helpersRemoved = 0;
        for (var i = 0; i < sourceEmitHelpers.Count; i++)
        {
            var helper = sourceEmitHelpers[i];
            if (predicate(helper))
            {
                helpersRemoved++;
                targetEmitNode.helpers = CoreUtil.AppendIfUnique(targetEmitNode.helpers, helper);
            }
            else if (helpersRemoved > 0)
            {
                sourceEmitHelpers[i - helpersRemoved] = helper;
            }
        }

        if (helpersRemoved > 0)
        {
            sourceEmitHelpers.RemoveRange(sourceEmitHelpers.Count - helpersRemoved, helpersRemoved);
        }
    }

    public List<EmitHelper> GetEmitHelpers(Node node)
    {
        var emitNode = emitNodes[node];
        if (emitNode != null)
        {
            return emitNode.helpers;
        }
        return null;
    }

    public Node GetExternalHelpersModuleName(SourceFile node)
    {
        var parseNode = ParseNode(node.AsNode());
        if (parseNode != null)
        {
            var emitNode = emitNodes[parseNode];
            if (emitNode != null)
            {
                return emitNode.externalHelpersModuleName;
            }
        }
        return null;
    }

    public void SetExternalHelpersModuleName(SourceFile node, Node name)
    {
        var parseNode = ParseNode(node.AsNode());
        if (parseNode == null)
        {
            throw new InvalidOperationException("Node must be a parse tree node or have an Original pointer to a parse tree node.");
        }

        var emitNode = getEmitNode(parseNode);
        emitNode.externalHelpersModuleName = name;
    }

    public bool HasRecordedExternalHelpers(SourceFile node)
    {
        var parseNode = ParseNode(node.AsNode());
        if (parseNode != null)
        {
            var emitNode = emitNodes[parseNode];
            return emitNode != null && (emitNode.externalHelpersModuleName != null || (emitNode.emitFlags & EFExternalHelpers) != 0);
        }
        return false;
    }

    public bool IsCallToHelper(Node firstSegment, string helperName)
    {
        return AstUtil.IsCallExpression(firstSegment) &&
            AstUtil.IsIdentifier(firstSegment.Expression()) &&
            (EmitFlags(firstSegment.Expression()) & EFHelperName) != 0 &&
            firstSegment.Expression().Text() == helperName;
    }

    //
    // Visitor Hooks
    //

    public NodeList VisitVariableEnvironment(NodeList nodes, NodeVisitor visitor)
    {
        StartVariableEnvironment();
        return EndAndMergeVariableEnvironmentList(visitor.VisitNodes(nodes));
    }

    public NodeList VisitParameters(NodeList nodes, NodeVisitor visitor)
    {
        StartVariableEnvironment();
        var scope = varScopeStack.Peek();
        var oldFlags = scope.flags;
        scope.flags |= environmentFlags.InParameters;
        nodes = visitor.VisitNodes(nodes);

        // As of ES2015, any runtime execution of that occurs in for a parameter (such as evaluating an
        // initializer or a binding pattern), occurs in its own lexical scope. As a result, any expression
        // that we might transform that introduces a temporary variable would fail as the temporary variable
        // exists in a different lexical scope. To address this, we move any binding patterns and initializers
        // in a parameter list to the body if we detect a variable being hoisted while visiting a parameter list
        // when the emit target is greater than ES2015. (Which is now all targets.)
        if ((scope.flags & environmentFlags.VariablesHoistedInParameters) != 0)
        {
            nodes = addDefaultValueAssignmentsIfNeeded(nodes);
        }
        scope.flags = oldFlags;
        // !!! c.suspendVariableEnvironment()
        return nodes;
    }

    internal NodeList addDefaultValueAssignmentsIfNeeded(NodeList nodeList)
    {
        if (nodeList == null)
        {
            return nodeList;
        }
        Node[] result = null;
        var nodes = nodeList.Nodes;
        for (var i = 0; i < nodes.Length; i++)
        {
            var parameter = nodes[i];
            var updated = addDefaultValueAssignmentIfNeeded(parameter.AsParameterDeclaration());
            if (updated != parameter)
            {
                result ??= (Node[])nodes.Clone();
                result[i] = updated;
            }
        }
        if (result != null)
        {
            var res = Factory.NewNodeList(result);
            res.Loc = nodeList.Loc;
            return res;
        }
        return nodeList;
    }

    internal Node addDefaultValueAssignmentIfNeeded(ParameterDeclaration parameter)
    {
        // A rest parameter cannot have a binding pattern or an initializer,
        // so let's just ignore it.
        if (parameter.DotDotDotToken != null)
        {
            return parameter.AsNode();
        }
        else if (AstUtil.IsBindingPattern(parameter.Name()))
        {
            return addDefaultValueAssignmentForBindingPattern(parameter);
        }
        else if (parameter.Initializer != null)
        {
            return addDefaultValueAssignmentForInitializer(parameter, parameter.Name(), parameter.Initializer);
        }
        return parameter.AsNode();
    }

    internal Node addDefaultValueAssignmentForBindingPattern(ParameterDeclaration parameter)
    {
        Node initNode;
        if (parameter.Initializer != null)
        {
            initNode = Factory.NewConditionalExpression(
                Factory.NewStrictEqualityExpression(
                    Factory.NewGeneratedNameForNode(parameter.AsNode()),
                    Factory.NewVoidZeroExpression()),
                Factory.NewToken(Kind.QuestionToken),
                parameter.Initializer,
                Factory.NewToken(Kind.ColonToken),
                Factory.NewGeneratedNameForNode(parameter.AsNode()));
        }
        else
        {
            initNode = Factory.NewGeneratedNameForNode(parameter.AsNode());
        }
        AddInitializationStatement(Factory.NewVariableStatement(
            null,
            Factory.NewVariableDeclarationList(Factory.NewNodeList([Factory.NewVariableDeclaration(
                parameter.Name(),
                null,
                parameter.Type,
                initNode)]), NodeFlags.None)));
        return Factory.UpdateParameterDeclaration(
            parameter,
            parameter.Modifiers(),
            parameter.DotDotDotToken,
            Factory.NewGeneratedNameForNode(parameter.AsNode()),
            parameter.QuestionToken,
            parameter.Type,
            null);
    }

    internal Node addDefaultValueAssignmentForInitializer(ParameterDeclaration parameter, Node name, Node initializer)
    {
        AddEmitFlags(initializer, EFNoSourceMap | EFNoComments);
        var nameClone = name.Clone(Factory);
        AddEmitFlags(nameClone, EFNoSourceMap);
        var initAssignment = Factory.NewAssignmentExpression(
            nameClone,
            initializer);
        initAssignment.Loc = parameter.Loc;
        AddEmitFlags(initAssignment, EFNoComments);
        var initBlock = Factory.NewBlock(Factory.NewNodeList([Factory.NewExpressionStatement(initAssignment)]), false);
        initBlock.Loc = parameter.Loc;
        AddEmitFlags(initBlock, EFSingleLine | EFNoTrailingSourceMap | EFNoTokenSourceMaps | EFNoComments);
        AddInitializationStatement(Factory.NewIfStatement(
            Factory.NewTypeCheck(name.Clone(Factory), "undefined"),
            initBlock,
            null));
        return Factory.UpdateParameterDeclaration(
            parameter,
            parameter.Modifiers(),
            parameter.DotDotDotToken,
            parameter.Name(),
            parameter.QuestionToken,
            parameter.Type,
            null);
    }

    public void AddInitializationStatement(Node node)
    {
        var scope = varScopeStack.Peek();
        if (scope == null)
        {
            throw new InvalidOperationException("Tried to add an initialization statement without a surrounding variable scope");
        }
        AddEmitFlags(node, EFCustomPrologue);
        scope.initializationStatements.Add(node);
    }

    public Node ConvertToFunctionBlock(Node node, bool multiLine)
    {
        if (AstUtil.IsBlock(node))
        {
            return node;
        }
        var returnStatement = Factory.NewReturnStatement(node);
        returnStatement.Loc = node.Loc;
        var statements = Factory.NewNodeList([returnStatement]);
        statements.Loc = node.Loc;
        var block = Factory.NewBlock(statements, multiLine);
        block.Loc = node.Loc;
        return block;
    }

    public Node VisitFunctionBody(Node node, NodeVisitor visitor)
    {
        // !!! c.resumeVariableEnvironment()
        var updated = visitor.VisitNode(node);
        var declarations = EndVariableEnvironment();
        if (declarations == null || declarations.Length == 0)
        {
            return updated;
        }

        if (updated == null)
        {
            return Factory.NewBlock(Factory.NewNodeList(declarations), true /*multiLine*/);
        }

        if (!AstUtil.IsBlock(updated))
        {
            AddEmitFlags(updated, EFNoComments);
            var block = ConvertToFunctionBlock(updated, false /*multiLine*/);
            return Factory.UpdateBlock(
                block.AsBlock(),
                MergeEnvironmentList(block.StatementList(), declarations),
                block.AsBlock().MultiLine);
        }

        return Factory.UpdateBlock(
            updated.AsBlock(),
            MergeEnvironmentList(updated.StatementList(), declarations),
            updated.AsBlock().MultiLine);
    }

    public Node VisitIterationBody(Node body, NodeVisitor visitor)
    {
        if (body == null)
        {
            return null;
        }

        StartLexicalEnvironment();
        var updated = VisitEmbeddedStatement(body, visitor);
        if (updated == null)
        {
            throw new InvalidOperationException("Expected visitor to return a statement.");
        }

        var statements = EndLexicalEnvironment();
        if (statements != null && statements.Length > 0)
        {
            if (AstUtil.IsBlock(updated))
            {
                statements = CoreUtil.Concatenate(statements, updated.Statements());
                var statementsList = Factory.NewNodeList(statements);
                statementsList.Loc = updated.StatementList().Loc;
                return Factory.UpdateBlock(updated.AsBlock(), statementsList, updated.AsBlock().MultiLine);
            }
            statements = [.. statements, updated];
            return Factory.NewBlock(Factory.NewNodeList(statements), true /*multiLine*/);
        }

        return updated;
    }

    public Node VisitEmbeddedStatement(Node node, NodeVisitor visitor)
    {
        if (node == null)
        {
            return null;
        }
        var embeddedStatement = visitor.VisitEmbeddedStatement(node);
        if (embeddedStatement == null || AstUtil.IsNotEmittedStatement(embeddedStatement))
        {
            var emptyStatement = visitor.Factory.NewEmptyStatement();
            emptyStatement.Loc = node.Loc;
            SetOriginal(emptyStatement, node);
            AssignCommentRange(emptyStatement, node);
            return emptyStatement;
        }
        return embeddedStatement;
    }

    public Node SetSyntheticLeadingComments(Node node, List<SynthesizedComment> comments)
    {
        getEmitNode(node).leadingComments = comments;
        return node;
    }

    public Node AddSyntheticLeadingComment(Node node, Kind kind, string text, bool hasTrailingNewLine)
    {
        var emitNode = getEmitNode(node);
        (emitNode.leadingComments ??= []).Add(new SynthesizedComment { Kind = kind, Loc = CoreUtil.NewTextRange(-1, -1), HasTrailingNewLine = hasTrailingNewLine, Text = text });
        return node;
    }

    public List<SynthesizedComment> GetSyntheticLeadingComments(Node node)
    {
        var emitNode = emitNodes[node];
        return emitNode?.leadingComments;
    }

    public Node SetSyntheticTrailingComments(Node node, List<SynthesizedComment> comments)
    {
        getEmitNode(node).trailingComments = comments;
        return node;
    }

    public Node AddSyntheticTrailingComment(Node node, Kind kind, string text, bool hasTrailingNewLine)
    {
        var emitNode = getEmitNode(node);
        (emitNode.trailingComments ??= []).Add(new SynthesizedComment { Kind = kind, Loc = CoreUtil.NewTextRange(-1, -1), HasTrailingNewLine = hasTrailingNewLine, Text = text });
        return node;
    }

    public List<SynthesizedComment> GetSyntheticTrailingComments(Node node)
    {
        var emitNode = emitNodes[node];
        return emitNode?.trailingComments;
    }

    /// <summary>
    /// SetTypeNode stores the original type node on a name node when the type is erased,
    /// so the emitter can use the type's position for comment preservation.
    /// </summary>
    public void SetTypeNode(Node node, Node typeNode)
    {
        getEmitNode(node).typeNode = typeNode;
    }

    /// <summary>GetTypeNode gets the type node stored on a name node by the type eraser.</summary>
    public Node GetTypeNode(Node node)
    {
        var emitNode = emitNodes[node];
        return emitNode?.typeNode;
    }

    public Node NewNotEmittedStatement(Node node)
    {
        var statement = Factory.NewNotEmittedStatement();
        statement.Loc = node.Loc;
        SetOriginal(statement, node);
        AssignCommentRange(statement, node);
        return statement;
    }
}

[Flags]
internal enum environmentFlags
{
    None = 0,
    InParameters = 1 << 0, // currently visiting a parameter list
    VariablesHoistedInParameters = 1 << 1, // a temp variable was hoisted while visiting a parameter list
}

internal sealed class varScope
{
    public readonly List<Node> variables = [];
    public readonly List<Node> functions = [];
    public environmentFlags flags;
    public readonly List<Node> initializationStatements = [];
}

public struct AutoGenerateOptions
{
    public GeneratedIdentifierFlags Flags;
    public string Prefix;
    public string Suffix;
}

public sealed class AutoGenerateInfo
{
    public GeneratedIdentifierFlags Flags; // Specifies whether to auto-generate the text for an identifier.
    public uint Id; // Go: AutoGenerateId (uint32). Ensures unique generated identifiers get unique names, but clones get the same name.
    public string Prefix; // Optional prefix to apply to the start of the generated name
    public string Suffix; // Optional suffix to apply to the end of the generated name
    public Node Node; // For a GeneratedIdentifierFlagsNode, the node from which to generate an identifier

    internal AutoGenerateInfo Copy() => (AutoGenerateInfo)MemberwiseClone();
}

[Flags]
internal enum emitNodeFlags : uint
{
    hasCommentRange = 1u << 0,
    hasSourceMapRange = 1u << 1,
}

public enum SnippetKind
{
    TabStop,
}

public struct SnippetElement
{
    public SnippetKind Kind;
    public int Order;
}

public struct SynthesizedComment
{
    public Kind Kind;
    public TextRange Loc;
    public bool HasLeadingNewLine;
    public bool HasTrailingNewLine;
    public string Text;
}

/// <summary>
/// C#-only: a table for nodes that marks the nodes it knows, so that a lookup of any other is the test of a bit. The marks stay when
/// an entry or the table goes away, and several tables share one, so a marked node may still have no entry.
/// </summary>
internal struct NodeTable<V>(NodeMark mark) where V : class
{
    private IdentityMap<Node, V> map;

    /// <summary>The value for the node, or null (Go: a map lookup with a nil key finds nothing either).</summary>
    internal V this[Node node]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get
        {
            if (node == null || map == null || !node.HasMark(mark))
            {
#if DEBUG
                Debug.Assert(node == null || map == null || map[node] == null, "a node without the mark is in the table");
#endif
                return null;
            }
            return map[node];
        }
        set
        {
            node.SetMark(mark);
            map ??= new IdentityMap<Node, V>();
            map[node] = value;
        }
    }

    internal void Release()
    {
        map?.Release();
        map = null;
    }
}

internal sealed class emitNode
{
    public emitNodeFlags flags;
    public EmitFlags emitFlags;
    public TextRange commentRange;
    public TextRange sourceMapRange;
    public Dictionary<Kind, TextRange> tokenSourceMapRanges;
    public List<EmitHelper> helpers;
    public Node externalHelpersModuleName;
    public List<SynthesizedComment> leadingComments;
    public List<SynthesizedComment> trailingComments;
    public Node typeNode;
    public SnippetElement? snippetElement;

    // NOTE: This method is not guaranteed to be thread-safe
    public void copyFrom(emitNode source)
    {
        flags = source.flags;
        emitFlags = source.emitFlags;
        commentRange = source.commentRange;
        sourceMapRange = source.sourceMapRange;
        tokenSourceMapRanges = source.tokenSourceMapRanges == null ? null : new Dictionary<Kind, TextRange>(source.tokenSourceMapRanges);
        helpers = source.helpers == null ? null : new List<EmitHelper>(source.helpers);
        externalHelpersModuleName = source.externalHelpersModuleName;
        if (source.snippetElement != null)
        {
            snippetElement = source.snippetElement;
        }
    }
}

public static partial class PrinterUtil
{
    internal static uint nextAutoGenerateId;

    public static EmitContext NewEmitContext()
    {
        var c = new EmitContext();
        c.Factory = NewNodeFactory(c);
        return c;
    }

    internal static uint NextAutoGenerateId() => Interlocked.Increment(ref nextAutoGenerateId);
}
