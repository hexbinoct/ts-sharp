// Ported from TypeScript v7.1.2: tsc/internal/ls/documenthighlights.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    public (DocumentHighlightsOrNull result, Exception err) ProvideDocumentHighlights(Context ctx, DocumentUri documentUri, Position documentPosition)
    {
        var result = provideDocumentHighlightsWorker(ctx, documentUri, documentPosition, []);
        // Extract highlights for the current file only.
        var documentHighlights = new List<DocumentHighlight>();
        var caseSensitivity = CaseSensitivity();
        var documentPath = documentUri.PathKey(caseSensitivity);
        foreach (var multiHighlight in result)
        {
            if (multiHighlight.Uri.PathKey(caseSensitivity) == documentPath)
            {
                documentHighlights.AddRange(multiHighlight.Highlights);
            }
        }
        return (documentHighlights.ToArray(), null);
    }

    public (MultiDocumentHighlightsOrNull result, Exception err) ProvideMultiDocumentHighlights(Context ctx, DocumentUri documentUri, Position documentPosition, DocumentUri[] filesToSearch) =>
        (provideDocumentHighlightsWorker(ctx, documentUri, documentPosition, filesToSearch), null);

    private MultiDocumentHighlight[] provideDocumentHighlightsWorker(Context ctx, DocumentUri documentUri, Position documentPosition, DocumentUri[] filesToSearch)
    {
        var (program, sourceFile) = getProgramAndFile(documentUri);
        var results = new List<List<MultiDocumentHighlight>>();
        foreach (var mapped in converters.FromLSPPositionForSourceFile(sourceFile, documentPosition, Feature.DocumentHighlights))
        {
            if (mapped.Fidelity.IsSingleSegment())
            {
                results.Add(provideDocumentHighlightsAtPosition(ctx, documentUri, mapped.Position, program, mapped.Script, filesToSearch));
            }
        }
        return combineMultiDocumentHighlights(results);
    }

    private List<MultiDocumentHighlight> provideDocumentHighlightsAtPosition(Context ctx, DocumentUri documentUri, int position, Program program, SourceFile sourceFile, DocumentUri[] filesToSearch)
    {
        var node = GetTouchingPropertyName(sourceFile, position);

        // Cheap JSX check before resolving files to search.
        if (node.Parent != null && (node.Parent.Kind == Kind.JsxClosingElement || node.Parent.Kind == Kind.JsxOpeningElement && node.Parent.TagName() == node))
        {
            var highlights = new List<DocumentHighlight>();
            if (IsJsxElement(node.Parent.Parent))
            {
                addHighlight(highlights, node.Parent.Parent.AsJsxElement().OpeningElement, sourceFile);
                addHighlight(highlights, node.Parent.Parent.AsJsxElement().ClosingElement, sourceFile);
            }
            return [new MultiDocumentHighlight { Uri = documentUri, Highlights = highlights.ToArray() }];
        }

        // Resolve the source files to search, deduplicating by file name.
        var sourceFiles = new List<SourceFile>();
        var seenFiles = new HashSet<RootedFilePath>(filesToSearch.Length);
        foreach (var uri in filesToSearch)
        {
            var fileName = uri.FileName();
            if (seenFiles.Add(fileName) && program.GetSourceFile(fileName) is { } file)
            {
                sourceFiles.Add(file);
            }
        }
        if (sourceFiles.Count == 0)
        {
            sourceFiles.Add(sourceFile);
        }

        var multiHighlights = getSemanticDocumentHighlights(ctx, position, node, program, sourceFiles.ToArray());
        if (multiHighlights.Count == 0)
        {
            // Fall back to syntactic highlights for the current file only.
            var syntacticHighlights = getSyntacticDocumentHighlights(node, sourceFile);
            if (syntacticHighlights.Count > 0)
            {
                multiHighlights.Add(new MultiDocumentHighlight { Uri = documentUri, Highlights = syntacticHighlights.ToArray() });
            }
        }
        return multiHighlights;
    }

    private static MultiDocumentHighlight[] combineMultiDocumentHighlights(List<List<MultiDocumentHighlight>> results)
    {
        var combined = new List<MultiDocumentHighlight>();
        var byURI = new Dictionary<DocumentUri, (List<DocumentHighlight> highlights, HashSet<Range> seen)>();
        foreach (var result in results)
        {
            foreach (var document in result)
            {
                if (!byURI.TryGetValue(document.Uri, out var combinedDocument))
                {
                    byURI.Add(document.Uri, combinedDocument = ([], []));
                    combined.Add(new MultiDocumentHighlight { Uri = document.Uri });
                }
                foreach (var highlight in document.Highlights)
                {
                    if (combinedDocument.seen.Add(highlight.Range))
                    {
                        combinedDocument.highlights.Add(highlight);
                    }
                }
            }
        }
        foreach (var document in combined)
        {
            document.Highlights = byURI[document.Uri].highlights.ToArray();
        }
        return combined.ToArray();
    }

    /// <summary>Never null.</summary>
    private List<MultiDocumentHighlight> getSemanticDocumentHighlights(Context ctx, int position, Node node, Program program, SourceFile[] sourceFiles)
    {
        var referenceEntries = getReferencedSymbolsForNode(ctx, position, node, program, sourceFiles, new refOptions { use = referenceUse.None });
        var result = new List<MultiDocumentHighlight>();
        if (referenceEntries == null)
        {
            return result;
        }

        // Group highlights by file
        var fileHighlights = new Dictionary<RootedFilePath, List<DocumentHighlight>>();
        foreach (var entry in referenceEntries)
        {
            foreach (var reference in entry.references)
            {
                var (fileName, highlight) = toDocumentHighlight(reference);
                if (highlight == null)
                {
                    continue;
                }
                if (!fileHighlights.TryGetValue(fileName, out var highlights))
                {
                    fileHighlights.Add(fileName, highlights = []);
                }
                highlights.Add(highlight);
            }
        }

        foreach (var file in sourceFiles)
        {
            var fileName = file.OriginalFileName();
            if (fileHighlights.TryGetValue(fileName, out var highlights))
            {
                result.Add(new MultiDocumentHighlight { Uri = LsConvUtil.FileNameToDocumentURI(fileName), Highlights = highlights.ToArray() });
            }
        }
        return result;
    }

    private (RootedFilePath fileName, DocumentHighlight highlight) toDocumentHighlight(ReferenceEntry entry)
    {
        entry = resolveEntry(entry);
        var fileName = entry.sourceFile.OriginalFileName();

        var (lspRange, ok) = getRangeOfEntryForFeature(entry, Feature.DocumentHighlights);
        if (!ok)
        {
            return (fileName, null);
        }

        // Determine write access for node references.
        bool isWrite = entry.kind != entryKind.Range && IsWriteAccessForReference(entry.node);
        return (fileName, new DocumentHighlight { Range = lspRange, Kind = isWrite ? DocumentHighlightKind.Write : DocumentHighlightKind.Read });
    }

    private List<DocumentHighlight> getSyntacticDocumentHighlights(Node node, SourceFile sourceFile)
    {
        switch (node.Kind)
        {
            case Kind.IfKeyword:
            case Kind.ElseKeyword:
                return IsIfStatement(node.Parent) ? getIfElseOccurrences(node.Parent.AsIfStatement(), sourceFile) : [];
            case Kind.ReturnKeyword:
                return useParent(node.Parent, IsReturnStatement, getReturnOccurrences, sourceFile);
            case Kind.ThrowKeyword:
                return useParent(node.Parent, IsThrowStatement, getThrowOccurrences, sourceFile);
            case Kind.TryKeyword:
            case Kind.CatchKeyword:
            case Kind.FinallyKeyword:
                return useParent(node.Kind == Kind.CatchKeyword ? node.Parent.Parent : node.Parent, IsTryStatement, getTryCatchFinallyOccurrences, sourceFile);
            case Kind.SwitchKeyword:
                return useParent(node.Parent, IsSwitchStatement, getSwitchCaseDefaultOccurrences, sourceFile);
            case Kind.CaseKeyword:
            case Kind.DefaultKeyword:
                return IsDefaultClause(node.Parent) || IsCaseClause(node.Parent)
                    ? useParent(node.Parent.Parent.Parent, IsSwitchStatement, getSwitchCaseDefaultOccurrences, sourceFile)
                    : [];
            case Kind.BreakKeyword:
            case Kind.ContinueKeyword:
                return useParent(node.Parent, IsBreakOrContinueStatement, getBreakOrContinueStatementOccurrences, sourceFile);
            case Kind.ForKeyword:
            case Kind.WhileKeyword:
            case Kind.DoKeyword:
                return useParent(node.Parent, static n => IsIterationStatement(n, true), getLoopBreakContinueOccurrences, sourceFile);
            case Kind.ConstructorKeyword:
                return getFromAllDeclarations(IsConstructorDeclaration, static kind => kind == Kind.ConstructorKeyword, node, sourceFile);
            case Kind.GetKeyword:
            case Kind.SetKeyword:
                return getFromAllDeclarations(IsAccessor, static kind => kind is Kind.GetKeyword or Kind.SetKeyword, node, sourceFile);
            case Kind.AwaitKeyword:
                return useParent(node.Parent, IsAwaitExpression, getAsyncAndAwaitOccurrences, sourceFile);
            case Kind.AsyncKeyword:
                return highlightSpans(getAsyncAndAwaitOccurrences(node, sourceFile), sourceFile);
            case Kind.YieldKeyword:
                return highlightSpans(getYieldOccurrences(node, sourceFile), sourceFile);
            case Kind.InKeyword:
            case Kind.OutKeyword:
                return [];
            default:
                return IsModifierKind(node.Kind) && (IsDeclaration(node.Parent) || IsVariableStatement(node.Parent))
                    ? highlightSpans(getModifierOccurrences(node.Kind, node.Parent), sourceFile)
                    : [];
        }
    }

    private List<DocumentHighlight> useParent(Node node, Func<Node, bool> nodeTest, Func<Node, SourceFile, List<Node>> getNodes, SourceFile sourceFile) =>
        nodeTest(node) ? highlightSpans(getNodes(node, sourceFile), sourceFile) : [];

    private List<DocumentHighlight> highlightSpans(List<Node> nodes, SourceFile sourceFile)
    {
        var highlights = new List<DocumentHighlight>(nodes.Count);
        foreach (var node in nodes)
        {
            addHighlight(highlights, node, sourceFile);
        }
        return highlights;
    }

    private void addHighlight(List<DocumentHighlight> highlights, Node node, SourceFile sourceFile)
    {
        if (node == null)
        {
            return;
        }
        var (lspRange, fidelity) = createLspRangeFromNodeForFeature(node, sourceFile, Feature.DocumentHighlights);
        if (!fidelity.IsNone())
        {
            highlights.Add(new DocumentHighlight { Range = lspRange, Kind = DocumentHighlightKind.Read });
        }
    }

    private List<DocumentHighlight> getFromAllDeclarations(Func<Node, bool> nodeTest, Func<Kind, bool> isKeyword, Node node, SourceFile sourceFile) =>
        useParent(node.Parent, nodeTest, (decl, sourceFile) =>
        {
            var symbolDecls = new List<Node>();
            foreach (var d in (CanHaveSymbol(decl) ? decl.Symbol()?.Declarations() : null) ?? [])
            {
                if (nodeTest(d) && getChildrenFromNonJSDocNode(d, sourceFile).Find(c => isKeyword(c.Kind)) is { } keyword)
                {
                    symbolDecls.Add(keyword);
                }
            }
            return symbolDecls;
        }, sourceFile);

    private List<DocumentHighlight> getIfElseOccurrences(IfStatement ifStatement, SourceFile sourceFile)
    {
        var keywords = getIfElseKeywords(ifStatement, sourceFile);
        var highlights = new List<DocumentHighlight>();

        // We'd like to highlight else/ifs together if they are only separated by whitespace
        // (i.e. the keywords are separated by no comments, no newlines).
        for (int i = 0; i < keywords.Count; i++)
        {
            if (keywords[i].Kind == Kind.ElseKeyword && i < keywords.Count - 1)
            {
                var elseKeyword = keywords[i];
                var ifKeyword = keywords[i + 1]; // this *should* always be an 'if' keyword.
                bool shouldCombine = true;

                // Avoid recalculating getStart() by iterating backwards.
                int ifTokenStart = ScannerUtil.GetTokenPosOfNode(ifKeyword, sourceFile, false);
                if (ifTokenStart < 0)
                {
                    ifTokenStart = ifKeyword.Pos();
                }
                for (int j = ifTokenStart - 1; j >= elseKeyword.End(); j--)
                {
                    // UTF16: Go tests each byte, so a character that is not ASCII is never white space here.
                    if (!(char.IsAscii(sourceFile.Text()[j]) && StringUtil.IsWhiteSpaceSingleLine(sourceFile.Text()[j])))
                    {
                        shouldCombine = false;
                        break;
                    }
                }
                if (shouldCombine)
                {
                    var (lspRange, fidelity) = createLspRangeFromBounds(ScannerUtil.SkipTrivia(sourceFile.Text(), elseKeyword.Pos()), ifKeyword.End(), sourceFile);
                    if (!fidelity.IsNone())
                    {
                        highlights.Add(new DocumentHighlight { Range = lspRange, Kind = DocumentHighlightKind.Read });
                    }
                    i++; // skip the next keyword
                    continue;
                }
            }
            // Ordinary case: just highlight the keyword.
            addHighlight(highlights, keywords[i], sourceFile);
        }
        return highlights;
    }
}

