// Ported from TypeScript v7.1.2: tsc/internal/parser/parser.go (lines 1-1121: state, entry points, list parsing)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// parser.go is split into partial files in Go order: Parser.cs, Parser.Statements.cs, Parser.Types.cs,
// Parser.Expressions.cs, Parser.Jsx.cs, Parser.Tail.cs.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Parsing.ParserUtil;

namespace TsSharp.Parsing;

public enum ParsingContext
{
    SourceElements, // Elements in source file
    BlockStatements, // Statements in block
    SwitchClauses, // Clauses in switch statement
    SwitchClauseStatements, // Statements in switch clause
    TypeMembers, // Members in interface or type literal
    ClassMembers, // Members in class declaration
    EnumMembers, // Members in enum declaration
    HeritageClauseElement, // Elements in a heritage clause
    VariableDeclarations, // Variable declarations in variable statement
    ObjectBindingElements, // Binding elements in object binding list
    ArrayBindingElements, // Binding elements in array binding list
    ArgumentExpressions, // Expressions in argument list
    ObjectLiteralMembers, // Members in object literal
    JsxAttributes, // Attributes in jsx element
    JsxChildren, // Things between opening and closing JSX tags
    ArrayLiteralMembers, // Members in array literal
    Parameters, // Parameters in parameter list
    JSDocParameters, // JSDoc parameters in parameter list of JSDoc function type
    RestProperties, // Property names in a rest type list
    TypeParameters, // Type parameters in type parameter list
    TypeArguments, // Type arguments in type argument list
    TupleElementTypes, // Element types in tuple element type list
    HeritageClauses, // Heritage clauses for a class or interface declaration.
    ImportOrExportSpecifiers, // Named import clause's import specifier list
    ImportAttributes, // Import attributes
    JSDocComment, // Parsing via JSDocParser
    Count, // Number of parsing contexts
}

internal struct JSDocInfo
{
    internal Node parent;
    internal Node[] jsDocs;
}

[Flags]
internal enum JsdocScannerInfo : byte
{
    None = 0,
    HasJSDoc = 1 << 0,
    HasDeprecated = 1 << 1,
    HasSeeOrLink = 1 << 2,
}

/// <summary>Go: <c>type ParserState struct</c>.</summary>
internal struct ParserState
{
    internal ScannerState scannerState;
    internal NodeFlags contextFlags;
    internal int diagnosticsLen;
    internal int jsDiagnosticsLen;
    internal int jsdocInfosLen;
    internal int reparsedClonesLen;
    internal bool statementHasAwaitIdentifier;
    internal bool hasParseError;
    internal Node commonJSModuleIndicator;
    internal bool jsdocHasCommonJSConstruct;
}

/// <summary>Allocation-free child visitor that sets <c>Parent</c> (Go: <c>p.setParentFromContext</c>).</summary>
internal struct SetParentVisitor : INodeVisitor
{
    internal Node parent;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Visit(Node node)
    {
        node.Parent = parent;
        return false;
    }
}

public sealed partial class Parser
{
    internal Scanner scanner;
    internal NodeFactory factory;

    internal SourceFileParseOptions opts;
    internal string sourceText;

    internal ScriptKind scriptKind;
    internal LanguageVariant languageVariant;
    internal List<Diagnostic> diagnostics = new();
    internal List<Diagnostic> jsDiagnostics = new();
    internal List<Diagnostic> jsdocDiagnostics = new();

    internal Kind token;
    internal NodeFlags sourceFlags;
    internal NodeFlags contextFlags;
    internal int parsingContexts; // Go: ParsingContexts (bit set of ParsingContext)
    internal bool statementHasAwaitIdentifier;
    internal bool hasDeprecatedTag;
    internal bool hasParseError;

    internal int identifierCount;
    internal Set<int> notParenthesizedArrow;
    internal List<JSDocInfo> jsdocInfos = new();
    internal List<int> possibleAwaitSpans = new();
    internal List<string> jsdocCommentsSpace = new();
    internal List<CommentRange> jsdocCommentRangesSpace = new();
    internal List<string> jsdocTagCommentsSpace = new();
    internal List<Node> jsdocTagCommentsPartsSpace = new();
    internal List<Node> reparseList;

    internal List<Node> reparsedClones = new();

    internal Node commonJSModuleIndicator;
    internal bool jsdocHasCommonJSConstruct;

    // PERF: Go keeps arenas for node slices; C# rents scratch lists from a small per-parser pool and copies the
    // final elements into an exact-size array (the node list's backing array).
    private readonly System.Collections.Generic.Stack<List<Node>> nodeListPool = new();

    internal Parser()
    {
    }

    // PERF: Go's newParser also calls p.initializeClosures() to build the setParentFromContext closure; C# uses the
    // allocation-free SetParentVisitor instead (see overrideParentInImmediateChildren), so there is nothing to initialize.
    internal static Parser newParser() => new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal List<Node> rentNodeList() => nodeListPool.Count > 0 ? nodeListPool.Pop() : new List<Node>(16);

    internal Node[] toArrayAndReturn(List<Node> list)
    {
        Node[] result = list.Count == 0 ? [] : list.ToArray();
        list.Clear();
        nodeListPool.Push(list);
        return result;
    }

    internal void returnNodeList(List<Node> list)
    {
        list.Clear();
        nodeListPool.Push(list);
    }

    internal static readonly string[] viableKeywordSuggestions = ScannerUtil.GetViableKeywordSuggestions();

    // missingListNodes is a sentinel backing array used to distinguish "missing" node lists
    // (where the expected opening token was not found) from ordinary empty node lists.
    internal static readonly Node[] missingListNodes = new Node[0];

    internal static bool isMissingNodeList(NodeList list) => list != null && ReferenceEquals(list.Nodes, missingListNodes);

    // Go: sync.Pool of parsers. C#: one cached parser per thread (taken while in use, so re-entrant parses get a
    // fresh one).
    [ThreadStatic]
    private static Parser t_cachedParser;

    internal static Parser getParser()
    {
        var p = t_cachedParser;
        if (p != null)
        {
            t_cachedParser = null;
            return p;
        }
        return newParser();
    }

    internal static void putParser(Parser p)
    {
        // Go: *p = Parser{scanner: p.scanner, setParentFromContext: p.setParentFromContext}
        p.factory = null;
        p.opts = default;
        p.sourceText = null;
        p.scriptKind = default;
        p.languageVariant = default;
        p.diagnostics = new List<Diagnostic>();
        p.jsDiagnostics = new List<Diagnostic>();
        p.jsdocDiagnostics = new List<Diagnostic>();
        p.token = default;
        p.sourceFlags = default;
        p.contextFlags = default;
        p.parsingContexts = 0;
        p.statementHasAwaitIdentifier = false;
        p.hasDeprecatedTag = false;
        p.hasParseError = false;
        p.identifierCount = 0;
        p.notParenthesizedArrow = null;
        p.maxNotParenthesizedArrow = 0;
        p.ahead = null;
        p.jsdocInfos.Clear();
        p.possibleAwaitSpans.Clear();
        p.jsdocCommentsSpace?.Clear();
        p.jsdocCommentRangesSpace?.Clear();
        p.jsdocTagCommentsSpace?.Clear();
        p.jsdocTagCommentsPartsSpace?.Clear();
        p.reparseList = null;
        p.reparsedClones = new List<Node>();
        p.commonJSModuleIndicator = null;
        p.jsdocHasCommonJSConstruct = false;
        p.currentParent = null;
        p.scanner?.Reset(); // the cached parser would keep the text and the token values of its last file
        t_cachedParser = p;
    }

