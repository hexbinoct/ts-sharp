// Ported from TypeScript v7.1.2: tsc/internal/transformers/declarations/transform.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// transform.go is split into Transform.cs (types, constructor, visitors, member transforms up to
// checkEntityNameVisibility) and Transform.TopLevel.cs (transformTopLevelDeclaration onward); Go function order is kept.
// Go embeds transformers.Transformer; DeclarationTransformer derives from it (see Transformer.cs).
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.ModuleSpecifiers;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Transformers.Declarations.DeclarationsUtil;

namespace TsSharp.Transformers.Declarations;

public struct ReferencedFilePair
{
    internal SourceFile file;
    internal FileReference @ref;
}

public interface OutputPaths
{
    RootedFilePath DeclarationFilePath();
    RootedFilePath JsFilePath();
}

/// <summary>Used to be passed in the TransformationContext, which is now just an EmitContext</summary>
public interface DeclarationEmitHost : ModuleSpecifierGenerationHost
{
    // ContentMapperExtensionRewrites, CaseSensitivity: from ModuleSpecifierGenerationHost (OutputPathsHost).
    SourceFile GetSourceFileFromReference(SourceFile origin, FileReference @ref);

    OutputPaths GetOutputPathsFor(SourceFile file, bool forceDtsPaths);
    bool SourceFileMayBeEmitted(SourceFile file, bool forceDtsEmit);
}

internal readonly record struct thisPropertyAssignmentKey(string name, Node node, bool isStatic, bool isPrivate);

public static partial class DeclarationsUtil
{
    internal static thisPropertyAssignmentKey getThisPropertyAssignmentKey(Node name, Node node, bool isStatic)
    {
        var isPrivate = AstUtil.IsPrivateIdentifier(name);
        if (name != null && !AstUtil.IsDynamicName(name))
        {
            var (nameText, ok) = AstUtil.TryGetTextOfPropertyName(name);
            if (ok)
            {
                return new thisPropertyAssignmentKey(nameText, null, isStatic, isPrivate);
            }
        }
        return new thisPropertyAssignmentKey(null, node, isStatic, isPrivate);
    }
}

public sealed partial class DeclarationTransformer : Transformer
{
    internal DeclarationEmitHost host;
    internal CompilerOptions compilerOptions;
    internal SymbolTrackerImpl tracker;
    internal SymbolTrackerSharedState state;
    internal EmitResolver resolver;
    internal RootedFilePath declarationFilePath;

    internal bool needsDeclare;
    internal bool needsScopeFixMarker;
    internal bool resultHasScopeMarker;
    internal Node enclosingDeclaration;
    internal bool resultHasExternalModuleIndicator;
    internal bool suppressNewDiagnosticContexts;
    internal HashSet<string> witnessedCjsExports = new();
    internal Dictionary<NodeId, Node> lateStatementReplacementMap;
    internal Dictionary<NodeId, Node> expandoHosts; // store the result of transforming expando hosts so they can be inserted later if the host is actually referenced
    internal Dictionary<NodeId, List<Node>> expandoMembers; // store any found expando _members_ after transforming them so *if* the host is referenced, they can be emitted alongside it
    internal Dictionary<NodeId, List<BinaryExpression>> deferredExpandoAssignments; // expando assignments whose host wasn't visible when collected, processed if the host is late-marked visible
    internal HashSet<thisPropertyAssignmentKey> seenProperties;
    internal List<Node> thisPropertyAssignmentsCollected;
    internal List<ReferencedFilePair> rawReferencedFiles;
    internal List<FileReference> rawTypeReferenceDirectives;
    internal List<FileReference> rawLibReferenceDirectives;
    internal NodeVisitor bindingNameVisitor;
    internal NodeVisitor expressionVisitor;
    internal NodeVisitor cjsExportAssignmentVisitor;
    internal NodeVisitor exportStrippingVisitor;
    internal NodeVisitor thisPropertyVisitor;

    internal Node cjsExportAssignment;
    internal List<Node> cjsExportMembers;
    internal Node cjsExportAssignmentName; // tracks the name node used for `export =` in CJS module.exports assignments
    internal NodeVisitor declareStrippingVisitor;
    internal bool inClassExpressionDeclaration; // true when serializing members of a class expression kept as a class declaration
}

public static partial class DeclarationsUtil
{
    // TODO: Convert to transformers.TransformerFactory signature to allow more automatic composition with other transforms
    public static DeclarationTransformer NewDeclarationTransformer(DeclarationEmitHost host, EmitResolver resolver, CompilerOptions compilerOptions, RootedFilePath declarationFilePath)
    {
        if (resolver == null || resolver.EmitContext() == null)
        {
            throw new InvalidOperationException("DeclarationTransformer requires an EmitResolver with an EmitContext");
        }
        var context = resolver.EmitContext();
        var state = new SymbolTrackerSharedState { isolatedDeclarations = compilerOptions.IsolatedDeclarations.IsTrue(), stripInternal = compilerOptions.StripInternal.IsTrue(), resolver = resolver };
        var tracker = NewSymbolTracker(host, resolver, state);
        // TODO: Use new host GetOutputPathsFor method instead of passing in entrypoint paths (which will also better support bundled emit)
        var tx = new DeclarationTransformer
        {
            host = host,
            compilerOptions = compilerOptions,
            tracker = tracker,
            state = state,
            resolver = resolver,
            declarationFilePath = declarationFilePath,
        };
        tx.state.reportExpandoFunctionErrors = node =>
        {
            if (!tx.state.isolatedDeclarations)
            {
                return;
            }
            var props = resolver.GetPropertiesOfContainerFunction(node);
            foreach (var p in props ?? [])
            {
                if (AstUtil.IsExpandoPropertyDeclaration(p.ValueDeclaration()))
                {
                    var errorTarget = p.ValueDeclaration();
                    if (AstUtil.IsBinaryExpression(errorTarget))
                    {
                        errorTarget = errorTarget.AsBinaryExpression().Left;
                    }
                    tx.state.addDiagnostic(createDiagnosticForNode(errorTarget, Diagnostics.Assigning_properties_to_functions_without_declaring_them_is_not_supported_with_isolatedDeclarations_Add_an_explicit_declaration_for_the_properties_assigned_to_this_function));
                }
            }
        };
        tx.NewTransformer(tx.visit, context);
        tx.bindingNameVisitor = tx.EmitContext().NewNodeVisitor(tx.visitBindingName);
        tx.expressionVisitor = tx.EmitContext().NewNodeVisitor(tx.visitNestedExpression);
        tx.exportStrippingVisitor = tx.EmitContext().NewNodeVisitor(tx.stripExportModifiers);
        tx.thisPropertyVisitor = tx.EmitContext().NewNodeVisitor(tx.visitThisPropertyAssignments);
        tx.cjsExportAssignmentVisitor = tx.EmitContext().NewNodeVisitor(tx.visitCJSExportAssignments);
        tx.declareStrippingVisitor = tx.EmitContext().NewNodeVisitor(tx.stripDeclareModifiers);
        return tx;
    }
}

public sealed partial class DeclarationTransformer
{
    public Diagnostic[] GetDiagnostics()
    {
        return state.diagnostics?.ToArray();
    }

    internal bool shouldStripInternal(Node node)
    {
        return state.stripInternal && node != null && isInternalDeclaration(node, state.currentSourceFile);
    }