public static partial class LanguageServiceUtil
{
    internal static List<Node> getIfElseKeywords(IfStatement ifStatement, SourceFile sourceFile)
    {
        // We may be at an if statement like those in the range below:
        //
        //   ```
        //   if (...) {
        //   } else [|if (...) {}|]
        //   ````
        //
        // Traverse upwards through all parent if-statements linked by their else-branches.
        while (IsIfStatement(ifStatement.Parent))
        {
            // See if the parent's `else` is actually the current `if` statement.
            var parentingIf = ifStatement.Parent.AsIfStatement();
            if (parentingIf.ElseStatement != ifStatement)
            {
                break;
            }
            ifStatement = parentingIf;
        }

        var keywords = new List<Node>();

        // Traverse back down through the else branches, aggregating if/else keywords of if-statements.
        while (true)
        {
            var children = getChildrenFromNonJSDocNode(ifStatement, sourceFile);
            if (children.Count > 0 && children[0].Kind == Kind.IfKeyword)
            {
                keywords.Add(children[0]);
            }
            // Generally the 'else' keyword is second-to-last, so traverse backwards.
            addIfFound(keywords, children.FindLast(static c => c.Kind == Kind.ElseKeyword));
            if (ifStatement.ElseStatement == null || !IsIfStatement(ifStatement.ElseStatement))
            {
                break;
            }
            ifStatement = ifStatement.ElseStatement.AsIfStatement();
        }
        return keywords;
    }