    internal bool isJavaScript() => scriptKind == ScriptKind.JS || scriptKind == ScriptKind.JSX;

    internal SourceFile parseJSONText()
    {
        var pos = nodePos();
        NodeList statements;
        Node eof;

        if (token == Kind.EndOfFile)
        {
            statements = newNodeList(CoreUtil.NewTextRange(pos, nodePos()), null);
            eof = parseTokenNode();
        }
        else
        {
            // Go: var expressions any // []*ast.Expression | *ast.Expression
            List<Node> expressionList = null;
            Node singleExpression = null;

            while (token != Kind.EndOfFile)
            {
                Node expression;
                switch (token)
                {
                    case Kind.OpenBracketToken:
                        expression = parseArrayLiteralExpression();
                        break;
                    case Kind.TrueKeyword:
                    case Kind.FalseKeyword:
                    case Kind.NullKeyword:
                        expression = parseTokenNode();
                        break;
                    case Kind.MinusToken:
                        if (lookAhead(static p => p.nextToken() == Kind.NumericLiteral && p.nextToken() != Kind.ColonToken))
                        {
                            expression = parsePrefixUnaryExpression();
                        }
                        else
                        {
                            expression = parseObjectLiteralExpression();
                        }
                        break;
                    case Kind.NumericLiteral:
                    case Kind.StringLiteral:
                        if (lookAhead(static p => p.nextToken() != Kind.ColonToken))
                        {
                            expression = parseLiteralExpression();
                            break;
                        }
                        goto default;
                    default:
                        expression = parseObjectLiteralExpression();
                        break;
                }

                // Error recovery: collect multiple top-level expressions
                if (expressionList != null)
                {
                    expressionList.Add(expression);
                }
                else if (singleExpression != null)
                {
                    expressionList = [singleExpression, expression];
                }
                else
                {
                    singleExpression = expression;
                    if (token != Kind.EndOfFile)
                    {
                        parseErrorAtCurrentToken(Diagnostics.Unexpected_token);
                    }
                }
            }

            Node expr;
            if (expressionList != null)
            {
                expr = finishNode(factory.NewArrayLiteralExpression(newNodeList(CoreUtil.NewTextRange(pos, nodePos()), expressionList.ToArray()), false), pos);
            }
            else
            {
                expr = singleExpression;
            }
            var statement = finishNode(factory.NewExpressionStatement(expr), pos);
            statements = newNodeList(CoreUtil.NewTextRange(pos, nodePos()), [statement]);
            eof = parseExpectedToken(Kind.EndOfFile);
        }
        var node = finishNode(factory.NewSourceFile(opts, sourceText, statements, eof), pos);
        var result = node.AsSourceFile();
        if (result.Statements.Nodes.Length > 0)
        {
            validateJsonValue(result, result.Statements.Nodes[0].Expression());
        }
        finishSourceFile(result, false);
        return result;
    }

    internal static TextRange getErrorSpanForNode(string sourceText, Node node)
    {
        var pos = node.Pos();
        if (!NodeIsMissing(node))
        {
            pos = ScannerUtil.SkipTrivia(sourceText, pos);
        }
        return CoreUtil.NewTextRange(pos, node.End());
    }

    internal void validateJsonValue(SourceFile sourceFile, Node valueExpression)
    {
        if (valueExpression == null)
        {
            return;
        }
        switch (valueExpression.Kind)
        {
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NullKeyword:
            case Kind.NumericLiteral:
                return;
            case Kind.StringLiteral:
                if (!isDoubleQuotedString(valueExpression))
                {
                    diagnostics.Add(NewDiagnostic(sourceFile, getErrorSpanForNode(sourceText, valueExpression), Diagnostics.String_literal_with_double_quotes_expected));
                }
                return;
            case Kind.PrefixUnaryExpression:
                if (valueExpression.AsPrefixUnaryExpression().Operator != Kind.MinusToken || valueExpression.AsPrefixUnaryExpression().Operand.Kind != Kind.NumericLiteral)
                {
                    break; // not valid JSON syntax
                }
                return;
            case Kind.ObjectLiteralExpression:
                validateJsonObjectLiteral(sourceFile, valueExpression.AsObjectLiteralExpression());
                return;
            case Kind.ArrayLiteralExpression:
                foreach (var element in valueExpression.Elements())
                {
                    validateJsonValue(sourceFile, element);
                }
                return;
        }
        diagnostics.Add(NewDiagnostic(sourceFile, getErrorSpanForNode(sourceText, valueExpression), Diagnostics.Property_value_can_only_be_string_literal_numeric_literal_true_false_null_object_literal_or_array_literal));
    }

    internal static bool isDoubleQuotedString(Node node) =>
        IsStringLiteral(node) && (node.AsStringLiteral().TokenFlags & TokenFlags.SingleQuote) == 0;

    /// <summary>validateJsonObjectLiteral validates properties of a JSON object literal.</summary>
    internal void validateJsonObjectLiteral(SourceFile sourceFile, ObjectLiteralExpression node)
    {
        foreach (var element in node.Properties.Nodes)
        {
            if (element.Kind != Kind.PropertyAssignment)
            {
                diagnostics.Add(NewDiagnostic(sourceFile, getErrorSpanForNode(sourceText, element), Diagnostics.Property_assignment_expected));
                continue;
            }
            if (element.Name() != null && !isDoubleQuotedString(element.Name()))
            {
                diagnostics.Add(NewDiagnostic(sourceFile, getErrorSpanForNode(sourceText, element.Name()), Diagnostics.String_literal_with_double_quotes_expected));
            }
            validateJsonValue(sourceFile, element.AsPropertyAssignment().Initializer);
        }
    }