    internal bool isInternalDeclaration(Node node, SourceFile sourceFile)
    {
        if (node == null)
        {
            return false;
        }
        var parseTreeNode = EmitContext().MostOriginal(node);
        if (!AstUtil.IsParseTreeNode(parseTreeNode))
        {
            return false;
        }
        if (parseTreeNode.Kind == Kind.Parameter)
        {
            var @params = parseTreeNode.Parent.Parameters();
            var paramIdx = Array.IndexOf(@params, parseTreeNode);
            Node previousSibling = null;
            if (paramIdx > 0)
            {
                previousSibling = @params[paramIdx - 1].AsNode();
            }

            var text = sourceFile.Text();
            var commentRanges = new List<CommentRange>();

            if (previousSibling != null)
            {
                // to handle
                // ... parameters, /** @internal */
                // public param: string
                var trailingPos = ScannerUtil.SkipTriviaEx(text, previousSibling.End() + 1, new SkipTriviaOptions { StopAtComments = true });
                foreach (var comment in ScannerUtil.GetTrailingCommentRanges(Factory().AsNodeFactory(), text, trailingPos))
                {
                    commentRanges.Add(comment);
                }
                foreach (var comment in ScannerUtil.GetLeadingCommentRanges(Factory().AsNodeFactory(), text, node.Pos()))
                {
                    commentRanges.Add(comment);
                }
            }
            else
            {
                var trailingPos = ScannerUtil.SkipTriviaEx(text, node.Pos(), new SkipTriviaOptions { StopAtComments = true });
                foreach (var comment in ScannerUtil.GetTrailingCommentRanges(Factory().AsNodeFactory(), text, trailingPos))
                {
                    commentRanges.Add(comment);
                }
            }

            if (commentRanges.Count > 0)
            {
                return hasInternalAnnotation(commentRanges[commentRanges.Count - 1], sourceFile);
            }
            return false;
        }

        var ranges = getLeadingCommentRangesOfNode(parseTreeNode, sourceFile);
        if (ranges.HasValue)
        {
            foreach (var commentRange in ranges.Value)
            {
                if (hasInternalAnnotation(commentRange, sourceFile))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal CommentRangeEnumerable? getLeadingCommentRangesOfNode(Node node, SourceFile sourceFile)
    {
        if (node == null || node.Kind == Kind.JsxText)
        {
            return null;
        }
        return ScannerUtil.GetLeadingCommentRanges(Factory().AsNodeFactory(), sourceFile.Text(), node.Pos());
    }
}

public static partial class DeclarationsUtil
{
    internal static bool hasInternalAnnotation(CommentRange commentRange, SourceFile sourceFile)
    {
        var comment = sourceFile.Text().AsSpan(commentRange.Pos(), commentRange.End() - commentRange.Pos());
        return comment.Contains("@internal", StringComparison.Ordinal);
    }

    internal const Flags declarationEmitNodeBuilderFlags = Flags.MultilineObjectLiterals |
        Flags.WriteClassExpressionAsTypeLiteral |
        Flags.UseTypeOfFunction |
        Flags.UseStructuralFallback |
        Flags.AllowEmptyTuple |
        Flags.GenerateNamesForShadowedTypeParams |
        Flags.NoTruncation;

    internal const InternalFlags declarationEmitInternalNodeBuilderFlags = InternalFlags.AllowUnresolvedNames | InternalFlags.RewriteModuleSpecifiers;
}

public sealed partial class DeclarationTransformer
{
    // functions as both `visitDeclarationStatements` and `transformRoot`, utilitzing SyntaxList nodes
    internal Node visit(Node node)
    {
        if (node == null)
        {
            return null;
        }
        switch (node.Kind)
        {
            case Kind.SourceFile:
                return visitSourceFile(node.AsSourceFile());
            // statements we keep but do something to
            case Kind.FunctionDeclaration:
            case Kind.ModuleDeclaration:
            case Kind.ImportEqualsDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.ClassDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.EnumDeclaration:
            case Kind.VariableStatement:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ExportDeclaration:
            case Kind.ExportAssignment:
                return visitDeclarationStatements(node);
            // statements we elide
            case Kind.BreakStatement:
            case Kind.ContinueStatement:
            case Kind.DebuggerStatement:
            case Kind.DoStatement:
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
            case Kind.WhileStatement:
            case Kind.WithStatement:
            case Kind.NotEmittedStatement:
            case Kind.Block:
            case Kind.MissingDeclaration:
            case Kind.ExpressionStatement:
                return null;
            // parts of things, things we just visit children of
            default:
                return visitDeclarationSubtree(node);
        }
    }
}

public static partial class DeclarationsUtil
{
    internal static SymbolAccessibilityDiagnostic throwDiagnostic(SymbolAccessibilityResult result)
    {
        throw new InvalidOperationException("Diagnostic emitted without context");
    }
}

public sealed partial class DeclarationTransformer
{
    internal Node visitSourceFile(SourceFile node)
    {
        cjsExportAssignmentName = null;
        if (node.IsDeclarationFile)
        {
            return node.AsNode();
        }

        needsDeclare = true;
        needsScopeFixMarker = false;
        resultHasScopeMarker = false;
        enclosingDeclaration = node.AsNode();
        state.diagnosticContext = default;
        resultHasExternalModuleIndicator = false;
        suppressNewDiagnosticContexts = false;
        state.lateMarkedStatements = new List<Node>();
        lateStatementReplacementMap = new Dictionary<NodeId, Node>();
        expandoHosts = new Dictionary<NodeId, Node>();
        expandoMembers = new Dictionary<NodeId, List<Node>>();
        deferredExpandoAssignments = new Dictionary<NodeId, List<BinaryExpression>>();
        rawReferencedFiles = new List<ReferencedFilePair>();
        rawTypeReferenceDirectives = new List<FileReference>();
        rawLibReferenceDirectives = new List<FileReference>();
        witnessedCjsExports.Clear();
        state.currentSourceFile = node;
        collectFileReferences(node);
        resolver.PrecalculateDeclarationEmitVisibility(EmitContext().MostOriginal(node.AsNode()).AsSourceFile());
        var updated = transformSourceFile(node);
        state.currentSourceFile = null;
        return updated;
    }

    internal void collectFileReferences(SourceFile sourceFile)
    {
        foreach (var @ref in sourceFile.ReferencedFiles ?? [])
        {
            rawReferencedFiles.Add(new ReferencedFilePair { file = sourceFile, @ref = @ref });
        }
        rawTypeReferenceDirectives.AddRange(sourceFile.TypeReferenceDirectives ?? []);
        rawLibReferenceDirectives.AddRange(sourceFile.LibReferenceDirectives ?? []);
    }
}

public static partial class DeclarationsUtil
{
    internal static Node[] nodeOrSyntaxListChildren(Node node)
    {
        if (AstUtil.IsSyntaxList(node))
        {
            return node.AsSyntaxList().Children;
        }
        return [node];
    }

    internal static Node[] flattenSyntaxLists(ReadOnlySpan<Node> nodes)
    {
        return CoreUtil.FlatMap(nodes, nodeOrSyntaxListChildren)?.ToArray() ?? [];
    }
}

public sealed partial class DeclarationTransformer
{
    internal NodeList appendCjsExports(NodeList combinedStatements)
    {
        var result = new List<Node>();
        if (cjsExportAssignment != null)
        {
            result.Add(cjsExportAssignment);
        }
        result.AddRange(cjsExportMembers ?? []);
        result.AddRange(combinedStatements.Nodes);
        var statementNodes = flattenSyntaxLists(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result));
        if (statementNodes.Length != combinedStatements.Nodes.Length)
        {
            combinedStatements = Factory().NewNodeList(statementNodes);
        }
        return combinedStatements;
    }

    internal Node transformSourceFile(SourceFile node)
    {
        cjsExportAssignment = null;
        cjsExportAssignmentName = null;
        cjsExportMembers = null;
        try
        {
            // PERF, DIVERGENCE: Go always makes these two walks through the whole file. Here a walk that cannot collect anything is
            // skipped. When porting a new version, check that these reasons still hold:
            // - visitCJSExportAssignments acts on one kind of assignment, and only if state.currentSourceFile, which is this node,
            //   has a CommonJSModuleIndicator.
            // - visitNestedExpression acts on two more kinds under the same condition, and on expando assignments, where
            //   transformExpandoAssignment returns at once unless the symbol of the assignment has SymbolFlags.Assignment. Only
            //   the binder gives an assignment its symbol and a symbol of this file that flag, in addDeclarationToSymbol, which
            //   sets HasAssignmentDeclarations at the same time.
            // - Apart from that, both restore the diagnostic context that they change, and they return each node as it is, so that
            //   VisitEachChild creates nothing.
            // Tests: DeclarationWalkTests; and a Debug build makes the skipped walks and checks that they find nothing.
            var isCommonJS = node.CommonJSModuleIndicator != null;
            if (isCommonJS)
            {
                cjsExportAssignmentVisitor.VisitNode(node.AsNode()); // collect nested module.exports= assignments
            }
            if (isCommonJS || node.HasAssignmentDeclarations)
            {
                expressionVisitor.VisitNode(node.AsNode()); // collect expando members (requires any export assignment be located in advance)
            }
#if DEBUG
            else
            {
                Debug.Assert(cjsExportAssignmentVisitor.VisitNode(node.AsNode()) == node && expressionVisitor.VisitNode(node.AsNode()) == node);
                Debug.Assert(cjsExportAssignment == null && cjsExportMembers == null && expandoHosts.Count == 0 && expandoMembers.Count == 0 && deferredExpandoAssignments.Count == 0);
                Debug.Assert(!resultHasScopeMarker && !resultHasExternalModuleIndicator);
            }
#endif
            NodeList combinedStatements;
            var statements = Visitor().VisitNodes(node.Statements);
            combinedStatements = transformAndReplaceLatePaintedStatements(statements);
            combinedStatements = appendCjsExports(combinedStatements);
            combinedStatements.Loc = statements.Loc; // setTextRange
            if (AstUtil.IsExternalOrCommonJSModule(node))
            {
                if (AstUtil.IsInJSFile(node.AsNode()))
                {
                    var exportEquals = node.Symbol().Exports().Get(AstUtil.InternalSymbolNameExportEquals);
                    if (exportEquals != null && exportEquals.Declarations().Length > 1)
                    {
                        foreach (var n in exportEquals.Declarations())
                        {
                            state.addDiagnostic(createDiagnosticForNode(n, Diagnostics.Multiple_module_exports_assignments_cannot_be_serialized_for_declaration_emit));
                        }
                    }
                }
                if (!resultHasExternalModuleIndicator || (needsScopeFixMarker && !resultHasScopeMarker))
                {
                    var marker = createEmptyExports(Factory().AsNodeFactory());
                    var newList = new Node[combinedStatements.Nodes.Length + 1];
                    combinedStatements.Nodes.CopyTo(newList, 0);
                    newList[^1] = marker;
                    var withMarker = Factory().NewNodeList(newList);
                    withMarker.Loc = combinedStatements.Loc;
                    combinedStatements = withMarker;
                }
            }
            var result = Factory().UpdateSourceFile(node, combinedStatements, node.EndOfFileToken);
            result.AsSourceFile().LibReferenceDirectives = getLibReferences();
            result.AsSourceFile().TypeReferenceDirectives = getTypeReferences();
            result.AsSourceFile().IsDeclarationFile = true;
            result.AsSourceFile().ReferencedFiles = getReferencedFiles(declarationFilePath.Directory());
            return result.AsNode();
        }
        finally
        {
            cjsExportAssignment = null;
            cjsExportAssignmentName = null;
            cjsExportMembers = null;
        }
    }
}

public static partial class DeclarationsUtil
{
    internal static Node createEmptyExports(NodeFactory factory)
    {
        return factory.NewExportDeclaration(null, false /*isTypeOnly*/, factory.NewNamedExports(factory.NewNodeList([])), null, null);
    }
}

public sealed partial class DeclarationTransformer
{
    internal NodeList transformAndReplaceLatePaintedStatements(NodeList statements)
    {
        // This is a `while` loop because `handleSymbolAccessibilityError` can see additional import aliases marked as visible during
        // error handling which must now be included in the output and themselves checked for errors.
        // For example:
        // ```
        // module A {
        //   export module Q {}
        //   import B = Q;
        //   import C = B;
        //   export import D = C;
        // }
        // ```
        // In such a scenario, only Q and D are initially visible, but we don't consider imports as private names - instead we say they if they are referenced they must
        // be recorded. So while checking D's visibility we mark C as visible, then we must check C which in turn marks B, completing the chain of
        // dependent imports and allowing a valid declaration file output. Today, this dependent alias marking only happens for internal import aliases.
        while (true)
        {
            if (state.lateMarkedStatements.Count == 0)
            {
                break;
            }

            var next = state.lateMarkedStatements[0];
            state.lateMarkedStatements = state.lateMarkedStatements.GetRange(1, state.lateMarkedStatements.Count - 1);

            var saveNeedsDeclare = needsDeclare;
            needsDeclare = next.Parent != null && AstUtil.IsSourceFile(next.Parent);

            var result = transformTopLevelDeclaration(next);

            needsDeclare = saveNeedsDeclare;
            var original = EmitContext().MostOriginal(next);
            var id = AstUtil.GetNodeId(original);
            lateStatementReplacementMap[id] = result;
        }

        // And lastly, we need to get the final form of all those indetermine import declarations from before and add them to the output list
        // (and remove them from the set to examine for outter declarations)
        var results = new List<Node>(statements.Nodes.Length);
        foreach (var statement in statements.Nodes)
        {
            if (!AstUtil.IsLateVisibilityPaintedStatement(statement))
            {
                results.Add(statement);
                continue;
            }
            var original = EmitContext().MostOriginal(statement);
            var id = AstUtil.GetNodeId(original);
            if (!lateStatementReplacementMap.TryGetValue(id, out var replacement))
            {
                results.Add(statement);
                continue; // not replaced
            }
            if (replacement == null)
            {
                continue; // deleted
            }
            if (replacement.Kind == Kind.SyntaxList)
            {
                if (!needsScopeFixMarker || !resultHasExternalModuleIndicator)
                {
                    foreach (var elem in replacement.AsSyntaxList().Children)
                    {
                        if (needsScopeMarker(elem))
                        {
                            needsScopeFixMarker = true;
                        }
                        if (AstUtil.IsSourceFile(statement.Parent) && AstUtil.IsExternalModuleIndicator(elem))
                        {
                            resultHasExternalModuleIndicator = true;
                        }
                    }
                }
                results.AddRange(replacement.AsSyntaxList().Children);
            }
            else
            {
                if (needsScopeMarker(replacement))
                {
                    needsScopeFixMarker = true;
                }
                if (AstUtil.IsSourceFile(statement.Parent) && AstUtil.IsExternalModuleIndicator(replacement))
                {
                    resultHasExternalModuleIndicator = true;
                }
                results.Add(replacement);
            }
        }

        return Factory().NewNodeList(results.ToArray());
    }

    internal List<FileReference> getReferencedFiles(RootedDirectoryPath outputFilePath)
    {
        List<FileReference> results = null;
        // Handle path rewrites for triple slash ref comments
        foreach (var pair in rawReferencedFiles)
        {
            var sourceFile = pair.file;
            var @ref = pair.@ref;

            if (!@ref.Preserve)
            {
                continue;
            }

            var file = host.GetSourceFileFromReference(sourceFile, @ref);
            if (file == null)
            {
                continue;
            }

            RootedFilePath declFileName;
            if (file.IsDeclarationFile)
            {
                declFileName = file.FileName();
            }
            else
            {
                var paths = host.GetOutputPathsFor(file, true);
                // Try to use output path for referenced file, or output js path if that doesn't exist, or the input path if all else fails
                declFileName = paths.DeclarationFilePath();
                if (declFileName.IsEmpty)
                {
                    declFileName = paths.JsFilePath();
                }
                if (declFileName.IsEmpty)
                {
                    declFileName = file.FileName();
                }
            }
            // Should only be missing if the source file is missing a fileName (at which point we can't name a reference to it anyway)
            // TODO: Shouldn't this be a crash or assert instead of a silent continue?
            if (declFileName.IsEmpty)
            {
                continue;
            }

            var fileName = TsPathUtil.GetRelativePathToDirectoryOrUrl(
                outputFilePath.AsString(),
                declFileName.AsString(),
                false,
                host.CaseSensitivity());

            results ??= new List<FileReference>();
            results.Add(new FileReference
            {
                TextRange = CoreUtil.NewTextRange(-1, -1),
                FileName = fileName,
                ResolutionMode = @ref.ResolutionMode,
                Preserve = @ref.Preserve,
            });
        }
        return results;
    }

    internal List<FileReference> getLibReferences()
    {
        List<FileReference> result = null;
        // clone retained references
        foreach (var @ref in rawLibReferenceDirectives)
        {
            if (!@ref.Preserve)
            {
                continue;
            }
            result ??= new List<FileReference>();
            result.Add(new FileReference
            {
                TextRange = CoreUtil.NewTextRange(-1, -1),
                FileName = @ref.FileName,
                ResolutionMode = @ref.ResolutionMode,
                Preserve = @ref.Preserve,
            });
        }
        return result;
    }

    internal List<FileReference> getTypeReferences()
    {
        List<FileReference> result = null;
        // clone retained references
        foreach (var @ref in rawTypeReferenceDirectives)
        {
            if (!@ref.Preserve)
            {
                continue;
            }
            result ??= new List<FileReference>();
            result.Add(new FileReference
            {
                TextRange = CoreUtil.NewTextRange(-1, -1),
                FileName = @ref.FileName,
                ResolutionMode = @ref.ResolutionMode,
                Preserve = @ref.Preserve,
            });
        }
        return result;
    }
}

internal struct savedDiagnosticContext
{
    internal symbolAccessibilityDiagnosticContext diagnosticContext;
    internal Node errorNameNode;
    internal bool suppressNewDiagnosticContexts;
}

public sealed partial class DeclarationTransformer
{
    internal (bool canProduceDiagnostic, savedDiagnosticContext saved) setupDiagnosticContext(Node input)
    {
        var canProduceDiagnostic = canProduceDiagnostics(input);
        var saved = new savedDiagnosticContext
        {
            diagnosticContext = state.diagnosticContext,
            errorNameNode = state.errorNameNode,
            suppressNewDiagnosticContexts = suppressNewDiagnosticContexts,
        };
        var shouldEnterSuppressNewDiagnosticsContextContext = (input.Kind == Kind.TypeLiteral || input.Kind == Kind.MappedType) && !(input.Parent.Kind == Kind.TypeAliasDeclaration || input.Parent.Kind == Kind.JSTypeAliasDeclaration);

        if (canProduceDiagnostic && !suppressNewDiagnosticContexts)
        {
            state.diagnosticContext = diagnosticContextForNode(input);
        }

        if (shouldEnterSuppressNewDiagnosticsContextContext)
        {
            suppressNewDiagnosticContexts = true;
        }

        return (canProduceDiagnostic, saved);
    }

    internal void restoreDiagnosticContext(savedDiagnosticContext saved)
    {
        state.diagnosticContext = saved.diagnosticContext;
        state.errorNameNode = saved.errorNameNode;
        suppressNewDiagnosticContexts = saved.suppressNewDiagnosticContexts;
    }

    internal Node visitDeclarationSubtree(Node input)
    {
        if (shouldStripInternal(input))
        {
            return null;
        }
        if (AstUtil.IsDeclaration(input))
        {
            if (isDeclarationAndNotVisible(EmitContext(), resolver, input))
            {
                return null;
            }
            if (AstUtil.HasDynamicName(input))
            {
                if (state.isolatedDeclarations)
                {
                    // Classes and object literals usually elide properties with computed names that are not of a literal type
                    // In isolated declarations TSC needs to error on these as we don't know the type in a DTE.
                    if (!resolver.IsDefinitelyReferenceToGlobalSymbolObject(input.Name().Expression()))
                    {
                        if (AstUtil.IsClassDeclaration(input.Parent) || AstUtil.IsObjectLiteralExpression(input.Parent))
                        {
                            state.addDiagnostic(createDiagnosticForNode(input, Diagnostics.Computed_property_names_on_class_or_object_literals_cannot_be_inferred_with_isolatedDeclarations));
                            return null;
                        }
                        else if ((AstUtil.IsInterfaceDeclaration(input.Parent) || AstUtil.IsTypeLiteralNode(input.Parent)) && !AstUtil.IsEntityNameExpression(input.Name().Expression()))
                        {
                            // Type declarations just need to double-check that the input computed name is an entity name expression
                            state.addDiagnostic(createDiagnosticForNode(input, Diagnostics.Computed_properties_must_be_number_or_string_literals_variables_or_dotted_expressions_with_isolatedDeclarations));
                            return null;
                        }
                    }
                }
                else if (!resolver.IsLateBound(EmitContext().ParseNode(input)) || !AstUtil.IsEntityNameExpression(input.Name().Expression()))
                {
                    return null;
                }
            }
        }

        // Elide implementation signatures from overload sets
        if (AstUtil.IsFunctionLike(input) && resolver.IsImplementationOfOverload(input))
        {
            return null;
        }

        if (input.Kind == Kind.SemicolonClassElement)
        {
            return null;
        }

        if (AstUtil.IsHeritageClause(input) && (input.AsHeritageClause().Types.Nodes.Length == 0 || (input.AsHeritageClause().Types.Nodes.Length == 1 && AstUtil.NodeIsMissing(input.AsHeritageClause().Types.Nodes[0]))))
        {
            return null;
        }

        var previousEnclosingDeclaration = enclosingDeclaration;
        if (isEnclosingDeclaration(input))
        {
            enclosingDeclaration = input;
        }

        var (canProduceDiagnostic, savedDiag) = setupDiagnosticContext(input);
        try
        {
            Node result;

            switch (input.Kind)
            {
                case Kind.MappedType:
                    result = transformMappedTypeNode(input.AsMappedTypeNode());
                    break;
                case Kind.HeritageClause:
                    result = transformHeritageClause(input.AsHeritageClause());
                    break;
                case Kind.MethodSignature:
                    result = transformMethodSignatureDeclaration(input.AsMethodSignatureDeclaration());
                    break;
                case Kind.MethodDeclaration:
                    result = transformMethodDeclaration(input.AsMethodDeclaration());
                    break;
                case Kind.ConstructSignature:
                    result = transformConstructSignatureDeclaration(input.AsConstructSignatureDeclaration());
                    break;
                case Kind.Constructor:
                    result = transformConstructorDeclaration(input.AsConstructorDeclaration());
                    break;
                case Kind.GetAccessor:
                    result = transformGetAccesorDeclaration(input.AsGetAccessorDeclaration());
                    break;
                case Kind.SetAccessor:
                    result = transformSetAccessorDeclaration(input.AsSetAccessorDeclaration());
                    break;
                case Kind.PropertyDeclaration:
                    result = transformPropertyDeclaration(input.AsPropertyDeclaration());
                    break;
                case Kind.PropertySignature:
                    result = transformPropertySignatureDeclaration(input.AsPropertySignatureDeclaration());
                    break;
                case Kind.CallSignature:
                    result = transformCallSignatureDeclaration(input.AsCallSignatureDeclaration());
                    break;
                case Kind.IndexSignature:
                    result = transformIndexSignatureDeclaration(input.AsIndexSignatureDeclaration());
                    break;
                case Kind.VariableDeclaration:
                    result = transformVariableDeclaration(input.AsVariableDeclaration());
                    break;
                case Kind.TypeParameter:
                    result = transformTypeParameterDeclaration(input.AsTypeParameterDeclaration());
                    break;
                case Kind.ExpressionWithTypeArguments:
                    result = transformExpressionWithTypeArguments(input.AsExpressionWithTypeArguments());
                    break;
                case Kind.TypeReference:
                    result = transformTypeReference(input.AsTypeReferenceNode());
                    break;
                case Kind.ConditionalType:
                    result = transformConditionalTypeNode(input.AsConditionalTypeNode());
                    break;
                case Kind.FunctionType:
                    result = transformFunctionTypeNode(input.AsFunctionTypeNode());
                    break;
                case Kind.ConstructorType:
                    result = transformConstructorTypeNode(input.AsConstructorTypeNode());
                    break;
                case Kind.ImportType:
                    result = transformImportTypeNode(input.AsImportTypeNode());
                    break;
                case Kind.TypeQuery:
                    checkEntityNameVisibility(input.AsTypeQueryNode().ExprName, enclosingDeclaration);
                    result = Visitor().VisitEachChild(input);
                    break;
                case Kind.QualifiedName:
                    if (input.AsQualifiedName().Right.Kind == Kind.PrivateIdentifier)
                    {
                        state.addDiagnostic(createDiagnosticForNode(input, Diagnostics.Declaration_emit_elides_private_members_but_0_refers_to_a_private_member_Write_an_explicit_type_here, input.AsQualifiedName().Right.Text()));
                    }
                    result = Visitor().VisitEachChild(input);
                    break;
                case Kind.TupleType:
                    result = Visitor().VisitEachChild(input);
                    if (result != null)
                    {
                        if (TransformersUtil.IsOriginalNodeSingleLine(EmitContext(), input))
                        {
                            EmitContext().AddEmitFlags(result, EmitFlags.EFSingleLine);
                        }
                    }
                    break;
                case Kind.JSDocTypeExpression:
                    result = transformJSDocTypeExpression(input.AsJSDocTypeExpression());
                    break;
                case Kind.JSDocTypeLiteral:
                    result = transformJSDocTypeLiteral(input.AsJSDocTypeLiteral());
                    break;
                case Kind.JSDocPropertyTag:
                    result = transformJSDocPropertyTag(input.AsJSDocParameterOrPropertyTag());
                    break;
                case Kind.JSDocAllType:
                    result = transformJSDocAllType(input.AsJSDocAllType());
                    break;
                case Kind.JSDocNullableType:
                    result = transformJSDocNullableType(input.AsJSDocNullableType());
                    break;
                case Kind.JSDocNonNullableType:
                    result = transformJSDocNonNullableType(input.AsJSDocNonNullableType());
                    break;
                case Kind.JSDocOptionalType:
                    result = transformJSDocOptionalType(input.AsJSDocOptionalType());
                    break;
                case Kind.JSDocVariadicType:
                    result = transformJSDocVariadicType(input.AsJSDocVariadicType());
                    break;
                default:
                    result = Visitor().VisitEachChild(input);
                    break;
            }

            if (result != null && canProduceDiagnostic && AstUtil.HasDynamicName(input))
            {
                checkName(input);
            }

            enclosingDeclaration = previousEnclosingDeclaration;
            return result;
        }
        finally
        {
            restoreDiagnosticContext(savedDiag);
        }
    }

    internal void checkName(Node node)
    {
        var oldDiag = state.diagnosticContext;
        if (!suppressNewDiagnosticContexts)
        {
            state.diagnosticContext = diagnosticContextForNodeName(node);
        }
        state.errorNameNode = node.Name();
        Debug.Assert(AstUtil.HasDynamicName(node)); // Should only be called with dynamic names
        var entityName = node.Name().Expression();
        checkEntityNameVisibility(entityName, enclosingDeclaration);
        if (!suppressNewDiagnosticContexts)
        {
            state.diagnosticContext = oldDiag;
        }
        state.errorNameNode = null;
    }

    internal Node transformMappedTypeNode(MappedTypeNode input)
    {
        // handle missing template type nodes, since the printer does not
        Node typeNode;
        if (input.Type == null)
        {
            typeNode = Factory().NewKeywordTypeNode(Kind.AnyKeyword);
        }
        else
        {
            typeNode = Visitor().Visit(input.Type);
        }
        return Factory().UpdateMappedTypeNode(
            input,
            input.ReadonlyToken,
            Visitor().Visit(input.TypeParameter),
            Visitor().Visit(input.NameType),
            input.QuestionToken,
            typeNode,
            null);
    }

    internal Node transformHeritageClause(HeritageClause clause)
    {
        var retainedClauses = CoreUtil.Filter(clause.Types.Nodes, t =>
        {
            var name = AstUtil.GetHeritageClauseElementName(t);
            return AstUtil.IsEntityName(name) || AstUtil.IsEntityNameExpression(name) ||
                (clause.Token == Kind.ExtendsKeyword && AstUtil.IsExpressionWithTypeArguments(t) && t.Expression().Kind == Kind.NullKeyword);
        });
        if (retainedClauses == null || retainedClauses.Length == 0)
        {
            return null; // elide empty clause
        }
        if (retainedClauses.Length == clause.Types.Nodes.Length)
        {
            return Visitor().VisitEachChild(clause.AsNode());
        }
        return Factory().UpdateHeritageClause(
            clause,
            clause.Token,
            Visitor().VisitNodes(Factory().NewNodeList(retainedClauses)));
    }

    internal Node transformImportTypeNode(ImportTypeNode input)
    {
        if (!AstUtil.IsLiteralImportTypeNode(input.AsNode()))
        {
            return input.AsNode();
        }
        return Factory().UpdateImportTypeNode(
            input,
            input.IsTypeOf,
            Factory().UpdateLiteralTypeNode(
                input.Argument.AsLiteralTypeNode(),
                rewriteModuleSpecifier(input.AsNode(), input.Argument.AsLiteralTypeNode().Literal)),
            input.Attributes,
            input.Qualifier,
            Visitor().VisitNodes(input.TypeArguments));
    }

    internal Node transformConstructorTypeNode(ConstructorTypeNode input)
    {
        return Factory().UpdateConstructorTypeNode(
            input,
            ensureModifiers(input.AsNode()),
            Visitor().VisitNodes(input.TypeParameters),
            updateParamList(input.AsNode(), input.Parameters),
            Visitor().Visit(input.Type));
    }

    internal Node transformFunctionTypeNode(FunctionTypeNode input)
    {
        return Factory().UpdateFunctionTypeNode(
            input,
            Visitor().VisitNodes(input.TypeParameters),
            updateParamList(input.AsNode(), input.Parameters),
            Visitor().Visit(input.Type));
    }

    internal Node transformConditionalTypeNode(ConditionalTypeNode input)
    {
        var checkType = Visitor().Visit(input.CheckType);
        var extendsType = Visitor().Visit(input.ExtendsType);
        var oldEnclosingDecl = enclosingDeclaration;
        enclosingDeclaration = input.TrueType;
        var trueType = Visitor().Visit(input.TrueType);
        enclosingDeclaration = oldEnclosingDecl;
        var falseType = Visitor().Visit(input.FalseType);

        return Factory().UpdateConditionalTypeNode(
            input,
            checkType,
            extendsType,
            trueType,
            falseType);
    }

    internal Node transformTypeReference(TypeReferenceNode input)
    {
        checkEntityNameVisibility(input.TypeName, enclosingDeclaration);
        return Visitor().VisitEachChild(input.AsNode());
    }

    internal Node transformExpressionWithTypeArguments(ExpressionWithTypeArguments input)
    {
        if (AstUtil.IsEntityName(input.Expression) || AstUtil.IsEntityNameExpression(input.Expression))
        {
            checkEntityNameVisibility(input.Expression, enclosingDeclaration);
        }
        return Visitor().VisitEachChild(input.AsNode());
    }

    internal Node transformTypeParameterDeclaration(TypeParameterDeclaration input)
    {
        if (isPrivateMethodTypeParameter(resolver, input) && (input.DefaultType != null || input.Constraint != null))
        {
            return Factory().UpdateTypeParameterDeclaration(
                input,
                input.Modifiers(),
                input.Name(),
                null,
                input.Expression,
                null);
        }
        return Visitor().VisitEachChild(input.AsNode());
    }

    internal Node transformVariableDeclaration(VariableDeclaration input)
    {
        if (state.currentSourceFile.CommonJSModuleIndicator != null && AstUtil.IsVariableDeclarationInitializedToRequire(input.AsNode()))
        {
            if (canTransformCjsRequireToImport(input.AsNode()))
            {
                return transformCjsRequireVariableDeclaration(input);
            }
            // Declare dynamic, nested and rest bindings with their types; the remaining bindings are imported by transformVariableStatement.
            return recreateBindingElements(CoreUtil.Filter(input.Name().AsBindingPattern().Elements.Nodes, elem => !isCjsRequireImportableBinding(elem)));
        }
        if (AstUtil.IsBindingPattern(input.Name()) && hasAnyBindingInitializers(input.Name().AsBindingPattern()))
        {
            return recreateBindingPattern(input.Name().AsBindingPattern());
        }
        // Variable declaration types also suppress new diagnostic contexts, provided the contexts wouldn't be made for binding pattern types
        suppressNewDiagnosticContexts = true;
        return Factory().UpdateVariableDeclaration(
            input,
            bindingNameVisitor.VisitNode(input.Name()),
            null,
            ensureType(input.AsNode(), false),
            ensureNoInitializer(input.AsNode()));
    }
}

public static partial class DeclarationsUtil
{
    internal static bool hasAnyBindingInitializers(BindingPattern bindingPattern)
    {
        foreach (var elem in bindingPattern.Elements.Nodes)
        {
            if (!AstUtil.IsBindingElement(elem))
            {
                continue;
            }
            var e = elem.AsBindingElement();
            if (e.Initializer != null)
            {
                return true;
            }
            if (e.Name() != null && AstUtil.IsBindingPattern(e.Name()) && hasAnyBindingInitializers(e.Name().AsBindingPattern()))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool canTransformCjsRequireToImport(Node decl)
    {
        var name = decl.Name();
        if (!AstUtil.IsObjectBindingPattern(name))
        {
            return true;
        }
        foreach (var elem in name.AsBindingPattern().Elements.Nodes)
        {
            if (!isCjsRequireImportableBinding(elem))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool isCjsRequireImportableBinding(Node elem)
    {
        var propertyName = elem.PropertyName();
        return AstUtil.IsIdentifier(elem.Name()) && elem.AsBindingElement().DotDotDotToken == null && (propertyName == null || !AstUtil.IsDynamicName(propertyName));
    }
}

public sealed partial class DeclarationTransformer
{
    internal Node transformCjsRequireVariableDeclaration(VariableDeclaration input)
    {
        var specifier = rewriteModuleSpecifier(input.AsNode(), input.Initializer.AsCallExpression().Arguments.Nodes[0]);
        if (AstUtil.IsIdentifier(input.Name()))
        {
            // `const x = require("something")` -> `import x = require("something")`
            return Factory().NewImportEqualsDeclaration(null, false, input.Name(), Factory().NewExternalModuleReference(specifier));
        }
        else if (AstUtil.IsArrayBindingPattern(input.Name()))
        {
            // TODO: Is this actually reachable? should we error on this?
            return null;
        }
        else
        { // object binding pattern

            // `const {x, y: z} = require("something")` -> `import {x, y as z} from "something"`
            var b = input.Name().AsBindingPattern();
            var importsAllBindings = canTransformCjsRequireToImport(input.AsNode());
            var importSpecifiers = new List<Node>();
            foreach (var elem in b.Elements.Nodes)
            {
                if (!AstUtil.IsIdentifier(elem.Name()))
                {
                    continue; // nested destructuring, bail
                }
                if (!importsAllBindings && !isCjsRequireImportableBinding(elem))
                {
                    continue; // declared as a variable by transformVariableDeclaration
                }
                var propertyName = elem.PropertyName();
                if (propertyName != null && !AstUtil.IsIdentifier(propertyName) && !AstUtil.IsStringLiteral(propertyName))
                {
                    // numeric and literal computed keys aren't valid import names, so normalize them to an identifier or string
                    var text = AstUtil.GetPropertyNameForPropertyNameNode(propertyName);
                    if (AstUtil.IsComputedPropertyName(propertyName) && AstUtil.IsSignedNumericLiteral(propertyName.Expression()))
                    {
                        // the property key is the string form of the number, so `[-0]` names property "0"
                        text = JsNumUtil.FromString(text).String();
                    }
                    if (ScannerUtil.IsIdentifierText(text, LanguageVariant.Standard))
                    {
                        propertyName = Factory().NewIdentifier(text);
                    }
                    else
                    {
                        propertyName = Factory().NewStringLiteral(text, TokenFlags.None);
                    }
                }
                importSpecifiers.Add(Factory().NewImportSpecifier(false, propertyName, elem.Name()));
            }
            if (!importsAllBindings && importSpecifiers.Count == 0)
            {
                return null;
            }
            return Factory().NewImportDeclaration(
                null,
                Factory().NewImportClause(
                    Kind.Unknown,
                    null,
                    Factory().NewNamedImports(Factory().NewNodeList(importSpecifiers.ToArray()))),
                specifier,
                null);
        }
    }

    internal Node recreateBindingPattern(BindingPattern input)
    {
        return recreateBindingElements(input.Elements.Nodes);
    }

    internal Node recreateBindingElements(ReadOnlySpan<Node> elements)
    {
        List<Node> results = null;
        foreach (var elem in elements)
        {
            var result = recreateBindingElement(elem.AsBindingElement());
            if (result == null)
            {
                continue;
            }
            results ??= new List<Node>();
            if (result.Kind == Kind.SyntaxList)
            {
                results.AddRange(result.AsSyntaxList().Children);
            }
            else
            {
                results.Add(result);
            }
        }
        if (results == null || results.Count == 0)
        {
            return null;
        }
        if (results.Count == 1)
        {
            return results[0];
        }
        return Factory().NewSyntaxList(results.ToArray());
    }

    internal Node recreateBindingElement(BindingElement e)
    {
        if (e.Name() == null)
        {
            return null;
        }
        if (!getBindingNameVisible(resolver, e.AsNode()))
        {
            return null;
        }
        if (AstUtil.IsBindingPattern(e.Name()))
        {
            return recreateBindingPattern(e.Name().AsBindingPattern());
        }
        return Factory().NewVariableDeclaration(
            e.Name(),
            null,
            ensureType(e.AsNode(), false),
            null); // TODO: possible strada bug - not emitting const initialized binding pattern elements?
    }

    internal Node transformIndexSignatureDeclaration(IndexSignatureDeclaration input)
    {
        var t = Visitor().Visit(input.Type);
        if (t == null)
        {
            t = Factory().NewKeywordTypeNode(Kind.AnyKeyword);
        }
        return Factory().UpdateIndexSignatureDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            updateParamList(input.AsNode(), input.Parameters),
            t);
    }

    internal Node transformCallSignatureDeclaration(CallSignatureDeclaration input)
    {
        return Factory().UpdateCallSignatureDeclaration(
            input,
            ensureTypeParams(input.AsNode(), input.TypeParameters),
            updateParamList(input.AsNode(), input.Parameters),
            ensureType(input.AsNode(), false));
    }

    internal Node transformPropertySignatureDeclaration(PropertySignatureDeclaration input)
    {
        if (AstUtil.IsPrivateIdentifier(input.Name()))
        {
            return null;
        }
        var result = Factory().UpdatePropertySignatureDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            input.Name(),
            input.PostfixToken,
            ensureType(input.AsNode(), false),
            ensureNoInitializer(input.AsNode())); // TODO: possible strada bug (fixed here) - const property signatures never initialized
        preservePartialJsDoc(result, input.AsNode());
        return result;
    }

    internal Node transformPropertyDeclaration(PropertyDeclaration input)
    {
        if (AstUtil.IsPrivateIdentifier(input.Name()))
        {
            return null;
        }
        // Remove definite assignment assertion (!) from declaration files
        var postfixToken = input.PostfixToken;
        if (postfixToken != null && postfixToken.Kind == Kind.ExclamationToken)
        {
            postfixToken = null;
        }
        return Factory().UpdatePropertyDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            input.Name(),
            postfixToken,
            ensureType(input.AsNode(), false),
            ensureNoInitializer(input.AsNode()));
    }

    internal Node transformSetAccessorDeclaration(SetAccessorDeclaration input)
    {
        if (AstUtil.IsPrivateIdentifier(input.Name()))
        {
            return null;
        }

        return Factory().UpdateSetAccessorDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            input.Name(),
            null, // accessors shouldn't have type params
            updateAccessorParamList(input.AsNode(), resolver.GetEffectiveDeclarationFlags(EmitContext().ParseNode(input.AsNode()), ModifierFlags.Private) != 0),
            null,
            null,
            null);
    }

    internal Node transformGetAccesorDeclaration(GetAccessorDeclaration input)
    {
        if (AstUtil.IsPrivateIdentifier(input.Name()))
        {
            return null;
        }
        return Factory().UpdateGetAccessorDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            input.Name(),
            null, // accessors shouldn't have type params
            updateAccessorParamList(input.AsNode(), resolver.GetEffectiveDeclarationFlags(EmitContext().ParseNode(input.AsNode()), ModifierFlags.Private) != 0),
            ensureType(input.AsNode(), false),
            null,
            null);
    }

    internal NodeList updateAccessorParamList(Node input, bool isPrivate)
    {
        var newParams = new List<Node>();
        if (!isPrivate)
        {
            var thisParam = AstUtil.GetThisParameter(input);
            if (thisParam != null)
            {
                newParams.Add(ensureParameter(thisParam.AsParameterDeclaration()));
            }
        }
        if (AstUtil.IsSetAccessorDeclaration(input))
        {
            Node valueParam = null;
            if (!isPrivate)
            {
                if (newParams.Count == 1 && input.AsSetAccessorDeclaration().Parameters.Nodes.Length >= 2)
                {
                    valueParam = ensureParameter(input.AsSetAccessorDeclaration().Parameters.Nodes[1].AsParameterDeclaration());
                }
                else if (newParams.Count == 0 && input.AsSetAccessorDeclaration().Parameters.Nodes.Length >= 1)
                {
                    valueParam = ensureParameter(input.AsSetAccessorDeclaration().Parameters.Nodes[0].AsParameterDeclaration());
                }
            }
            if (valueParam == null)
            {
                // When synthesizing a missing value parameter, emit `value: any` for non-private accessors to match TypeScript's declaration emit behavior.
                Node t = null;
                if (!isPrivate)
                {
                    t = Factory().NewKeywordTypeNode(Kind.AnyKeyword);
                }
                valueParam = Factory().NewParameterDeclaration(
                    null,
                    null,
                    Factory().NewIdentifier("value"),
                    null,
                    t,
                    null);
            }
            newParams.Add(valueParam);
        }
        return Factory().NewNodeList(newParams.ToArray());
    }

    internal Node transformConstructorDeclaration(ConstructorDeclaration input)
    {
        // A constructor declaration may not have a type annotation
        return Factory().UpdateConstructorDeclaration(
            input,
            ensureModifiers(input.AsNode()),
            null, // no type params
            updateParamList(input.AsNode(), input.Parameters),
            null, // no return type
            null,
            null);
    }

    internal Node transformConstructSignatureDeclaration(ConstructSignatureDeclaration input)
    {
        return Factory().UpdateConstructSignatureDeclaration(
            input,
            ensureTypeParams(input.AsNode(), input.TypeParameters),
            updateParamList(input.AsNode(), input.Parameters),
            ensureType(input.AsNode(), false));
    }

    internal Node omitPrivateMethodType(Node input)
    {
        if (input.Symbol() != null && input.Symbol().Declarations().Length > 0 && input.Symbol().Declarations()[0] != input)
        {
            return null;
        }
        Node result;
        if (AstUtil.IsMethodSignatureDeclaration(input))
        {
            result = Factory().NewPropertySignatureDeclaration(
                ensureModifiers(input),
                input.Name(),
                null, /*postfixToken*/
                null, /*typeNode*/
                null); /*initializer*/
        }
        else
        {
            result = Factory().NewPropertyDeclaration(
                ensureModifiers(input),
                input.Name(),
                null, /*postfixToken*/
                null, /*typeNode*/
                null); /*initializer*/
        }
        preserveJsDoc(result, input);
        return result;
    }

    internal Node transformMethodSignatureDeclaration(MethodSignatureDeclaration input)
    {
        if (resolver.GetEffectiveDeclarationFlags(EmitContext().ParseNode(input.AsNode()), ModifierFlags.Private) != 0)
        {
            return omitPrivateMethodType(input.AsNode());
        }
        else if (AstUtil.IsPrivateIdentifier(input.Name()))
        {
            return null;
        }
        else
        {
            return Factory().UpdateMethodSignatureDeclaration(
                input,
                ensureModifiers(input.AsNode()),
                input.Name(),
                input.PostfixToken,
                ensureTypeParams(input.AsNode(), input.TypeParameters),
                updateParamList(input.AsNode(), input.Parameters),
                ensureType(input.AsNode(), false));
        }
    }

    internal Node transformMethodDeclaration(MethodDeclaration input)
    {
        if (resolver.GetEffectiveDeclarationFlags(EmitContext().ParseNode(input.AsNode()), ModifierFlags.Private) != 0)
        {
            return omitPrivateMethodType(input.AsNode());
        }
        else if (AstUtil.IsPrivateIdentifier(input.Name()))
        {
            return null;
        }
        else
        {
            return Factory().UpdateMethodDeclaration(
                input,
                ensureModifiers(input.AsNode()),
                null,
                input.Name(),
                input.PostfixToken,
                ensureTypeParams(input.AsNode(), input.TypeParameters),
                updateParamList(input.AsNode(), input.Parameters),
                ensureType(input.AsNode(), false),
                null,
                null);
        }
    }

    internal Node visitDeclarationStatements(Node input)
    {
        if (shouldStripInternal(input))
        {
            return null;
        }
        switch (input.Kind)
        {
            case Kind.ExportDeclaration:
                if (AstUtil.IsSourceFile(input.Parent))
                {
                    resultHasExternalModuleIndicator = true;
                }
                resultHasScopeMarker = true;
                // Rewrite external module names if necessary
                return Factory().UpdateExportDeclaration(
                    input.AsExportDeclaration(),
                    input.Modifiers(),
                    input.IsTypeOnly(),
                    input.AsExportDeclaration().ExportClause,
                    rewriteModuleSpecifier(input, input.ModuleSpecifier()),
                    input.AsExportDeclaration().Attributes);
            case Kind.ExportAssignment:
                return transformExportAssignment(input, input, input.Expression(), input.AsExportAssignment().IsExportEquals);
            default:
                var id = AstUtil.GetNodeId(EmitContext().MostOriginal(input));
                if (!lateStatementReplacementMap.TryGetValue(id, out var existing) || existing == null)
                {
                    // Don't actually transform yet; just leave as original node - will be elided/swapped by late pass
                    lateStatementReplacementMap[id] = transformTopLevelDeclaration(input);
                }
                return input;
        }
    }

    internal Node tryGetNameOfAssignedExpression(Node unwrapped)
    {
        Node nameNode = null;
        var nameText = "";
        if (!AstUtil.IsPropertyAccessExpression(unwrapped) && unwrapped.Name() != null)
        {
            nameText = unwrapped.Name().Text();
        }
        else if (AstUtil.IsIdentifier(unwrapped))
        {
            nameText = unwrapped.Text();
        }
        if (nameText != "" && nameText != "default")
        {
            if (resolver.IsNameResolvable(enclosingDeclaration, nameText))
            {
                // create a unique name that shares the same text as its' base
                nameNode = Factory().NewUniqueNameEx(nameText, new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
            }
            else
            {
                // use the node's name as-is, since it's not otherwise in-scope
                nameNode = Factory().NewIdentifier(nameText);
            }
        }
        return nameNode;
    }

    internal Node getNameOfExportedAssignedExpression(Node unwrapped, bool isExportEquals)
    {
        var nameNode = tryGetNameOfAssignedExpression(unwrapped);
        if (nameNode == null)
        {
            // fallback to a default name
            if (isExportEquals && AstUtil.IsSourceFileJS(state.currentSourceFile))
            {
                // only JS files prefer to use `_exports` for export assignments - TS has always used `_default` for both `export=` and `export default`
                nameNode = Factory().NewUniqueNameEx("_exports", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
            }
            else
            {
                nameNode = Factory().NewUniqueNameEx("_default", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
            }
        }
        cjsExportAssignmentName = nameNode;
        return nameNode;
    }

    internal Node transformExportAssignment(Node input, Node assignment, Node expression, bool isExportEquals)
    {
        if (AstUtil.IsSourceFile(input.Parent))
        {
            resultHasExternalModuleIndicator = true;
        }
        resultHasScopeMarker = true;
        if (AstUtil.IsIdentifier(expression) && (AstUtil.IsSourceFile(input.Parent) || AstUtil.IsModuleBlock(input.Parent)))
        {
            var exportAssignment = Factory().NewExportAssignment(null, isExportEquals, null, expression);
            EmitContext().AssignSourceMapRange(exportAssignment, input);
            preserveJsDoc(exportAssignment, input);
            return exportAssignment;
        }

        state.diagnosticContext = customDiagnosticContext(_ => new SymbolAccessibilityDiagnostic
        {
            diagnosticMessage = Diagnostics.Default_export_of_the_module_has_or_is_using_private_name_0,
            errorNode = input,
        });
        tracker.PushErrorFallbackNode(assignment);

        // Check if the expression is a class expression - emit as a class declaration + export assignment
        var unwrapped = AstUtil.SkipOuterExpressions(expression, OuterExpressionKinds.OEKExpressionTypePassthrough);
        var newId = getNameOfExportedAssignedExpression(unwrapped, isExportEquals);
        if (AstUtil.IsClassExpression(unwrapped))
        {
            var mods = new List<Node>();
            if (needsDeclare)
            {
                mods.Add(Factory().NewModifier(Kind.DeclareKeyword));
            }
            var classDecl = transformClassExpressionToDeclaration(unwrapped, newId, Factory().NewModifierList(mods.ToArray()));
            tracker.PopErrorFallbackNode();
            preserveJsDoc(classDecl, input);
            // Reuse the same name node for the export so unique names resolve consistently
            var exportAssignment = Factory().NewExportAssignment(null, isExportEquals, null, newId);
            EmitContext().AssignSourceMapRange(exportAssignment, input);
            removeAllComments(exportAssignment);
            return Factory().NewSyntaxList([exportAssignment, classDecl]);
        }
        else if (AstUtil.IsFunctionLike(unwrapped))
        {
            // Promote function or arrow function expressions to a function declaration
            var mods = new List<Node>();
            if (needsDeclare)
            {
                mods.Add(Factory().NewModifier(Kind.DeclareKeyword));
            }
            var fullSignatureType = assignment.Type();
            var funcDecl = transformFunctionLikeToDeclaration(unwrapped, newId, Factory().NewModifierList(mods.ToArray()), fullSignatureType);
            tracker.PopErrorFallbackNode();
            preserveJsDoc(funcDecl, input);
            // Reuse the same name node for the export so unique names resolve consistently
            var exportAssignment = Factory().NewExportAssignment(null, isExportEquals, null, newId);
            EmitContext().AssignSourceMapRange(exportAssignment, input);
            removeAllComments(exportAssignment);
            return Factory().NewSyntaxList([exportAssignment, funcDecl]);
        }

        // expression is non-identifier, create _default typed variable to reference
        cjsExportAssignmentName = newId;
        Node type_ = null;
        Node initializer = null;
        if (AstUtil.IsPrimitiveLiteralValue(unwrapParenthesizedExpression(expression), true))
        {
            initializer = resolver.CreateLiteralConstValue(EmitContext().ParseNode(assignment), tracker);
        }
        if (initializer == null)
        {
            type_ = ensureType(assignment, false);
        }
        var varDecl = Factory().NewVariableDeclaration(newId, null, type_, initializer);
        tracker.PopErrorFallbackNode();
        ModifierList modList;
        if (needsDeclare)
        {
            modList = Factory().NewModifierList([Factory().NewModifier(Kind.DeclareKeyword)]);
        }
        else
        {
            modList = Factory().NewModifierList([]);
        }
        var statement = Factory().NewVariableStatement(modList, Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), NodeFlags.Const));
        var exportAssignment2 = Factory().NewExportAssignment(null, isExportEquals, null, newId);
        EmitContext().AssignSourceMapRange(exportAssignment2, input);
        // Remove comments from the export declaration and copy them onto the synthetic _default declaration
        preserveJsDoc(statement, input);
        return Factory().NewSyntaxList([statement, exportAssignment2]);
    }

    internal Node transformFunctionLikeToDeclaration(Node unwrapped, Node funcName, ModifierList mods, Node fullSignatureType)
    {
        var d = unwrapped.FunctionLikeData();
        var sig = d.FullSignature;
        if (sig == null)
        {
            sig = fullSignatureType;
        }
        if (sig == null)
        {
            return Factory().NewFunctionDeclaration(
                mods,
                null,
                funcName,
                ensureTypeParams(unwrapped, d.TypeParameters),
                updateParamList(unwrapped, d.Parameters),
                ensureType(unwrapped, false),
                Visitor().VisitNode(sig),
                null);
        }
        else
        {
            // If a full signature type node is present, emit as a variable statement to reuse it
            return Factory().NewVariableStatement(
                mods,
                Factory().NewVariableDeclarationList(Factory().NewNodeList([Factory().NewVariableDeclaration(funcName, null, Visitor().VisitNode(sig), null)]), NodeFlags.Const));
        }
    }

    internal Node transformBinaryExpressionToExportDeclaration(Node input, Node name)
    {
        var propertyName = input.AsBinaryExpression().Right;

        // track alias target so referenced declarations are included in the output
        tracker.handleSymbolAccessibilityError(resolver.IsEntityNameVisible(propertyName, enclosingDeclaration));

        if (AstUtil.IsIdentifier(name) && propertyName.Text() == name.Text())
        {
            propertyName = null;
        }

        return Factory().NewExportDeclaration(
            null,
            false,
            Factory().NewNamedExports(Factory().NewNodeList([Factory().NewExportSpecifier(false, propertyName, name)])),
            null,
            null);
    }

    internal Node transformCommonJSExport(Node input, Node name)
    {
        var res = transformCommonJSExportWorker(input, name);
        if (res == null)
        {
            return res;
        }
        return wrapInCJSExportNamespace(res);
    }

    internal Node transformCommonJSExportWorker(Node input, Node name)
    {
        var nameText = "";
        if (AstUtil.IsIdentifier(name) || AstUtil.IsStringLiteral(name))
        {
            nameText = name.Text();
        }
        if (witnessedCjsExports.Contains(nameText) && nameText != "")
        {
            return null; // Already emitted this export name
        }
        witnessedCjsExports.Add(nameText);
        resultHasExternalModuleIndicator = true;
        resultHasScopeMarker = true;
        // only transform cjs exports to shorthand at the top-level of a source file, otherwise we uniformly emit nested exports with a type annotation
        if (isCommonJSAliasExport(input) && AstUtil.IsExpressionStatement(input.Parent) && AstUtil.IsSourceFile(input.Parent.Parent))
        {
            // export { name }
            // export { source as name }
            return transformBinaryExpressionToExportDeclaration(input, name);
        }

        // Check if the RHS is a class expression - emit as a class declaration instead of a typed variable
        if (AstUtil.IsBinaryExpression(input))
        {
            var rhs = unwrapParenthesizedExpression(input.AsBinaryExpression().Right);
            if (AstUtil.IsClassExpression(rhs))
            {
                var ce = rhs.AsClassExpression();
                var classExprName = ce.Name();
                var hasExprName = classExprName != null && classExprName.Text().Length > 0;

                if (hasExprName)
                {
                    // Set up TrackSymbol watch to detect if the class expression's own
                    // symbol is referenced during member type serialization.
                    tracker.watchedClassSymbol = rhs.Symbol();
                    tracker.classSymbolTracked = false;
                    try
                    {
                        // Serialize class members using the class expression name, which
                        // triggers TrackSymbol for any self-referential member types.
                        var className = Factory().NewIdentifier(classExprName.Text());
                        Node[] classMods = [Factory().NewModifier(Kind.ExportKeyword)];
                        var classDecl = transformClassExpressionToDeclaration(rhs, className, Factory().NewModifierList(classMods));
                        preserveJsDoc(classDecl, input);

                        // Determine if namespace isolation is needed:
                        // - The class expression name differs from the export name, OR
                        // - The class's own symbol was used in a member's serialized type
                        var namesDiffer = !AstUtil.IsIdentifier(name) || classExprName.Text() != name.Text();
                        var needsIsolation = namesDiffer || tracker.classSymbolTracked;

                        if (needsIsolation)
                        {
                            var nsName = Factory().NewUniqueNameEx("_ns", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
                            var nsMods = new List<Node>();
                            if (needsDeclare)
                            {
                                nsMods.Add(Factory().NewModifier(Kind.DeclareKeyword));
                            }
                            var nsDecl = Factory().NewModuleDeclaration(
                                Factory().NewModifierList(nsMods.ToArray()),
                                Kind.NamespaceKeyword,
                                nsName,
                                null,
                                Factory().NewModuleBlock(Factory().NewNodeList([classDecl])));

                            var aliasBase = "_exported";
                            var nameText2 = name.Text();
                            if (AstUtil.IsIdentifier(name) && ScannerUtil.IsIdentifierText("_" + nameText2, LanguageVariant.Standard))
                            {
                                aliasBase = "_" + nameText2;
                            }
                            var importAlias = Factory().NewUniqueNameEx(aliasBase, new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
                            var qualifiedName = Factory().NewQualifiedName(nsName, className);
                            var importDecl = Factory().NewImportEqualsDeclaration(null, false, importAlias, qualifiedName);

                            var exportSpecifier = Factory().NewExportSpecifier(false, importAlias, name);
                            var exportDecl = Factory().NewExportDeclaration(null, false, Factory().NewNamedExports(Factory().NewNodeList([exportSpecifier])), null, null);
                            removeAllComments(exportDecl);

                            return Factory().NewSyntaxList([nsDecl, importDecl, exportDecl]);
                        }

                        // No isolation needed: names match and no self-references.
                        // Update modifiers to include declare if needed.
                        var mods = new List<Node>();
                        mods.Add(Factory().NewModifier(Kind.ExportKeyword));
                        if (needsDeclare)
                        {
                            mods.Add(Factory().NewModifier(Kind.DeclareKeyword));
                        }
                        classDecl = Factory().UpdateClassDeclaration(
                            classDecl.AsClassDeclaration(),
                            Factory().NewModifierList(mods.ToArray()),
                            classDecl.AsClassDeclaration().Name(),
                            classDecl.AsClassDeclaration().TypeParameters,
                            classDecl.AsClassDeclaration().HeritageClauses,
                            classDecl.AsClassDeclaration().Members);
                        return classDecl;
                    }
                    finally
                    {
                        tracker.watchedClassSymbol = null;
                        tracker.classSymbolTracked = false;
                    }
                }
                var mods2 = new List<Node>();
                mods2.Add(Factory().NewModifier(Kind.ExportKeyword));
                if (needsDeclare)
                {
                    mods2.Add(Factory().NewModifier(Kind.DeclareKeyword));
                }
                var className2 = name;
                if (!AstUtil.IsIdentifier(className2))
                {
                    className2 = Factory().NewUniqueNameEx("_class", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
                }
                var classDecl2 = transformClassExpressionToDeclaration(rhs, className2, Factory().NewModifierList(mods2.ToArray()));
                preserveJsDoc(classDecl2, input);
                if (!AstUtil.IsIdentifier(name))
                {
                    // Non-identifier name: emit class declaration + named export
                    var exportDecl = Factory().NewExportDeclaration(null, false, Factory().NewNamedExports(Factory().NewNodeList([Factory().NewExportSpecifier(false, className2, name)])), null, null);
                    removeAllComments(exportDecl);
                    return Factory().NewSyntaxList([classDecl2, exportDecl]);
                }
                return classDecl2;
            }
        }

        if (AstUtil.IsIdentifier(name))
        {
            if (name.Text() == "default")
            {
                // const _default: Type; export default _default;
                var newId = Factory().NewUniqueNameEx("_default", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
                state.diagnosticContext = customDiagnosticContext(_ => new SymbolAccessibilityDiagnostic
                {
                    diagnosticMessage = Diagnostics.Default_export_of_the_module_has_or_is_using_private_name_0,
                    errorNode = input,
                });
                tracker.PushErrorFallbackNode(input);
                var type_ = ensureType(input, false);
                var varDecl = Factory().NewVariableDeclaration(newId, null, type_, null);
                tracker.PopErrorFallbackNode();
                ModifierList modList;
                if (needsDeclare)
                {
                    modList = Factory().NewModifierList([Factory().NewModifier(Kind.DeclareKeyword)]);
                }
                else
                {
                    modList = Factory().NewModifierList([]);
                }
                var statement = Factory().NewVariableStatement(modList, Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), NodeFlags.Const));

                var assignment = Factory().NewExportAssignment(input.Modifiers(), false, null, newId);
                // Remove comments from the export declaration and copy them onto the synthetic _default declaration
                preserveJsDoc(statement, input);
                removeAllComments(assignment);
                return Factory().NewSyntaxList([statement, assignment]);
            }
            else if (resolver.GetReferencedValueDeclaration(name) == input || resolver.GetReferencedValueDeclaration(name) == null)
            {
                // only inline to a export var if the `name` lookup points at this assignment or nothing - if it points at something else, we must use a temp name
                // export var name: Type
                tracker.PushErrorFallbackNode(input);
                var type_ = ensureType(input, false);
                var varDecl = Factory().NewVariableDeclaration(name, null, type_, null);
                tracker.PopErrorFallbackNode();
                ModifierList modList;
                if (needsDeclare)
                {
                    modList = Factory().NewModifierList([Factory().NewModifier(Kind.ExportKeyword), Factory().NewModifier(Kind.DeclareKeyword)]);
                }
                else
                {
                    modList = Factory().NewModifierList([Factory().NewModifier(Kind.ExportKeyword)]);
                }
                return Factory().NewVariableStatement(modList, Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), NodeFlags.None));
            }
        }
        {
            // const _exported: Type; export {_exported as "name"};
            var newId = Factory().NewUniqueNameEx("_exported", new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.Optimistic });
            state.diagnosticContext = customDiagnosticContext(_ => new SymbolAccessibilityDiagnostic
            {
                diagnosticMessage = Diagnostics.Default_export_of_the_module_has_or_is_using_private_name_0,
                errorNode = input,
            });
            tracker.PushErrorFallbackNode(input);
            var type_ = ensureType(input, false);
            var varDecl = Factory().NewVariableDeclaration(newId, null, type_, null);
            tracker.PopErrorFallbackNode();
            ModifierList modList;
            if (needsDeclare)
            {
                modList = Factory().NewModifierList([Factory().NewModifier(Kind.DeclareKeyword)]);
            }
            else
            {
                modList = Factory().NewModifierList([]);
            }
            var statement = Factory().NewVariableStatement(modList, Factory().NewVariableDeclarationList(Factory().NewNodeList([varDecl]), NodeFlags.Const));

            var assignment = Factory().NewExportDeclaration(null, false, Factory().NewNamedExports(Factory().NewNodeList([Factory().NewExportSpecifier(false, newId, name)])), null, null);
            // Remove comments from the export declaration and copy them onto the synthetic _default declaration
            preserveJsDoc(statement, input);
            removeAllComments(assignment);
            return Factory().NewSyntaxList([statement, assignment]);
        }
    }

    internal Node wrapInCJSExportNamespace(Node content)
    {
        if (cjsExportAssignmentName == null)
        {
            return content;
        }
        // Reuse the same name node so unique names resolve consistently with the class/export
        var nsName = cjsExportAssignmentName;
        Node[] members;
        if (content.Kind == Kind.SyntaxList)
        {
            members = content.AsSyntaxList().Children;
        }
        else
        {
            members = [content];
        }
        var nsMods = new List<Node>();
        if (needsDeclare)
        {
            nsMods.Add(Factory().NewModifier(Kind.DeclareKeyword));
        }
        (members, _) = declareStrippingVisitor.VisitSlice(members);
        return Factory().NewModuleDeclaration(
            Factory().NewModifierList(nsMods.ToArray()),
            Kind.NamespaceKeyword,
            nsName,
            null,
            Factory().NewModuleBlock(Factory().NewNodeList(members)));
    }
}

public static partial class DeclarationsUtil
{
    internal static bool isCommonJSAliasExport(Node node)
    {
        if (AstUtil.IsBinaryExpression(node) && AstUtil.IsIdentifier(node.AsBinaryExpression().Right))
        {
            var symbol = node.Symbol();
            if (symbol != null && symbol.Declarations().Length == 1)
            {
                return true;
            }
        }
        return false;
    }
}

public sealed partial class DeclarationTransformer
{
    /// <summary>
    /// transformClassExpressionToDeclaration converts a class expression into a class declaration
    /// for use in CJS export declarations (e.g., exports.K = class K {} or module.exports = class Thing {}).
    /// This delegates to the shared buildClassMembers helper to stay in sync with transformClassDeclaration.
    /// </summary>
    internal Node transformClassExpressionToDeclaration(Node classExpr, Node className, ModifierList modifiers)
    {
        var previousEnclosingDeclaration = enclosingDeclaration;
        enclosingDeclaration = classExpr;
        var previousInClassExpressionDeclaration = inClassExpressionDeclaration;
        inClassExpressionDeclaration = true;
        try
        {
            Node[] extraMembers = null;
            if (AstUtil.IsInJSFile(classExpr))
            {
                extraMembers = collectThisPropertyAssignments(classExpr);
            }
            var members = buildClassMembers(classExpr, extraMembers);
            var typeParameters = ensureTypeParams(classExpr, classExpr.AsClassExpression().TypeParameters);
            var heritageClauses = Visitor().VisitNodes(classExpr.AsClassExpression().HeritageClauses);

            return Factory().NewClassDeclaration(
                modifiers,
                className,
                typeParameters,
                heritageClauses,
                members);
        }
        finally
        {
            enclosingDeclaration = previousEnclosingDeclaration;
            inClassExpressionDeclaration = previousInClassExpressionDeclaration;
        }
    }