    internal static void addIfFound(List<Node> keywords, Node keyword)
    {
        if (keyword != null)
        {
            keywords.Add(keyword);
        }
    }

    internal static void addReturnKeywords(List<Node> keywords, Node body, SourceFile sourceFile) =>
        ForEachReturnStatement(body, ret =>
        {
            addIfFound(keywords, FindChildOfKind(ret, Kind.ReturnKeyword, sourceFile));
            return false; // continue traversal
        });

    internal static void addThrowKeywords(List<Node> keywords, Node owner, SourceFile sourceFile)
    {
        var throwStatements = new List<Node>();
        aggregateOwnedThrowStatements(owner, throwStatements);
        foreach (var throwStatement in throwStatements)
        {
            addIfFound(keywords, FindChildOfKind(throwStatement, Kind.ThrowKeyword, sourceFile));
        }
    }

    internal static List<Node> getReturnOccurrences(Node node, SourceFile sourceFile)
    {
        var keywords = new List<Node>();
        if (FindAncestor(node.Parent, IsFunctionLike)?.Body() is { } body)
        {
            addReturnKeywords(keywords, body, sourceFile);

            // Get all throw statements not in a try block
            addThrowKeywords(keywords, body, sourceFile);
        }
        return keywords;
    }

    internal static void aggregateOwnedThrowStatements(Node node, List<Node> result)
    {
        if (IsThrowStatement(node))
        {
            result.Add(node);
        }
        else if (IsTryStatement(node))
        {
            // Exceptions thrown within a try block lacking a catch clause are "owned" in the current context.
            var statement = node.AsTryStatement();
            if ((statement.CatchClause ?? statement.TryBlock) is { } owned)
            {
                aggregateOwnedThrowStatements(owned, result);
            }
            if (statement.FinallyBlock != null)
            {
                aggregateOwnedThrowStatements(statement.FinallyBlock, result);
            }
        }
        // Do not cross function boundaries.
        else if (!IsFunctionLike(node))
        {
            var visitor = new throwStatementVisitor(result);
            node.ForEachChild(ref visitor);
        }
    }

