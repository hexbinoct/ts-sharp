// C#-only (no Go counterpart): a large file that was changed a little is parsed by several threads.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Scanning;

namespace TsSharp.Parsing;

/// <summary>
/// The tree of the text before an edit tells where statements probably begin in the new text. Other threads parse some of
/// them ahead, from the end of the file on, while the parser of the file comes from its beginning.
/// <para>
/// The old tree is only a guess, and nothing depends on it. When the parser is about to parse an element of a list, and its
/// position, its state and the current token are exactly those that a run of elements was parsed with, then it would now do
/// the same work again and get the same nodes: it takes them, and goes on behind them. If anything differs, or if there was
/// an error in the run, it parses by itself. So the result is that of one thread.
/// </para>
/// </summary>
internal sealed class ParseAhead
{
    /// <summary>In UTF-16 units. A smaller file is parsed and bound in a millisecond.</summary>
    internal const int DefaultMinLength = 24 << 10;

    /// <summary>A run is parsed in 0.2 ms or so: long enough to be worth it, and short enough to wait for its end.</summary>
    internal const int DefaultRunLength = 8 << 10;
    private const int MaxHelpers = 7;

    /// <summary>
    /// For tests: how small files and runs may be, whether all runs are parsed before the parser of the file begins (else it is
    /// a matter of luck which are used), and how many runs were taken over.
    /// </summary>
    [ThreadStatic]
    internal static (int minLength, int runLength, bool comesFirst)? t_limits;
    internal static int RunsTaken;

    private sealed class Run
    {
        internal const int Free = 0, Claimed = 1, Done = 2, Failed = 3;

        internal int Start;
        internal int End;
        internal ParsingContext Kind;
        internal int ParsingContexts;
        internal NodeFlags ContextFlags;

        private int _state;

        // The result.
        internal Node[] Nodes;
        internal ScannerState First; // At the first token.
        internal ScannerState Last; // At the token after the run.
        internal JSDocInfo[] JSDocs;
        internal Set<int> NotParenthesizedArrow;
        internal NodeFlags SourceFlags;
        internal int IdentifierCount, NodeCount, TextCount;
        internal bool HasAwaitIdentifier;

        internal bool TryClaim() => Interlocked.CompareExchange(ref _state, Claimed, Free) == Free;

        internal void Finish(bool isDone)
        {
            lock (this)
            {
                Volatile.Write(ref _state, isDone ? Done : Failed);
                Monitor.Pulse(this);
            }
        }

        /// <summary>For the parser of the file, when another thread has claimed this.</summary>
        internal bool WaitForEnd()
        {
            var spin = new SpinWait();
            while (Volatile.Read(ref _state) == Claimed && !spin.NextSpinWillYield) spin.SpinOnce();
            if (Volatile.Read(ref _state) == Claimed)
            {
                lock (this)
                {
                    while (_state == Claimed) Monitor.Wait(this);
                }
            }
            return Volatile.Read(ref _state) == Done;
        }
    }

    private readonly SourceFileParseOptions _opts;
    private readonly string _text;
    private readonly ScriptKind _scriptKind;
    private readonly ConcurrentStringInterner _names;
    private readonly List<Run> _runs = [];

    /// <summary>The first run that is not behind the parser of the file.</summary>
    private int _current;

    /// <summary>Where that one starts.</summary>
    internal int NextStart { get; private set; }

    /// <summary>Runs from here on have a thread that parses them.</summary>
    private int _claimedByHelpers;
    private volatile bool _hasEnded;

    private ParseAhead(SourceFileParseOptions opts, string text, ScriptKind scriptKind, ConcurrentStringInterner names)
    {
        _opts = opts;
        _text = text;
        _scriptKind = scriptKind;
        _names = names;
    }

