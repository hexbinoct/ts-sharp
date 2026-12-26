// C#-only (no Go counterpart): the functions of a large file are bound by several threads.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Binding;

/// <summary>
/// What is inside of a function or method has a control flow and symbols of its own: binding it changes nothing outside, apart from
/// what the binder collects (<see cref="Part"/>). So the binder of the file declares the function, and leaves the inside to another
/// thread. At the end everything is put together in the order in which one binder would have found it.
/// </summary>
internal sealed class BindParts
{
    /// <summary>For tests: how small files and parts may be, and how many functions were bound in parts.</summary>
    [ThreadStatic]
    internal static (int minLength, int partLength)? t_limits;
    internal static int FunctionsInParts;

    /// <summary>In UTF-16 units.</summary>
    private const int DefaultMinLength = Parsing.ParseAhead.DefaultMinLength;
    private const int DefaultPartLength = 8 << 10;
    private const int MaxHelpers = 7;

    /// <summary>One or more functions, one directly after the other in the order of the binder.</summary>
    private sealed class Part
    {
        internal readonly List<Node> Functions = [];
        internal int Length;

        /// <summary>What the binder of the file had collected before this part.</summary>
        internal Node LastContainerBefore;
        internal int DiagnosticsBefore, ExpandoAssignmentsBefore, PatternAmbientModulesBefore;

        /// <summary>The containers that it found after this part.</summary>
        internal Node FirstContainerAfter, LastContainerAfter;

        /// <summary>Null until it has ended.</summary>
        internal Binder Binder;
        internal List<Node> FunctionsWithErrors, ArrowFunctionsWithThis;
    }

    private readonly Binder _binder;
    private readonly int _partLength;
    private readonly int _maxHelpers = Math.Min(Environment.ProcessorCount - 1, MaxHelpers);
    private readonly List<Part> _parts = [];
    private readonly ConcurrentQueue<Part> _queue = new();
    private int _helpers;

    /// <summary>The last part, to which functions can be added. No thread has it yet.</summary>
    private Part _open;

    private readonly Lock _lock = new();
    private readonly ManualResetEventSlim _allDone = new();
    private int _unfinished = 1; // The binder of the file.
    private ExceptionDispatchInfo _error;

    private BindParts(Binder binder, int partLength)
    {
        _binder = binder;
        _partLength = partLength;
    }

    /// <summary>Null if it is not worth it.</summary>
    internal static BindParts Create(Binder binder)
    {
        (int minLength, int partLength) = t_limits ?? (DefaultMinLength, DefaultPartLength);
        // In JavaScript, more than declarations declares something.
        return binder.file.Text().Length >= minLength && Environment.ProcessorCount > 1 && binder.file.ScriptKind is ScriptKind.TS or ScriptKind.TSX && !AstUtil.IsInJSFile(binder.file.AsNode())
            ? new BindParts(binder, partLength) : null;
    }

    /// <summary>Takes a node that has just been declared, if its inside can be bound by itself.</summary>
    internal bool TryAdd(Node node)
    {
        int length = node.End() - node.Pos();
        switch (node.Kind)
        {
            // Not constructors: their parameters can declare properties of the class.
            case Kind.FunctionDeclaration or Kind.MethodDeclaration or Kind.GetAccessor or Kind.SetAccessor:
                break;
            case Kind.ArrowFunction or Kind.FunctionExpression:
                // What is called right away belongs to the control flow around it. Most of the others are short, and there are many.
                if (length < _partLength / 4 || AstUtil.GetImmediatelyInvokedFunctionExpression(node) is not null) return false;
                break;
            default:
                return false;
        }
        // This binder state stays as it is while a file is bound, once it is true. If it is not, the inside could change it.
        if (!_binder.hasFlowEffects) return false;
        Node body = node.Body();
        if (body is null || body.Kind != Kind.Block || length > 2 * _partLength && HasFunctions(body)) return false;

        if (_open is null || _open.Length + length > 2 * _partLength || !IsNextTo(_open))
        {
            Close();
            if (length < _partLength / 32) return false;
            if (_parts.Count > 0) (_parts[^1].FirstContainerAfter, _parts[^1].LastContainerAfter) = (_binder.firstContainer, _binder.lastContainer);
            _open = new Part
            {
                LastContainerBefore = _binder.lastContainer,
                DiagnosticsBefore = _binder.bindDiagnostics?.Count ?? 0,
                ExpandoAssignmentsBefore = _binder.expandoAssignments?.Count ?? 0,
                PatternAmbientModulesBefore = _binder.patternAmbientModules?.Count ?? 0,
                Binder = _binder.createForPart(),
            };
            _parts.Add(_open);
            _binder.lastContainer = null;
            _binder.firstContainer = null;
        }
        _open.Functions.Add(node);
        _open.Length += length;
        if (_open.Length >= _partLength) Close();
        return true;
    }