    internal void initializeState(SourceFileParseOptions opts, string sourceText, ScriptKind scriptKind, ConcurrentStringInterner names = null)
    {
        if (scriptKind == ScriptKind.Unknown)
        {
            throw new InvalidOperationException("ScriptKind must be specified when parsing source file: " + opts.FileName.AsString());
        }

        if (scanner == null)
        {
            scanner = Scanner.NewScanner();
        }
        else
        {
            scanner.Reset();
        }
        scanner.ShareTokenValues(names);
        factory = new NodeFactory();
        this.opts = opts;
        this.sourceText = sourceText;
        this.scriptKind = scriptKind;
        languageVariant = getLanguageVariant(this.scriptKind);
        switch (this.scriptKind)
        {
            case ScriptKind.JS:
            case ScriptKind.JSX:
                contextFlags = NodeFlags.JavaScriptFile;
                break;
            case ScriptKind.JSON:
                contextFlags = NodeFlags.JavaScriptFile | NodeFlags.JsonFile;
                break;
            default:
                contextFlags = NodeFlags.None;
                break;
        }
        scanner.SetText(this.sourceText);
        scanner.SetOnError(scanErrorCallback ??= scanError);
        scanner.SetLanguageVariant(languageVariant);
    }

    private ErrorCallback scanErrorCallback;

    internal void scanError(Message message, int pos, int length, params ReadOnlySpan<object> args) =>
        parseErrorAtRange(CoreUtil.NewTextRange(pos, pos + length), message, args);

    internal Diagnostic parseErrorAt(int pos, int end, Message message, params ReadOnlySpan<object> args) =>
        parseErrorAtRange(CoreUtil.NewTextRange(pos, end), message, args);

    internal Diagnostic parseErrorAtCurrentToken(Message message, params ReadOnlySpan<object> args) =>
        parseErrorAtRange(scanner.TokenRange(), message, args);

    internal Diagnostic parseErrorAtRange(TextRange loc, Message message, params ReadOnlySpan<object> args)
    {
        // Don't report another error if it would just be at the same location as the last error
        Diagnostic result = null;
        if (diagnostics.Count == 0 || diagnostics[^1].Pos() != loc.Pos)
        {
            result = NewDiagnostic(null, loc, message, args);
            diagnostics.Add(result);
        }
        hasParseError = true;
        return result;
    }

    internal ParserState mark() => new()
    {
        scannerState = scanner.Mark(),
        contextFlags = contextFlags,
        diagnosticsLen = diagnostics.Count,
        jsDiagnosticsLen = jsDiagnostics.Count,
        jsdocInfosLen = jsdocInfos.Count,
        reparsedClonesLen = reparsedClones.Count,
        statementHasAwaitIdentifier = statementHasAwaitIdentifier,
        hasParseError = hasParseError,
        commonJSModuleIndicator = commonJSModuleIndicator,
        jsdocHasCommonJSConstruct = jsdocHasCommonJSConstruct,
    };