    /// <summary>Null if it is not worth it.</summary>
    internal static ParseAhead Start(SourceFileParseOptions opts, string text, ScriptKind scriptKind, SourceFile previous, ConcurrentStringInterner names)
    {
        (int minLength, int runLength, bool comesFirst) = t_limits ?? (DefaultMinLength, DefaultRunLength, false);
        int helpers = Math.Min(Environment.ProcessorCount - 1, MaxHelpers);
        // In JavaScript, a comment can change the tree of what is around it.
        if (text.Length < minLength || helpers <= 0 || previous is null || scriptKind is not (ScriptKind.TS or ScriptKind.TSX) || previous.ScriptKind != scriptKind) return null;
        var ahead = new ParseAhead(opts, text, scriptKind, names);
        new RunFinder(ahead._runs, previous, text, runLength).Find();
        if (ahead._runs.Count < 2) return null;
        ahead._claimedByHelpers = ahead._runs.Count;
        ahead.NextStart = ahead._runs[0].Start;
        if (comesFirst)
        {
            ahead.Help();
            return ahead;
        }
        // The first run is for the parser of the file itself.
        for (int i = Math.Min(helpers, ahead._runs.Count - 1); i > 0; i--)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static ahead => ahead.Help(), ahead, preferLocal: false);
        }
        return ahead;
    }

    /// <summary>The file is parsed. What is not finished is not needed any more.</summary>
    internal void End() => _hasEnded = true;

    // ---- the other threads -------------------------------------------------------------------------------------------

    private void Help()
    {
        Parser p = null;
        while (!_hasEnded)
        {
            int i = Interlocked.Decrement(ref _claimedByHelpers);
            // If somebody else has it, the parser of the file is there or behind it.
            if (i < 0 || !_runs[i].TryClaim()) break;
            bool isDone = false;
            try
            {
                if (p is null)
                {
                    p = Parser.getParser();
                    p.initializeState(_opts, _text, _scriptKind, _names);
                }
                isDone = Parse(p, _runs[i]);
            }
            catch (Exception)
            {
                // The parser of the file will find the same mistake, on a thread where someone handles it.
                p = null;
                break;
            }
            finally
            {
                _runs[i].Finish(isDone);
            }
        }
        if (p is not null) Parser.putParser(p);
    }

    /// <summary>False if there is an error, or something else that needs what came before.</summary>
    private bool Parse(Parser p, Run run)
    {
        p.startRun(run.ParsingContexts, run.ContextFlags, _text, run.Start);
        run.First = p.scanner.Mark();
        var list = p.rentNodeList();
        while (p.nodePos() < run.End && !p.isListTerminator(run.Kind))
        {
            if (_hasEnded || !p.isListElement(run.Kind, false /*inErrorRecovery*/)) return false;
            list.Add(run.Kind switch
            {
                ParsingContext.SourceElements => p.parseToplevelStatement(0),
                ParsingContext.BlockStatements => p.parseStatement(),
                _ => p.parseClassElement(),
            });
            if (!p.isRunClean()) return false;
        }
        if (list.Count == 0) return false;
        run.Nodes = p.toArrayAndReturn(list);
        run.Last = p.scanner.Mark();
        run.JSDocs = p.jsdocInfos.Count == 0 ? null : p.jsdocInfos.ToArray();
        run.NotParenthesizedArrow = p.notParenthesizedArrow;
        run.SourceFlags = p.sourceFlags;
        run.IdentifierCount = p.identifierCount;
        run.NodeCount = p.factory.nodeCount;
        run.TextCount = p.factory.textCount;
        run.HasAwaitIdentifier = p.statementHasAwaitIdentifier;
        return true;
    }

    // ---- the parser of the file ---------------------------------------------------------------------------------------

    /// <summary>Adds the elements of a run that begins at the current position, and moves the parser behind it. False if there is none.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal bool TryTake(Parser p, ParsingContext kind, List<Node> list)
    {
        int pos = p.nodePos();
        // Those that the parser has passed without taking them.
        for (; NextStart < pos; MoveOn()) _runs[_current].TryClaim();
        if (NextStart != pos) return false;
        Run run = _runs[_current];
        MoveOn();
        // Nobody has begun with it.
        if (run.TryClaim()) return false;
        if (run.Kind != kind || run.ParsingContexts != p.parsingContexts || run.ContextFlags != p.contextFlags
            || !p.canTakeRun(run.Start) || !run.WaitForEnd() || !IsAt(p, run.First))
        {
            return false;
        }

        list.AddRange(run.Nodes);
        p.scanner.MoveTo(run.First, run.Last);
        p.token = run.Last.token;
        if (run.JSDocs is not null) p.jsdocInfos.AddRange(run.JSDocs);
        if (run.NotParenthesizedArrow is not null)
        {
            p.notParenthesizedArrow ??= new Set<int>();
            foreach (int position in run.NotParenthesizedArrow.Keys()) p.addNotParenthesizedArrow(position);
        }
        p.sourceFlags |= run.SourceFlags;
        p.identifierCount += run.IdentifierCount;
        p.factory.nodeCount += run.NodeCount;
        p.factory.textCount += run.TextCount;
        p.statementHasAwaitIdentifier |= run.HasAwaitIdentifier;
        run.Nodes = null;
        if (t_limits is not null) Interlocked.Increment(ref RunsTaken);
        return true;
    }

    private void MoveOn()
    {
        _current++;
        NextStart = _current < _runs.Count ? _runs[_current].Start : int.MaxValue;
    }

    private static bool IsAt(Parser p, in ScannerState first)
    {
        ref readonly ScannerState st = ref p.scanner.st;
        return st.token == first.token && st.pos == first.pos && st.fullStartPos == first.fullStartPos && st.tokenStart == first.tokenStart
            && st.tokenFlags == first.tokenFlags && st.skipJSDocLeadingAsterisks == first.skipJSDocLeadingAsterisks;
    }

    // ---- the guess ----------------------------------------------------------------------------------------------------

    /// <summary>Walks through the old tree, into what is too large for one run.</summary>
    private struct RunFinder(List<Run> runs, SourceFile previous, string text, int runLength)
    {
        /// <summary>How much is the same at the beginning and at the end of both texts.</summary>
        private int _prefix, _suffix;
        private int _oldLength;

        internal void Find()
        {
            string old = previous.Text();
            _oldLength = old.Length;
            _prefix = old.AsSpan().CommonPrefixLength(text);
            int rest = Math.Min(old.Length, text.Length) - _prefix;
            ReadOnlySpan<char> oldEnd = old.AsSpan(old.Length - rest), newEnd = text.AsSpan(text.Length - rest);
            // There is no method for the end. (An edit is short, so what differs is found in one or two steps.)
            while (_suffix < rest)
            {
                int length = Math.Min(rest - _suffix, 1024);
                ReadOnlySpan<char> oldPart = oldEnd.Slice(rest - _suffix - length, length), newPart = newEnd.Slice(rest - _suffix - length, length);
                if (!oldPart.SequenceEqual(newPart))
                {
                    while (oldPart[length - 1] == newPart[length - 1])
                    {
                        length--;
                        _suffix++;
                    }
                    break;
                }
                _suffix += length;
            }
            FindIn(previous.Statements, ParsingContext.SourceElements, 0, previous.FileName().IsDeclarationFile() ? NodeFlags.Ambient : NodeFlags.None);
        }

        /// <summary>Where this was in the old text, or -1 if it was changed.</summary>
        private readonly int NewPosition(int pos) => pos <= _prefix ? pos : pos >= _oldLength - _suffix ? pos + text.Length - _oldLength : -1;

        private readonly void FindIn(NodeList list, ParsingContext kind, int outerContexts, NodeFlags contextFlags)
        {
            int contexts = outerContexts | 1 << (int)kind;
            Run run = null;
            foreach (Node node in list.Nodes)
            {
                int start = NewPosition(node.Pos()), end = NewPosition(node.End());
                bool isChanged = start < 0 || end < 0 || node.Pos() <= _prefix && node.End() > _prefix;
                if (isChanged || node.End() - node.Pos() > 2 * runLength)
                {
                    run = null;
                    if (node.End() - node.Pos() > 2 * runLength) Descend(node, contexts);
                    else if (!isChanged) runs.Add(NewRun(start, end));
                    continue;
                }
                // A node with length 0, or one that a comment was made into.
                if (start == end || run is not null && run.End != start) run = null;
                if (start == end) continue;
                if (run is null) runs.Add(run = NewRun(start, end));
                else run.End = end;
                if (run.End - run.Start >= runLength) run = null;
            }

            Run NewRun(int start, int end) => new() { Start = start, End = end, Kind = kind, ParsingContexts = contexts, ContextFlags = contextFlags };
        }

        private readonly void Descend(Node node, int contexts)
        {
            if (AstUtil.IsClassLike(node))
            {
                NodeFlags flags = node.Flags & NodeFlags.ContextFlags;
                // As in parseClassDeclarationOrExpression.
                if ((contexts & 1 << (int)ParsingContext.SourceElements) != 0
                    && (contexts & (1 << (int)ParsingContext.BlockStatements | 1 << (int)ParsingContext.SwitchClauseStatements)) == 0
                    && AstUtil.HasSyntacticModifier(node, ModifierFlags.Export))
                {
                    flags |= NodeFlags.AwaitContext;
                }
                FindIn(node.ClassLikeData().Members, ParsingContext.ClassMembers, contexts, flags);
                return;
            }
            var visitor = new Descender { Finder = this, Parent = node, Contexts = contexts };
            node.ForEachChild(ref visitor);
        }

        private struct Descender : INodeVisitor
        {
            internal RunFinder Finder;
            internal Node Parent;
            internal int Contexts;

            public readonly bool Visit(Node node)
            {
                if (node.End() - node.Pos() <= 2 * Finder.RunLength) return false;
                if (node.Kind is Kind.Block or Kind.ModuleBlock)
                {
                    Finder.FindIn(node.StatementList(), ParsingContext.BlockStatements, Contexts, node.Flags & NodeFlags.ContextFlags);
                    return false;
                }
                // The list of the parent that the node is in. A wrong guess only means that a run is not used.
                int list = Parent.Kind switch
                {
                    Kind.CallExpression or Kind.NewExpression when node != Parent.Expression() => 1 << (int)ParsingContext.ArgumentExpressions,
                    Kind.VariableDeclarationList => 1 << (int)ParsingContext.VariableDeclarations,
                    Kind.ObjectLiteralExpression => 1 << (int)ParsingContext.ObjectLiteralMembers,
                    Kind.ArrayLiteralExpression => 1 << (int)ParsingContext.ArrayLiteralMembers,
                    Kind.CaseBlock => 1 << (int)ParsingContext.SwitchClauses,
                    Kind.CaseClause or Kind.DefaultClause => 1 << (int)ParsingContext.SwitchClauseStatements,
                    Kind.JsxElement or Kind.JsxFragment => 1 << (int)ParsingContext.JsxChildren,
                    Kind.JsxAttributes => 1 << (int)ParsingContext.JsxAttributes,
                    _ => 0,
                };
                Finder.Descend(node, Contexts | list);
                return false;
            }
        }

        private readonly int RunLength => runLength;
    }
}