    private readonly struct throwStatementVisitor(List<Node> result) : INodeVisitor
    {
        public bool Visit(Node child)
        {
            aggregateOwnedThrowStatements(child, result);
            return false; // continue traversal
        }
    }

    internal static List<Node> getThrowOccurrences(Node node, SourceFile sourceFile)
    {
        var keywords = new List<Node>();
        var owner = getThrowStatementOwner(node);
        if (owner == null)
        {
            return keywords;
        }

        // Aggregate all throw statements "owned" by this owner.
        addThrowKeywords(keywords, owner, sourceFile);

        // If the "owner" is a function, then we equate 'return' and 'throw' statements in their
        // ability to "jump out" of the function, and include occurrences for both
        if (IsFunctionBlock(owner))
        {
            addReturnKeywords(keywords, owner, sourceFile);
        }

        return keywords;
    }

    /// <summary>
    /// For lack of a better name, this function takes a throw statement and returns the
    /// nearest ancestor that is a try-block (whose try statement has a catch clause),
    /// function-block, or source file.
    /// </summary>
    internal static Node getThrowStatementOwner(Node throwStatement)
    {
        var child = throwStatement;
        while (child.Parent != null)
        {
            var parent = child.Parent;

            if (IsFunctionBlock(parent) || parent.Kind == Kind.SourceFile)
            {
                return parent;
            }

            // A throw-statement is only owned by a try-statement if the try-statement has
            // a catch clause, and if the throw-statement occurs within the try block.
            if (IsTryStatement(parent) && parent.AsTryStatement().TryBlock == child && parent.AsTryStatement().CatchClause != null)
            {
                return child;
            }

            child = parent;
        }
        return null;
    }