    internal void rewind(ParserState state)
    {
        scanner.Rewind(state.scannerState);
        token = scanner.Token();
        contextFlags = state.contextFlags;
        truncate(diagnostics, state.diagnosticsLen);
        truncate(jsDiagnostics, state.jsDiagnosticsLen);
        truncate(jsdocInfos, state.jsdocInfosLen);
        truncate(reparsedClones, state.reparsedClonesLen);
        statementHasAwaitIdentifier = state.statementHasAwaitIdentifier;
        hasParseError = state.hasParseError;
        commonJSModuleIndicator = state.commonJSModuleIndicator;
        jsdocHasCommonJSConstruct = state.jsdocHasCommonJSConstruct;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void truncate<T>(List<T> list, int len)
    {
        if (list.Count > len)
        {
            list.RemoveRange(len, list.Count - len);
        }
    }

    internal bool lookAhead(Func<Parser, bool> callback)
    {
        var state = mark();
        var result = callback(this);
        rewind(state);
        return result;
    }

    /// <summary>C#-only: <see cref="lookAhead"/> with explicit state for callbacks that capture (no closure allocation).</summary>
    internal bool lookAhead<TState>(TState arg, Func<Parser, TState, bool> callback)
    {
        var state = mark();
        var result = callback(this, arg);
        rewind(state);
        return result;
    }

    internal Kind nextToken()
    {
        // if the keyword had an escape
        if (IsKeyword(token) && (scanner.HasUnicodeEscape() || scanner.HasExtendedUnicodeEscape()))
        {
            // issue a parse error for the escape
            parseErrorAtCurrentToken(Diagnostics.Keywords_cannot_contain_escape_characters);
        }
        token = scanner.Scan();
        return token;
    }

    internal Kind nextTokenWithoutCheck()
    {
        token = scanner.Scan();
        return token;
    }

    internal Kind nextTokenJSDoc()
    {
        token = scanner.ScanJSDocToken();
        return token;
    }

    internal Kind nextJSDocCommentTextToken(bool inBackticks)
    {
        token = scanner.ScanJSDocCommentTextToken(inBackticks);
        return token;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int nodePos() => scanner.TokenFullStart();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool hasPrecedingLineBreak() => scanner.HasPrecedingLineBreak();

    internal JsdocScannerInfo jsdocScannerInfo()
    {
        if (!scanner.HasPrecedingJSDocComment())
        {
            return 0;
        }
        var info = JsdocScannerInfo.HasJSDoc;
        if (scanner.HasPrecedingJSDocWithDeprecatedTag())
        {
            info |= JsdocScannerInfo.HasDeprecated;
        }
        if (scanner.HasPrecedingJSDocWithSeeOrLink())
        {
            info |= JsdocScannerInfo.HasSeeOrLink;
        }
        return info;
    }

    internal SourceFile parseSourceFileWorker()
    {
        var isDeclarationFile = opts.FileName.IsDeclarationFile();
        if (isDeclarationFile)
        {
            contextFlags |= NodeFlags.Ambient;
        }
        var pos = nodePos();
        var statements = parseListIndex(ParsingContext.SourceElements, static (p, i) => p.parseToplevelStatement(i));
        var end = nodePos();
        var endJSDoc = jsdocScannerInfo();
        var eof = parseTokenNode();
        withJSDoc(eof, endJSDoc);
        if (eof.Kind != Kind.EndOfFile)
        {
            throw new InvalidOperationException("Expected end of file token from scanner.");
        }
        if (reparseList != null && reparseList.Count != 0)
        {
            var combined = new Node[statements.Length + reparseList.Count];
            statements.CopyTo(combined, 0);
            reparseList.CopyTo(combined, statements.Length);
            statements = combined;
            reparseList = null;
        }
        var node = finishNode(factory.NewSourceFile(opts, sourceText, newNodeList(CoreUtil.NewTextRange(pos, end), statements), eof), pos);
        var result = node.AsSourceFile();
        finishSourceFile(result, isDeclarationFile);
        if (!result.IsDeclarationFile && result.ExternalModuleIndicator != null && possibleAwaitSpans.Count > 0)
        {
            var reparse = finishNode(reparseTopLevelAwait(result), pos);
            if (node != reparse)
            {
                // Reparsing can change which CommonJS constructs exist, so recompute from the final tree.
                if ((contextFlags & NodeFlags.JavaScriptFile) != 0)
                {
                    commonJSModuleIndicator = findCommonJSModuleIndicator(reparse);
                }
                result = reparse.AsSourceFile();
                finishSourceFile(result, isDeclarationFile);
            }
        }
        collectExternalModuleReferences(result);
        if (IsInJSFile(node))
        {
            result.SetJSDiagnostics(attachFileToDiagnostics(jsDiagnostics, result));
        }
        return result;
    }

    internal void finishSourceFile(SourceFile result, bool isDeclarationFile)
    {
        result.CommentDirectives = scanner.CommentDirectives();
        result.Pragmas = getCommentPragmas(factory, sourceText);
        processPragmasIntoFields(result);
        result.SetDiagnostics(attachFileToDiagnostics(diagnostics, result));
        result.SetJSDocDiagnostics(attachFileToDiagnostics(jsdocDiagnostics, result));
        result.IsDeclarationFile = isDeclarationFile;
        result.LanguageVariant = languageVariant;
        result.ScriptKind = scriptKind;
        result.Flags |= sourceFlags;
        result.NodeCount = factory.NodeCount();
        result.TextCount = factory.TextCount();
        result.IdentifierCount = identifierCount;
        result.SetJSDocCache(createJSDocCache());
        // For non-JS files, enable lazy JSDoc parsing on demand
        if (!isJavaScript())
        {
            result.SetHasLazyJSDoc(true);
        }
        GoSort.SortFunc(reparsedClones, CompareNodePositions);
        result.ReparsedClones = new List<Node>(reparsedClones);
        SetExternalModuleIndicator(result, opts.ExternalModuleIndicatorOptions);
        // CommonJS constructs only make a file a module when it has no ES module syntax.
        if (result.ExternalModuleIndicator == null || result.ExternalModuleIndicator == result.AsNode())
        {
            if (commonJSModuleIndicator == null && jsdocHasCommonJSConstruct)
            {
                // Only reparsed JSDoc clones that survive into the tree are bound.
                commonJSModuleIndicator = findCommonJSModuleIndicator(result.AsNode());
            }
            result.CommonJSModuleIndicator = commonJSModuleIndicator;
        }
        else
        {
            result.CommonJSModuleIndicator = null;
        }
    }

    /// <summary>
    /// checkCommonJSModuleIndicator records the first CommonJS construct in a JavaScript file
    /// (a require call, or an assignment or Object.defineProperty on exports or module.exports).
    /// The binder binds the same constructs as CommonJS exports. Nodes parsed within JSDoc are
    /// only bound if reparsed, so for those we just note that the final tree needs checking.
    /// </summary>
    internal Node checkCommonJSModuleIndicator(Node node)
    {
        if (commonJSModuleIndicator == null && (node.Flags & NodeFlags.JavaScriptFile) != 0 && isCommonJSModuleIndicator(node))
        {
            if ((node.Flags & NodeFlags.JSDoc) == 0)
            {
                commonJSModuleIndicator = node;
            }
            else
            {
                jsdocHasCommonJSConstruct = true;
            }
        }
        return node;
    }

    internal static Node findCommonJSModuleIndicator(Node node)
    {
        Node found = null;
        bool Visit(Node n)
        {
            if (isCommonJSModuleIndicator(n))
            {
                found = n;
                return true;
            }
            return n.ForEachChild(Visit);
        }
        Visit(node);
        return found;
    }

    internal static bool isCommonJSModuleIndicator(Node node)
    {
        switch (GetAssignmentDeclarationKind(node))
        {
            case JSDeclarationKind.ModuleExports:
            case JSDeclarationKind.ExportsProperty:
            case JSDeclarationKind.ObjectDefinePropertyExports:
                return true;
        }
        return IsRequireCall(node, false /*requireStringLiteralLikeArgument*/);
    }

    internal Dictionary<Node, Node[]> createJSDocCache()
    {
        if (jsdocInfos.Count == 0)
        {
            return null;
        }
        var result = new Dictionary<Node, Node[]>(jsdocInfos.Count, ReferenceEqualityComparer.Instance);
        foreach (var info in jsdocInfos)
        {
            result[info.parent] = info.jsDocs;
        }
        return result;
    }

    internal Node parseToplevelStatement(int i)
    {
        statementHasAwaitIdentifier = false;
        var statement = parseStatement();
        // Reparsed nodes (e.g. JSDoc @typedef) produced while parsing this statement are inserted
        // into the statement list before this statement, so account for them when recording the
        // statement's index for possibleAwaitSpans.
        i += reparseList?.Count ?? 0;
        if (statementHasAwaitIdentifier && (statement.Flags & NodeFlags.AwaitContext) == 0)
        {
            if (possibleAwaitSpans.Count == 0 || possibleAwaitSpans[^1] != i)
            {
                possibleAwaitSpans.Add(i);
                possibleAwaitSpans.Add(i + 1);
            }
            else
            {
                possibleAwaitSpans[^1] = i + 1;
            }
        }
        return statement;
    }

    internal Node reparseTopLevelAwait(SourceFile sourceFile)
    {
        if (possibleAwaitSpans.Count % 2 == 1)
        {
            throw new InvalidOperationException("possibleAwaitSpans malformed: odd number of indices, not paired into spans.");
        }
        var statements = new List<Node>();
        var savedParseDiagnostics = diagnostics;
        diagnostics = new List<Diagnostic>();

        var sourceStatements = sourceFile.Statements.Nodes;
        var afterAwaitStatement = 0;
        for (var i = 0; i < possibleAwaitSpans.Count; i += 2)
        {
            var nextAwaitStatement = possibleAwaitSpans[i];
            // append all non-await statements between afterAwaitStatement and nextAwaitStatement
            var prevStatement = sourceStatements[afterAwaitStatement];
            var nextStatement = sourceStatements[nextAwaitStatement];
            statements.AddRange(sourceStatements.AsSpan(afterAwaitStatement, nextAwaitStatement - afterAwaitStatement));

            // append all diagnostics associated with the copied range
            var diagnosticStart = savedParseDiagnostics.FindIndex(diagnostic => diagnostic.Pos() >= prevStatement.Pos());
            int diagnosticEnd;
            if (diagnosticStart >= 0)
            {
                diagnosticEnd = savedParseDiagnostics.FindIndex(diagnosticStart, diagnostic => diagnostic.Pos() >= nextStatement.Pos());
                if (diagnosticEnd >= 0)
                {
                    diagnosticEnd -= diagnosticStart;
                }
            }
            else
            {
                diagnosticEnd = -1;
            }
            if (diagnosticStart >= 0)
            {
                if (diagnosticEnd >= 0)
                {
                    diagnostics.AddRange(savedParseDiagnostics.GetRange(diagnosticStart, diagnosticEnd));
                }
                else
                {
                    diagnostics.AddRange(savedParseDiagnostics.GetRange(diagnosticStart, savedParseDiagnostics.Count - diagnosticStart));
                }
            }

            var state = mark();
            // reparse all statements between start and pos. We skip existing diagnostics for the same range and allow the parser to generate new ones.
            contextFlags |= NodeFlags.AwaitContext;
            scanner.ResetPos(nextStatement.Pos());
            nextToken();

            afterAwaitStatement = possibleAwaitSpans[i + 1];
            while (token != Kind.EndOfFile)
            {
                var startPos = scanner.TokenFullStart();
                var statement = parseStatement();
                statements.Add(statement);
                if (startPos == scanner.TokenFullStart())
                {
                    nextToken();
                }
                if (afterAwaitStatement < sourceStatements.Length)
                {
                    var lastAwaitStatement = sourceStatements[afterAwaitStatement - 1];
                    if (statement.End() == lastAwaitStatement.End())
                    {
                        // done reparsing this section
                        break;
                    }
                    if (statement.End() > lastAwaitStatement.End())
                    {
                        // we ate into the next statement, so we must continue reparsing the next span
                        i += 2;
                        if (i < possibleAwaitSpans.Count)
                        {
                            afterAwaitStatement = possibleAwaitSpans[i + 1];
                        }
                        else
                        {
                            afterAwaitStatement = sourceStatements.Length;
                        }
                    }
                }
            }

            // Keep diagnostics from the reparse
            state.diagnosticsLen = diagnostics.Count;
            rewind(state);
        }

        // append all statements between pos and the end of the list
        if (afterAwaitStatement < sourceStatements.Length)
        {
            var prevStatement = sourceStatements[afterAwaitStatement];
            statements.AddRange(sourceStatements.AsSpan(afterAwaitStatement));

            // append all diagnostics associated with the copied range
            var diagnosticStart = savedParseDiagnostics.FindIndex(diagnostic => diagnostic.Pos() >= prevStatement.Pos());
            if (diagnosticStart >= 0)
            {
                diagnostics.AddRange(savedParseDiagnostics.GetRange(diagnosticStart, savedParseDiagnostics.Count - diagnosticStart));
            }
        }

        var result = factory.NewSourceFile(sourceFile.ParseOptions(), sourceText, newNodeList(sourceFile.Statements.Loc, statements.ToArray()), sourceFile.EndOfFileToken);
        foreach (var s in statements)
        {
            s.Parent = result.AsNode(); // force (re)set parent to reparsed source file
        }
        return result;
    }

    internal Node[] parseListIndex(ParsingContext kind, Func<Parser, int, Node> parseElement)
    {
        var saveParsingContexts = parsingContexts;
        parsingContexts |= 1 << (int)kind;
        var outerReparseList = reparseList;
        reparseList = null;
        var list = rentNodeList();
        for (var i = 0; !isListTerminator(kind); i++)
        {
            if (ahead != null && nodePos() >= ahead.NextStart && ahead.TryTake(this, kind, list))
            {
                continue;
            }
            if (isListElement(kind, false /*inErrorRecovery*/))
            {
                var elt = parseElement(this, list.Count);
                if (reparseList != null && reparseList.Count != 0)
                {
                    foreach (var e in reparseList)
                    {
                        // Propagate @typedef type alias declarations outwards to a context that permits them.
                        if ((IsJSTypeAliasDeclaration(e) || IsJSImportDeclaration(e)) && kind != ParsingContext.SourceElements && kind != ParsingContext.BlockStatements)
                        {
                            outerReparseList ??= new List<Node>();
                            outerReparseList.Add(e);
                        }
                        else
                        {
                            list.Add(e);
                        }
                    }
                    reparseList = null;
                }
                list.Add(elt);
                continue;
            }
            if (abortParsingListOrMoveToNextToken(kind))
            {
                break;
            }
        }
        reparseList = outerReparseList;
        parsingContexts = saveParsingContexts;
        return toArrayAndReturn(list);
    }

    internal NodeList parseList(ParsingContext kind, Func<Parser, Node> parseElement)
    {
        var pos = nodePos();
        var nodes = parseListIndex(kind, parseElement, static (p, parse, _) => parse(p));
        return newNodeList(CoreUtil.NewTextRange(pos, nodePos()), nodes);
    }

    /// <summary>C#-only overload of parseListIndex with explicit state (avoids a closure per call in parseList).</summary>
    internal Node[] parseListIndex<TState>(ParsingContext kind, TState arg, Func<Parser, TState, int, Node> parseElement)
    {
        var saveParsingContexts = parsingContexts;
        parsingContexts |= 1 << (int)kind;
        var outerReparseList = reparseList;
        reparseList = null;
        var list = rentNodeList();
        for (var i = 0; !isListTerminator(kind); i++)
        {
            if (ahead != null && nodePos() >= ahead.NextStart && ahead.TryTake(this, kind, list))
            {
                continue;
            }
            if (isListElement(kind, false /*inErrorRecovery*/))
            {
                var elt = parseElement(this, arg, list.Count);
                if (reparseList != null && reparseList.Count != 0)
                {
                    foreach (var e in reparseList)
                    {
                        // Propagate @typedef type alias declarations outwards to a context that permits them.
                        if ((IsJSTypeAliasDeclaration(e) || IsJSImportDeclaration(e)) && kind != ParsingContext.SourceElements && kind != ParsingContext.BlockStatements)
                        {
                            outerReparseList ??= new List<Node>();
                            outerReparseList.Add(e);
                        }
                        else
                        {
                            list.Add(e);
                        }
                    }
                    reparseList = null;
                }
                list.Add(elt);
                continue;
            }
            if (abortParsingListOrMoveToNextToken(kind))
            {
                break;
            }
        }
        reparseList = outerReparseList;
        parsingContexts = saveParsingContexts;
        return toArrayAndReturn(list);
    }

    /// <summary>Return a non-nil (but possibly empty) slice if parsing was successful, or nil if parseElement returned nil</summary>
    internal NodeList parseDelimitedList(ParsingContext kind, Func<Parser, Node> parseElement) =>
        parseDelimitedList(kind, parseElement, static (p, parse) => parse(p));

    /// <summary>C#-only: parseDelimitedList with explicit element state (for Go closures that capture locals).</summary>
    internal NodeList parseDelimitedList<TState>(ParsingContext kind, TState arg, Func<Parser, TState, Node> parseElement)
    {
        var pos = nodePos();
        var saveParsingContexts = parsingContexts;
        parsingContexts |= 1 << (int)kind;
        var list = rentNodeList();
        while (true)
        {
            if (isListElement(kind, false /*inErrorRecovery*/))
            {
                var startPos = nodePos();
                var element = parseElement(this, arg);
                if (element == null)
                {
                    parsingContexts = saveParsingContexts;
                    returnNodeList(list);
                    // Return nil to indicate parseElement failed
                    return null;
                }
                list.Add(element);
                if (parseOptional(Kind.CommaToken))
                {
                    // No need to check for a zero length node since we know we parsed a comma
                    continue;
                }
                if (isListTerminator(kind))
                {
                    break;
                }
                // We didn't get a comma, and the list wasn't terminated, explicitly parse
                // out a comma so we give a good error message.
                if (token != Kind.CommaToken && kind == ParsingContext.EnumMembers)
                {
                    parseErrorAtCurrentToken(Diagnostics.An_enum_member_name_must_be_followed_by_a_or);
                }
                else
                {
                    parseExpected(Kind.CommaToken);
                }
                // If the token was a semicolon, and the caller allows that, then skip it and
                // continue.  This ensures we get back on track and don't result in tons of
                // parse errors.  For example, this can happen when people do things like use
                // a semicolon to delimit object literal members.   Note: we'll have already
                // reported an error when we called parseExpected above.
                if ((kind == ParsingContext.ObjectLiteralMembers || kind == ParsingContext.ImportAttributes) && token == Kind.SemicolonToken && !hasPrecedingLineBreak())
                {
                    nextToken();
                }
                if (startPos == nodePos())
                {
                    // What we're parsing isn't actually remotely recognizable as a element and we've consumed no tokens whatsoever
                    // Consume a token to advance the parser in some way and avoid an infinite loop
                    // This can happen when we're speculatively parsing parenthesized expressions which we think may be arrow functions,
                    // or when a modifier keyword which is disallowed as a parameter name (ie, `static` in strict mode) is supplied
                    nextToken();
                }
                continue;
            }
            if (isListTerminator(kind))
            {
                break;
            }
            if (abortParsingListOrMoveToNextToken(kind))
            {
                break;
            }
        }
        parsingContexts = saveParsingContexts;
        return newNodeList(CoreUtil.NewTextRange(pos, nodePos()), toArrayAndReturn(list));
    }

    /// <summary>
    /// Return a non-nil (but possibly empty) NodeList if parsing was successful, a missing NodeList if the opening
    /// token wasn't found, or nil if parseElement returned nil.
    /// </summary>
    internal NodeList parseBracketedList(ParsingContext kind, Func<Parser, Node> parseElement, Kind opening, Kind closing)
    {
        if (parseExpected(opening))
        {
            var result = parseDelimitedList(kind, parseElement);
            parseExpected(closing);
            return result;
        }
        return createMissingList();
    }

    internal NodeList parseEmptyNodeList() => newNodeList(CoreUtil.NewTextRange(nodePos(), nodePos()), null);

    internal NodeList createMissingList()
    {
        var result = parseEmptyNodeList();
        result.Nodes = missingListNodes;
        return result;
    }

    /// <summary>Returns true if we should abort parsing.</summary>
    internal bool abortParsingListOrMoveToNextToken(ParsingContext kind)
    {
        parsingContextErrors(kind);
        if (isInSomeParsingContext())
        {
            return true;
        }
        nextToken();
        return false;
    }

    /// <summary>True if positioned at element or terminator of the current list or any enclosing list</summary>
    internal bool isInSomeParsingContext()
    {
        // We should be in at least one parsing context, be it SourceElements while parsing
        // a SourceFile, or JSDocComment when lazily parsing JSDoc.
        Debug.Assert(parsingContexts != 0, "Missing parsing context");
        for (var kind = (ParsingContext)0; kind < ParsingContext.Count; kind++)
        {
            if ((parsingContexts & (1 << (int)kind)) != 0)
            {
                if (isListElement(kind, true /*inErrorRecovery*/) || isListTerminator(kind))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal void parsingContextErrors(ParsingContext context)
    {
        switch (context)
        {
            case ParsingContext.SourceElements:
                if (token == Kind.DefaultKeyword)
                {
                    parseErrorAtCurrentToken(Diagnostics.X_0_expected, "export");
                }
                else
                {
                    parseErrorAtCurrentToken(Diagnostics.Declaration_or_statement_expected);
                }
                break;
            case ParsingContext.BlockStatements:
                parseErrorAtCurrentToken(Diagnostics.Declaration_or_statement_expected);
                break;
            case ParsingContext.SwitchClauses:
                parseErrorAtCurrentToken(Diagnostics.X_case_or_default_expected);
                break;
            case ParsingContext.SwitchClauseStatements:
                parseErrorAtCurrentToken(Diagnostics.Statement_expected);
                break;
            case ParsingContext.RestProperties:
            case ParsingContext.TypeMembers:
                parseErrorAtCurrentToken(Diagnostics.Property_or_signature_expected);
                break;
            case ParsingContext.ClassMembers:
                parseErrorAtCurrentToken(Diagnostics.Unexpected_token_A_constructor_method_accessor_or_property_was_expected);
                break;
            case ParsingContext.EnumMembers:
                parseErrorAtCurrentToken(Diagnostics.Enum_member_expected);
                break;
            case ParsingContext.HeritageClauseElement:
                parseErrorAtCurrentToken(Diagnostics.Expression_expected);
                break;
            case ParsingContext.VariableDeclarations:
                if (IsKeyword(token))
                {
                    parseErrorAtCurrentToken(Diagnostics.X_0_is_not_allowed_as_a_variable_declaration_name, ScannerUtil.TokenToString(token));
                }
                else
                {
                    parseErrorAtCurrentToken(Diagnostics.Variable_declaration_expected);
                }
                break;
            case ParsingContext.ObjectBindingElements:
                parseErrorAtCurrentToken(Diagnostics.Property_destructuring_pattern_expected);
                break;
            case ParsingContext.ArrayBindingElements:
                parseErrorAtCurrentToken(Diagnostics.Array_element_destructuring_pattern_expected);
                break;
            case ParsingContext.ArgumentExpressions:
                parseErrorAtCurrentToken(Diagnostics.Argument_expression_expected);
                break;
            case ParsingContext.ObjectLiteralMembers:
                parseErrorAtCurrentToken(Diagnostics.Property_assignment_expected);
                break;
            case ParsingContext.ArrayLiteralMembers:
                parseErrorAtCurrentToken(Diagnostics.Expression_or_comma_expected);
                break;
            case ParsingContext.JSDocParameters:
                parseErrorAtCurrentToken(Diagnostics.Parameter_declaration_expected);
                break;
            case ParsingContext.Parameters:
                if (IsKeyword(token))
                {
                    parseErrorAtCurrentToken(Diagnostics.X_0_is_not_allowed_as_a_parameter_name, ScannerUtil.TokenToString(token));
                }
                else
                {
                    parseErrorAtCurrentToken(Diagnostics.Parameter_declaration_expected);
                }
                break;
            case ParsingContext.TypeParameters:
                parseErrorAtCurrentToken(Diagnostics.Type_parameter_declaration_expected);
                break;
            case ParsingContext.TypeArguments:
                parseErrorAtCurrentToken(Diagnostics.Type_argument_expected);
                break;
            case ParsingContext.TupleElementTypes:
                parseErrorAtCurrentToken(Diagnostics.Type_expected);
                break;
            case ParsingContext.HeritageClauses:
                parseErrorAtCurrentToken(Diagnostics.Unexpected_token_expected);
                break;
            case ParsingContext.ImportOrExportSpecifiers:
                if (token == Kind.FromKeyword)
                {
                    parseErrorAtCurrentToken(Diagnostics.X_0_expected, "}");
                }
                else
                {
                    parseErrorAtCurrentToken(Diagnostics.Identifier_expected);
                }
                break;
            case ParsingContext.JsxAttributes:
            case ParsingContext.JsxChildren:
            case ParsingContext.JSDocComment:
                parseErrorAtCurrentToken(Diagnostics.Identifier_expected);
                break;
            case ParsingContext.ImportAttributes:
                parseErrorAtCurrentToken(Diagnostics.Identifier_or_string_literal_expected);
                break;
            default:
                throw new InvalidOperationException("Unhandled case in parsingContextErrors");
        }
    }

    internal bool isListElement(ParsingContext parsingContext, bool inErrorRecovery)
    {
        switch (parsingContext)
        {
            case ParsingContext.SourceElements:
            case ParsingContext.BlockStatements:
            case ParsingContext.SwitchClauseStatements:
                // If we're in error recovery, then we don't want to treat ';' as an empty statement.
                // The problem is that ';' can show up in far too many contexts, and if we see one
                // and assume it's a statement, then we may bail out inappropriately from whatever
                // we're parsing.  For example, if we have a semicolon in the middle of a class, then
                // we really don't want to assume the class is over and we're on a statement in the
                // outer module.  We just want to consume and move on.
                return !(token == Kind.SemicolonToken && inErrorRecovery) && isStartOfStatement();
            case ParsingContext.SwitchClauses:
                return token == Kind.CaseKeyword || token == Kind.DefaultKeyword;
            case ParsingContext.TypeMembers:
                return lookAhead(static p => p.scanTypeMemberStart());
            case ParsingContext.ClassMembers:
                // We allow semicolons as class elements (as specified by ES6) as long as we're
                // not in error recovery.  If we're in error recovery, we don't want an errant
                // semicolon to be treated as a class member (since they're almost always used
                // for statements.
                return lookAhead(static p => p.scanClassMemberStart()) || token == Kind.SemicolonToken && !inErrorRecovery;
            case ParsingContext.EnumMembers:
                // Include open bracket computed properties. This technically also lets in indexers,
                // which would be a candidate for improved error reporting.
                return token == Kind.OpenBracketToken || isLiteralPropertyName();
            case ParsingContext.ObjectLiteralMembers:
                switch (token)
                {
                    case Kind.OpenBracketToken:
                    case Kind.AsteriskToken:
                    case Kind.DotDotDotToken:
                    case Kind.DotToken: // Not an object literal member, but don't want to close the object (see `tests/cases/fourslash/completionsDotInObjectLiteral.ts`)
                        return true;
                    default:
                        return isLiteralPropertyName();
                }
            case ParsingContext.RestProperties:
                return isLiteralPropertyName();
            case ParsingContext.ObjectBindingElements:
                return token == Kind.OpenBracketToken || token == Kind.DotDotDotToken || isLiteralPropertyName();
            case ParsingContext.ImportAttributes:
                return isImportAttributeName();
            case ParsingContext.HeritageClauseElement:
                // If we see `{ ... }` then only consume it as an expression if it is followed by `,` or `{`
                // That way we won't consume the body of a class in its heritage clause.
                if (token == Kind.OpenBraceToken)
                {
                    return isValidHeritageClauseObjectLiteral();
                }
                if (!inErrorRecovery)
                {
                    return isStartOfLeftHandSideExpression() && !isHeritageClauseExtendsOrImplementsKeyword();
                }
                // If we're in error recovery we tighten up what we're willing to match.
                // That way we don't treat something like "this" as a valid heritage clause
                // element during recovery.
                return isIdentifier() && !isHeritageClauseExtendsOrImplementsKeyword();
            case ParsingContext.VariableDeclarations:
                return isBindingIdentifierOrPrivateIdentifierOrPattern();
            case ParsingContext.ArrayBindingElements:
                return token == Kind.CommaToken || token == Kind.DotDotDotToken || isBindingIdentifierOrPrivateIdentifierOrPattern();
            case ParsingContext.TypeParameters:
                return token == Kind.InKeyword || token == Kind.ConstKeyword || isIdentifier();
            case ParsingContext.ArrayLiteralMembers:
                // Not an array literal member, but don't want to close the array (see `tests/cases/fourslash/completionsDotInArrayLiteralInObjectLiteral.ts`)
                if (token == Kind.CommaToken || token == Kind.DotToken)
                {
                    return true;
                }
                goto case ParsingContext.ArgumentExpressions;
            case ParsingContext.ArgumentExpressions:
                return token == Kind.DotDotDotToken || isStartOfExpression();
            case ParsingContext.Parameters:
                return isStartOfParameter(false /*isJSDocParameter*/);
            case ParsingContext.JSDocParameters:
                return isStartOfParameter(true /*isJSDocParameter*/);
            case ParsingContext.TypeArguments:
            case ParsingContext.TupleElementTypes:
                return token == Kind.CommaToken || isStartOfType(false /*inStartOfParameter*/);
            case ParsingContext.HeritageClauses:
                return isHeritageClause();
            case ParsingContext.ImportOrExportSpecifiers:
                // bail out if the next token is [FromKeyword StringLiteral].
                // That means we're in something like `import { from "mod"`. Stop here can give better error message.
                if (token == Kind.FromKeyword && lookAhead(static p => p.nextTokenIsTokenStringLiteral()))
                {
                    return false;
                }
                if (token == Kind.StringLiteral)
                {
                    return true; // For "arbitrary module namespace identifiers"
                }
                return tokenIsIdentifierOrKeyword(token);
            case ParsingContext.JsxAttributes:
                return tokenIsIdentifierOrKeyword(token) || token == Kind.OpenBraceToken;
            case ParsingContext.JsxChildren:
                return true;
            case ParsingContext.JSDocComment:
                return true;
        }
        throw new InvalidOperationException("Unhandled case in isListElement");
    }

    internal bool isListTerminator(ParsingContext kind)
    {
        if (token == Kind.EndOfFile)
        {
            return true;
        }
        switch (kind)
        {
            case ParsingContext.BlockStatements:
            case ParsingContext.SwitchClauses:
            case ParsingContext.TypeMembers:
            case ParsingContext.ClassMembers:
            case ParsingContext.EnumMembers:
            case ParsingContext.ObjectLiteralMembers:
            case ParsingContext.ObjectBindingElements:
            case ParsingContext.ImportOrExportSpecifiers:
            case ParsingContext.ImportAttributes:
                return token == Kind.CloseBraceToken;
            case ParsingContext.SwitchClauseStatements:
                return token == Kind.CloseBraceToken || token == Kind.CaseKeyword || token == Kind.DefaultKeyword;
            case ParsingContext.HeritageClauseElement:
                return token == Kind.OpenBraceToken || token == Kind.ExtendsKeyword || token == Kind.ImplementsKeyword;
            case ParsingContext.VariableDeclarations:
                // If we can consume a semicolon (either explicitly, or with ASI), then consider us done
                // with parsing the list of variable declarators.
                // In the case where we're parsing the variable declarator of a 'for-in' statement, we
                // are done if we see an 'in' keyword in front of us. Same with for-of
                // ERROR RECOVERY TWEAK:
                // For better error recovery, if we see an '=>' then we just stop immediately.  We've got an
                // arrow function here and it's going to be very unlikely that we'll resynchronize and get
                // another variable declaration.
                return canParseSemicolon() || token == Kind.InKeyword || token == Kind.OfKeyword || token == Kind.EqualsGreaterThanToken;
            case ParsingContext.TypeParameters:
                // Tokens other than '>' are here for better error recovery
                return token == Kind.GreaterThanToken || token == Kind.OpenParenToken || token == Kind.OpenBraceToken || token == Kind.ExtendsKeyword || token == Kind.ImplementsKeyword;
            case ParsingContext.ArgumentExpressions:
                // Tokens other than ')' are here for better error recovery
                return token == Kind.CloseParenToken || token == Kind.SemicolonToken;
            case ParsingContext.ArrayLiteralMembers:
            case ParsingContext.TupleElementTypes:
            case ParsingContext.ArrayBindingElements:
                return token == Kind.CloseBracketToken;
            case ParsingContext.JSDocParameters:
            case ParsingContext.Parameters:
            case ParsingContext.RestProperties:
                // Tokens other than ')' and ']' (the latter for index signatures) are here for better error recovery
                return token == Kind.CloseParenToken || token == Kind.CloseBracketToken /*|| token == ast.KindOpenBraceToken*/;
            case ParsingContext.TypeArguments:
                // All other tokens should cause the type-argument to terminate except comma token
                return token != Kind.CommaToken;
            case ParsingContext.HeritageClauses:
                return token == Kind.OpenBraceToken || token == Kind.CloseBraceToken;
            case ParsingContext.JsxAttributes:
                return token == Kind.GreaterThanToken || token == Kind.SlashToken;
            case ParsingContext.JsxChildren:
                return token == Kind.LessThanToken && lookAhead(static p => p.nextTokenIsSlash());
        }
        return false;
    }

    internal bool parseExpectedJSDoc(Kind kind)
    {
        if (token == kind)
        {
            nextTokenJSDoc();
            return true;
        }
        if (!isKeywordOrPunctuation(kind))
        {
            throw new InvalidOperationException("Invalid JSDoc kind: expected keyword or punctuation");
        }
        parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(kind));
        return false;
    }

    internal void parseExpectedMatchingBrackets(Kind openKind, Kind closeKind, bool openParsed, int openPosition)
    {
        if (token == closeKind)
        {
            nextToken();
            return;
        }
        var lastError = parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(closeKind));
        if (!openParsed)
        {
            return;
        }
        if (lastError != null)
        {
            var related = NewDiagnostic(null, CoreUtil.NewTextRange(openPosition, openPosition), Diagnostics.The_parser_expected_to_find_a_1_to_match_the_0_token_here, ScannerUtil.TokenToString(openKind), ScannerUtil.TokenToString(closeKind));
            lastError.AddRelatedInfo(related);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool parseOptional(Kind t)
    {
        if (token == t)
        {
            nextToken();
            return true;
        }
        return false;
    }

    internal bool parseExpected(Kind kind) => parseExpectedWithDiagnostic(kind, null, true);

    internal bool parseExpectedWithoutAdvancing(Kind kind) => parseExpectedWithDiagnostic(kind, null, false);

    internal bool parseExpectedWithDiagnostic(Kind kind, Message message, bool shouldAdvance)
    {
        if (token == kind)
        {
            if (shouldAdvance)
            {
                nextToken();
            }
            return true;
        }
        // Report specific message if provided with one.  Otherwise, report generic fallback message.
        if (message != null)
        {
            parseErrorAtCurrentToken(message);
        }
        else
        {
            parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(kind));
        }
        return false;
    }

    internal Node parseTokenNode()
    {
        var pos = nodePos();
        var kind = token;
        nextToken();
        return finishNode(factory.NewToken(kind), pos);
    }

    internal Node parseExpectedToken(Kind kind)
    {
        var t = parseOptionalToken(kind);
        if (t == null)
        {
            parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(kind));
            t = finishNode(factory.NewToken(kind), nodePos());
        }
        return t;
    }

    internal Node parseOptionalToken(Kind kind)
    {
        if (token == kind)
        {
            return parseTokenNode();
        }
        return null;
    }

    internal Node parseExpectedTokenJSDoc(Kind kind)
    {
        var optional = parseOptionalTokenJSDoc(kind);
        if (optional == null)
        {
            if (!isKeywordOrPunctuation(kind))
            {
                throw new InvalidOperationException("expected keyword or punctuation");
            }
            parseErrorAtCurrentToken(Diagnostics.X_0_expected, ScannerUtil.TokenToString(kind));
            optional = finishNode(factory.NewToken(kind), nodePos());
        }
        return optional;
    }

    internal Node parseOptionalTokenJSDoc(Kind kind)
    {
        if (token == kind)
        {
            return parseTokenNode();
        }
        return null;
    }
}

public static partial class ParserUtil
{
    /// <param name="previous">C#-only: the file before it was changed. With it, several threads can parse a large file.</param>
    /// <param name="names">C#-only: where the strings of the tokens come from. With those of the previous file, unchanged names stay the same objects.</param>
    public static SourceFile ParseSourceFile(
        SourceFileParseOptions opts, string sourceText, ScriptKind scriptKind, SourceFile previous = null, ConcurrentStringInterner names = null)
    {
        var p = Parser.getParser();
        try
        {
            p.initializeState(opts, sourceText, scriptKind, names);
            p.nextToken();
            if (p.scriptKind == ScriptKind.JSON)
            {
                return p.parseJSONText();
            }
            p.ahead = previous == null ? null : ParseAhead.Start(opts, sourceText, scriptKind, previous, names);
            return p.parseSourceFileWorker();
        }
        finally
        {
            p.ahead?.End();
            Parser.putParser(p);
        }
    }

    public static Node ParseIsolatedEntityName(string text)
    {
        var p = Parser.getParser();
        try
        {
            p.initializeState(default, text, ScriptKind.JS);
            p.nextToken();
            var entityName = p.parseEntityName(true, false, null);
            return p.token == Kind.EndOfFile && p.diagnostics.Count == 0 ? entityName : null;
        }
        finally
        {
            Parser.putParser(p);
        }
    }
}