    /// <summary>Its functions can be left to others, one by one.</summary>
    private bool HasFunctions(Node body)
    {
        foreach (Node statement in body.Statements())
        {
            if (statement.Kind == Kind.FunctionDeclaration) return true;
            if (statement.Kind is Kind.VariableStatement or Kind.ExpressionStatement or Kind.ReturnStatement or Kind.ClassDeclaration
                && statement.End() - statement.Pos() >= _partLength / 4)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The binder has found nothing since, but for the declarations of functions.</summary>
    private bool IsNextTo(Part part) =>
        _binder.lastContainer is null && _binder.container == part.Binder.container && _binder.blockScopeContainer == part.Binder.blockScopeContainer
        && (_binder.bindDiagnostics?.Count ?? 0) == part.DiagnosticsBefore && (_binder.expandoAssignments?.Count ?? 0) == part.ExpandoAssignmentsBefore
        && (_binder.patternAmbientModules?.Count ?? 0) == part.PatternAmbientModulesBefore;

    /// <summary>Gives the last part to another thread.</summary>
    private void Close()
    {
        if (_open is null) return;
        Interlocked.Increment(ref _unfinished);
        _queue.Enqueue(_open);
        _open = null;
        if (Volatile.Read(ref _helpers) < _maxHelpers)
        {
            Interlocked.Increment(ref _helpers);
            ThreadPool.UnsafeQueueUserWorkItem(static parts =>
            {
                parts.BindQueued();
                Interlocked.Decrement(ref parts._helpers);
            }, this, preferLocal: false);
        }
    }

    private void BindQueued()
    {
        while (_queue.TryDequeue(out Part part))
        {
            try
            {
                foreach (Node function in part.Functions)
                {
                    part.Binder.seenParseError = false;
                    part.Binder.seenThisKeyword = false;
                    part.Binder.bindInside(function);
                    if (part.Binder.seenThisKeyword) (part.ArrowFunctionsWithThis ??= []).Add(function);
                    if (part.Binder.seenParseError) (part.FunctionsWithErrors ??= []).Add(function);
                }
            }
            catch (Exception ex)
            {
                lock (_lock) _error ??= ExceptionDispatchInfo.Capture(ex);
            }
            Finish();
        }
    }

    private void Finish()
    {
        if (Interlocked.Decrement(ref _unfinished) == 0) _allDone.Set();
    }

    /// <summary>Binds what no other thread has begun with, and waits for the others. Nobody touches the tree after that.</summary>
    internal void Wait()
    {
        Close();
        BindQueued();
        Finish();
        _allDone.Wait();
    }

    /// <summary>Puts together what the binders have collected. After <see cref="Wait"/>.</summary>
    internal void Join()
    {
        _error?.Throw();
        if (_parts.Count == 0) return;
        Binder file = _binder;
        var all = Binder.create();
        int diagnostics = 0, expandoAssignments = 0, patternAmbientModules = 0;
        Node last = _parts[0].LastContainerBefore;
        for (int i = 0; i < _parts.Count; i++)
        {
            Part part = _parts[i];
            Binder inside = part.Binder;
            Append(ref all.bindDiagnostics, file.bindDiagnostics, ref diagnostics, part.DiagnosticsBefore, inside.bindDiagnostics);
            Append(ref all.expandoAssignments, file.expandoAssignments, ref expandoAssignments, part.ExpandoAssignmentsBefore, inside.expandoAssignments);
            Append(ref all.patternAmbientModules, file.patternAmbientModules, ref patternAmbientModules, part.PatternAmbientModulesBefore, inside.patternAmbientModules);
            file.symbolCount += inside.symbolCount;
            file.emitFlags |= inside.emitFlags;
            if (inside.notConstEnumOnlyModules is not null) (file.notConstEnumOnlyModules ??= []).UnionWith(inside.notConstEnumOnlyModules);

            // Every function is a container.
            Link(last, inside.firstContainer);
            last = inside.lastContainer;
            (Node first, Node end) = i + 1 < _parts.Count ? (part.FirstContainerAfter, part.LastContainerAfter) : (file.firstContainer, file.lastContainer);
            if (first is not null)
            {
                Link(last, first);
                last = end;
            }
            foreach (Node function in part.FunctionsWithErrors ?? [])
            {
                for (Node node = function.Parent; node is not null && (node.Flags & NodeFlags.ThisNodeOrAnySubNodesHasError) == 0; node = node.Parent) node.Flags |= NodeFlags.ThisNodeOrAnySubNodesHasError;
            }
            foreach (Node function in part.ArrowFunctionsWithThis ?? []) NoteThis(function.Parent);
        }
        Append(ref all.bindDiagnostics, file.bindDiagnostics, ref diagnostics, file.bindDiagnostics?.Count ?? 0, null);
        Append(ref all.expandoAssignments, file.expandoAssignments, ref expandoAssignments, file.expandoAssignments?.Count ?? 0, null);
        Append(ref all.patternAmbientModules, file.patternAmbientModules, ref patternAmbientModules, file.patternAmbientModules?.Count ?? 0, null);
        (file.bindDiagnostics, file.expandoAssignments, file.patternAmbientModules) = (all.bindDiagnostics, all.expandoAssignments, all.patternAmbientModules);
        file.lastContainer = last;
        file.file.AsNode().Flags |= file.emitFlags;
        if (t_limits is not null)
        {
            foreach (Part part in _parts) Interlocked.Add(ref FunctionsInParts, part.Functions.Count);
        }

        // As at the end of bindContainer.
        static void NoteThis(Node node)
        {
            for (; node is not null; node = node.Parent)
            {
                ContainerFlags flags = BinderUtil.GetContainerFlags(node);
                if ((flags & (ContainerFlags.IsControlFlowContainer | ContainerFlags.IsInterface)) == 0) continue;
                node.Flags |= NodeFlags.ContainsThis;
                if ((flags & ContainerFlags.PropagatesThisKeyword) == 0) return;
            }
        }

        static void Link(Node container, Node next)
        {
            if (container is not null) container.LocalsContainerData().NextContainer = next;
        }

        static void Append<T>(ref List<T> all, List<T> outside, ref int done, int before, List<T> inside)
        {
            if (before > done) (all ??= []).AddRange(outside.GetRange(done, before - done));
            done = before;
            if (inside is not null) (all ??= []).AddRange(inside);
        }
    }
}

public sealed partial class Binder
{
    /// <summary>Null, or what is left to other threads.</summary>
    internal BindParts parts;

    /// <summary>The first one since the last part, if there is one.</summary>
    internal Node firstContainer;

    /// <summary>A binder in the state of this one.</summary>
    internal Binder createForPart()
    {
        var part = (Binder)MemberwiseClone();
        part.bindFunc = part.bind;
        part.parts = null;
        part.symbolExtraArena = new();
        part.firstContainer = null;
        part.lastContainer = null;
        part.emitFlags = NodeFlags.None;
        part.symbolCount = 0;
        part.notConstEnumOnlyModules = null;
        part.expandoAssignments = null;
        part.patternAmbientModules = null;
        part.bindDiagnostics = null;
        return part;
    }

    /// <summary>What <see cref="bind"/> does after a function was declared.</summary>
    internal void bindInside(Node function)
    {
        var thisNodeOrAnySubnodesHasError = (function.Flags & NodeFlags.ThisNodeHasError) != 0;
        bindContainer(function, BinderUtil.GetContainerFlags(function));
        if (thisNodeOrAnySubnodesHasError || seenParseError)
        {
            function.Flags |= NodeFlags.ThisNodeOrAnySubNodesHasError;
            seenParseError = true;
        }
    }
}