    internal Node rewriteModuleSpecifier(Node parent, Node input)
    {
        if (input == null)
        {
            return null;
        }
        resultHasExternalModuleIndicator = resultHasExternalModuleIndicator || (parent.Kind != Kind.ModuleDeclaration && parent.Kind != Kind.ImportType);
        if (AstUtil.IsStringLiteral(input) && compilerOptions.RewriteRelativeImportExtensions.IsTrue())
        {
            var specifier = TsPathUtil.ToModuleSpecifier(input.Text());
            var allRewrites = host.ContentMapperExtensionRewrites();
            var caseSensitivity = host.CaseSensitivity();
            var rewrites = ContentMapperUtil.RewritesForImport(allRewrites, state.currentSourceFile.FileName(), specifier, host.ContentMapperExtensionForFileName, caseSensitivity);
            if (!specifier.ShouldRewriteExtension(rewrites, caseSensitivity))
            {
                return input;
            }
            var (rewritten, ok) = specifier.RewriteExtension(rewrites, caseSensitivity);
            if (ok)
            {
                var result = Factory().NewStringLiteral(rewritten.AsString(), input.AsStringLiteral().TokenFlags);
                EmitContext().SetOriginal(result, input);
                EmitContext().AssignCommentAndSourceMapRanges(result, input);
                return result;
            }
        }
        return input;
    }