    internal static List<Node> getTryCatchFinallyOccurrences(Node node, SourceFile sourceFile)
    {
        var tryStatement = node.AsTryStatement();

        var keywords = new List<Node>();
        var token = LsUtilities.GetFirstToken(node, sourceFile);
        if (token != null && token.Kind == Kind.TryKeyword)
        {
            keywords.Add(token);
        }

        if (tryStatement.CatchClause != null)
        {
            addIfFound(keywords, FindChildOfKind(node, Kind.CatchKeyword, sourceFile));
        }

        if (tryStatement.FinallyBlock != null)
        {
            addIfFound(keywords, FindChildOfKind(node, Kind.FinallyKeyword, sourceFile));
        }

        return keywords;
    }

    internal static List<Node> getSwitchCaseDefaultOccurrences(Node node, SourceFile sourceFile)
    {
        var keywords = new List<Node>();
        var token = LsUtilities.GetFirstToken(node, sourceFile);
        if (token.Kind == Kind.SwitchKeyword)
        {
            keywords.Add(token);
        }

        foreach (var clause in node.AsSwitchStatement().CaseBlock.AsCaseBlock().Clauses.Nodes)
        {
            var clauseToken = LsUtilities.GetFirstToken(clause, sourceFile);
            if (clauseToken.Kind is Kind.CaseKeyword or Kind.DefaultKeyword)
            {
                keywords.Add(clauseToken);
            }

            foreach (var statement in aggregateAllBreakAndContinueStatements(clause))
            {
                if (statement.Kind == Kind.BreakStatement && getBreakOrContinueOwner(statement) == node)
                {
                    keywords.Add(LsUtilities.GetFirstToken(statement, sourceFile));
                }
            }
        }

        return keywords;
    }