public sealed partial class Parser
{
    /// <summary>Null, or what other threads parse of this file.</summary>
    internal ParseAhead ahead;

    /// <summary>The largest position in <see cref="notParenthesizedArrow"/>.</summary>
    private int maxNotParenthesizedArrow;

    internal void addNotParenthesizedArrow(int position)
    {
        notParenthesizedArrow ??= new Set<int>();
        notParenthesizedArrow.Add(position);
        maxNotParenthesizedArrow = Math.Max(maxNotParenthesizedArrow, position);
    }

    /// <summary>The state that a parser has when it comes to an element of a list, with nothing in what it collects.</summary>
    internal void startRun(int parsingContexts, NodeFlags contextFlags, string text, int start)
    {
        this.parsingContexts = parsingContexts;
        this.contextFlags = contextFlags;
        diagnostics.Clear();
        jsdocInfos.Clear();
        possibleAwaitSpans.Clear();
        reparseList = null;
        reparsedClones.Clear();
        sourceFlags = NodeFlags.None;
        hasParseError = false;
        statementHasAwaitIdentifier = false;
        identifierCount = 0;
        factory.nodeCount = 0;
        factory.textCount = 0;
        notParenthesizedArrow = null;
        maxNotParenthesizedArrow = 0;
        scanner.SetText(text);
        scanner.ResetPos(start);
        token = Kind.Unknown;
        nextToken();
    }

    internal bool isRunClean() =>
        diagnostics.Count == 0 && jsDiagnostics.Count == 0 && jsdocDiagnostics.Count == 0 && !hasParseError && possibleAwaitSpans.Count == 0
        && reparseList is null && reparsedClones.Count == 0 && commonJSModuleIndicator is null && !jsdocHasCommonJSConstruct;

    /// <summary>
    /// False if there is an error at the current token, or if this part was parsed already, as something else that it turned out
    /// not to be: then the parser knows something about it.
    /// </summary>
    internal bool canTakeRun(int start) =>
        !hasParseError && reparseList is null && (notParenthesizedArrow is null || maxNotParenthesizedArrow < start) && scanner.textEnd == sourceText.Length;
}