    internal void preserveJsDoc(Node updated, Node original)
    {
        // Copy comment range from original to updated node so JSDoc comments are preserved
        EmitContext().AssignCommentRange(updated, original);
    }

    internal void preservePartialJsDoc(Node updated, Node original)
    {
        if ((original.Flags & NodeFlags.Reparsed) == 0)
        {
            return;
        }
        var jsdoc = CoreUtil.FirstOrNil<Node>(original.EagerJSDoc(AstUtil.GetSourceFileOfNode(original)));
        if (jsdoc == null)
        {
            return;
        }
        var description = ScannerUtil.GetTextOfJSDocComment(jsdoc.AsJSDoc().Comment);
        if (description == "")
        {
            return;
        }
        var comment = "*\n * " + description.Replace("\n", "\n * ") + "\n ";
        EmitContext().AddSyntheticLeadingComment(updated, Kind.MultiLineCommentTrivia, comment, true /*hasTrailingNewLine*/);
    }

    internal void removeAllComments(Node node)
    {
        EmitContext().AddEmitFlags(node, EmitFlags.EFNoComments);
        // !!! TODO: Also remove synthetic trailing/leading comments added by transforms
        // emitNode.leadingComments = undefined;
        // emitNode.trailingComments = undefined;
    }

    internal Node ensureType(Node node, bool ignorePrivate)
    {
        if (!ignorePrivate && resolver.GetEffectiveDeclarationFlags(EmitContext().ParseNode(node), ModifierFlags.Private) != 0)
        {
            // Private nodes emit no types (except private parameter properties, whose parameter types are actually visible)
            return null;
        }

        if (shouldPrintWithInitializer(node))
        {
            // Literal const declarations will have an initializer ensured rather than a type
            return null;
        }

        // Should be removed createTypeOfDeclaration will actually now reuse the existing annotation so there is no real need to duplicate type walking
        // Left in for now to minimize diff during syntactic type node builder refactor
        if (!AstUtil.IsExportAssignment(node) && !AstUtil.IsBindingElement(node) && node.Type() != null && (!AstUtil.IsParameterDeclaration(node) || !resolver.RequiresAddingImplicitUndefined(node, null, enclosingDeclaration)))
        {
            if (state.currentSourceFile.IsJS())
            {
                // JS types have a heap of constructs we can't directly emit into .d.ts files; the node builder contains logic to remap those where possible, so we invoke it here
                // In strada we always built js declarations symbolically, so all js type nodes went through this postprocessing
                var jsFlags = declarationEmitNodeBuilderFlags;
                if (inClassExpressionDeclaration)
                {
                    jsFlags &= ~Flags.WriteClassExpressionAsTypeLiteral;
                }
                var res = resolver.TryJSTypeNodeToTypeNode(node.Type(), enclosingDeclaration, jsFlags, declarationEmitInternalNodeBuilderFlags, tracker);
                if (res != null)
                {
                    return res;
                }
                // otherwise, fall back to full serialization
            }
            else
            {
                return Visitor().Visit(node.Type());
            }
        }

        var oldErrorNameNode = state.errorNameNode;
        state.errorNameNode = node.Name();
        symbolAccessibilityDiagnosticContext oldDiag = default;
        if (!suppressNewDiagnosticContexts)
        {
            oldDiag = state.diagnosticContext;
            if (canProduceDiagnostics(node))
            {
                state.diagnosticContext = diagnosticContextForNode(node);
            }
        }
        Node typeNode = null;

        var flags = declarationEmitNodeBuilderFlags;
        if (inClassExpressionDeclaration)
        {
            flags &= ~Flags.WriteClassExpressionAsTypeLiteral;
        }
        if (AstUtil.HasInferredType(node))
        {
            typeNode = resolver.CreateTypeOfDeclaration(node, enclosingDeclaration, flags, declarationEmitInternalNodeBuilderFlags, tracker);
        }
        else if (AstUtil.IsFunctionLike(node))
        {
            typeNode = resolver.CreateReturnTypeOfSignatureDeclaration(node, enclosingDeclaration, flags, declarationEmitInternalNodeBuilderFlags, tracker);
        }
        else
        {
            Debug.AssertNever(node);
        }

        state.errorNameNode = oldErrorNameNode;
        if (!suppressNewDiagnosticContexts)
        {
            state.diagnosticContext = oldDiag;
        }
        if (typeNode == null)
        {
            return Factory().NewKeywordTypeNode(Kind.AnyKeyword);
        }
        return typeNode;
    }

    internal bool shouldPrintWithInitializer(Node node)
    {
        return canHaveLiteralInitializer(resolver, node) && node.Initializer() != null && resolver.IsLiteralConstDeclaration(EmitContext().MostOriginal(node));
    }

    internal void checkEntityNameVisibility(Node entityName, Node enclosingDeclaration)
    {
        var visibilityResult = resolver.IsEntityNameVisible(entityName, enclosingDeclaration);
        tracker.handleSymbolAccessibilityError(visibilityResult);
    }
}