    internal static List<Node> aggregateAllBreakAndContinueStatements(Node node)
    {
        var visitor = new breakAndContinueVisitor([]);
        visitor.Visit(node);
        return visitor.Result;
    }

    private readonly struct breakAndContinueVisitor(List<Node> result) : INodeVisitor
    {
        public List<Node> Result => result;

        public bool Visit(Node node)
        {
            if (IsBreakOrContinueStatement(node))
            {
                result.Add(node);
            }
            else if (!IsFunctionLike(node))
            {
                var self = this;
                node.ForEachChild(ref self);
            }
            return false; // continue traversal
        }
    }

    internal static Node getBreakOrContinueOwner(Node statement) =>
        FindAncestorOrQuit(statement, node =>
        {
            switch (node.Kind)
            {
                case Kind.SwitchStatement when statement.Kind == Kind.ContinueStatement:
                    return FindAncestorResult.False;
                case Kind.SwitchStatement:
                case Kind.ForStatement:
                case Kind.ForInStatement:
                case Kind.ForOfStatement:
                case Kind.WhileStatement:
                case Kind.DoStatement:
                    // If the statement is labeled, check if the node is labeled by the statement's label.
                    return statement.Label() == null || isLabeledBy(node, statement.Label().Text()) ? FindAncestorResult.True : FindAncestorResult.False;
                default:
                    // Don't cross function boundaries.
                    return IsFunctionLike(node) ? FindAncestorResult.Quit : FindAncestorResult.False;
            }
        });

    /// <summary>
    /// Whether or not a 'node' is preceded by a label of the given string.
    /// Note: 'node' cannot be a SourceFile.
    /// </summary>
    internal static bool isLabeledBy(Node node, string labelName)
    {
        for (var owner = node.Parent; owner != null && IsLabeledStatement(owner); owner = owner.Parent)
        {
            if (owner.Label().Text() == labelName)
            {
                return true;
            }
        }
        return false;
    }

    internal static List<Node> getBreakOrContinueStatementOccurrences(Node node, SourceFile sourceFile)
    {
        var owner = getBreakOrContinueOwner(node);
        return owner == null ? [] : owner.Kind == Kind.SwitchStatement ? getSwitchCaseDefaultOccurrences(owner, sourceFile) : getLoopBreakContinueOccurrences(owner, sourceFile);
    }

    internal static List<Node> getLoopBreakContinueOccurrences(Node node, SourceFile sourceFile)
    {
        var keywords = new List<Node>();

        var token = LsUtilities.GetFirstToken(node, sourceFile);
        if (token.Kind is Kind.ForKeyword or Kind.DoKeyword or Kind.WhileKeyword)
        {
            keywords.Add(token);
            if (node.Kind == Kind.DoStatement)
            {
                addIfFound(keywords, getChildrenFromNonJSDocNode(node, sourceFile).FindLast(static c => c.Kind == Kind.WhileKeyword));
            }
        }

        foreach (var statement in aggregateAllBreakAndContinueStatements(node))
        {
            var statementToken = LsUtilities.GetFirstToken(statement, sourceFile);
            if (getBreakOrContinueOwner(statement) == node && statementToken.Kind is Kind.BreakKeyword or Kind.ContinueKeyword)
            {
                keywords.Add(statementToken);
            }
        }

        return keywords;
    }

    internal static List<Node> getAsyncAndAwaitOccurrences(Node node, SourceFile sourceFile)
    {
        var keywords = new List<Node>();
        var function = GetContainingFunction(node);
        if (function == null)
        {
            return keywords;
        }

        foreach (var modifier in function.ModifierNodes() ?? [])
        {
            if (modifier.Kind == Kind.AsyncKeyword)
            {
                keywords.Add(modifier);
            }
        }

        var visitor = new functionKeywordVisitor(Kind.AwaitExpression, Kind.AwaitKeyword, sourceFile, keywords);
        function.ForEachChild(ref visitor);
        return keywords;
    }

    internal static List<Node> getYieldOccurrences(Node node, SourceFile sourceFile)
    {
        var keywords = new List<Node>();
        if (FindAncestor(node.Parent, IsFunctionLike) is { } parentFunc)
        {
            var visitor = new functionKeywordVisitor(Kind.YieldExpression, Kind.YieldKeyword, sourceFile, keywords);
            parentFunc.ForEachChild(ref visitor);
        }
        return keywords;
    }

    /// <summary>Go: <c>traverseWithoutCrossingFunction</c>, with a callback that collects the first keyword of expressions of one kind.</summary>
    private readonly struct functionKeywordVisitor(Kind expressionKind, Kind keywordKind, SourceFile sourceFile, List<Node> keywords) : INodeVisitor
    {
        public bool Visit(Node node)
        {
            if (node.Kind == expressionKind && LsUtilities.GetFirstToken(node, sourceFile) is var token && token.Kind == keywordKind)
            {
                keywords.Add(token);
            }
            if (!IsFunctionLike(node) && !IsClassLike(node) && !IsInterfaceDeclaration(node) && !IsModuleDeclaration(node) && !IsTypeAliasDeclaration(node) && !IsTypeNode(node))
            {
                var self = this;
                node.ForEachChild(ref self);
            }
            return false; // continue traversal
        }
    }

    internal static List<Node> getModifierOccurrences(Kind kind, Node node)
    {
        var result = new List<Node>();
        foreach (var n in getNodesToSearchForModifier(node, ModifierToFlag(kind)))
        {
            addIfFound(result, Array.Find(n.ModifierNodes() ?? [], modifier => modifier.Kind == kind));
        }
        return result;
    }

    internal static List<Node> getNodesToSearchForModifier(Node declaration, ModifierFlags modifierFlag)
    {
        var container = declaration.Parent;
        if (container == null)
        {
            return [];
        }

        // Types of node whose children might have modifiers.
        switch (container.Kind)
        {
            case Kind.ModuleBlock:
            case Kind.SourceFile:
            case Kind.Block:
            case Kind.CaseClause:
            case Kind.DefaultClause:
                // Container is either a class declaration or the declaration is a classDeclaration
                return (modifierFlag & ModifierFlags.Abstract) != 0 && IsClassDeclaration(declaration)
                    ? [.. declaration.Members() ?? [], declaration]
                    : [.. container.Statements() ?? []];
            case Kind.Constructor:
            case Kind.MethodDeclaration:
            case Kind.FunctionDeclaration:
                // Parameters and, if inside a class, also class members
                return [.. container.Parameters() ?? [], .. (IsClassLike(container.Parent) ? container.Parent.Members() : null) ?? []];
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.InterfaceDeclaration:
            case Kind.TypeLiteral:
                var nodes = container.Members() ?? [];
                List<Node> result = [.. nodes];
                // If we're an accessibility modifier, we're in an instance member and should search
                // the constructor's parameter list for instance members as well.
                if ((modifierFlag & (ModifierFlags.AccessibilityModifier | ModifierFlags.Readonly)) != 0)
                {
                    result.AddRange(Array.Find(nodes, IsConstructorDeclaration)?.Parameters() ?? []);
                }
                else if ((modifierFlag & ModifierFlags.Abstract) != 0)
                {
                    result.Add(container);
                }
                return result;
            default:
                // Syntactically invalid positions or unsupported containers
                return [];
        }
    }
}
