// Ported from TypeScript v7.1.2: tsc/internal/debug
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace TsSharp.Core;

/// <summary>Thrown when an internal compiler invariant fails (Go: panic from debug.Assert/Fail).</summary>
public sealed class DebugFailureException(string message) : Exception(message);

/// <summary>Always-on assertions, mirroring tsgo's internal/debug package. Never remove an assertion.</summary>
public static class Debug
{
    public static void Assert([DoesNotReturnIf(false)] bool condition, string? message = null,
        [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) Fail(message ?? ("False expression: " + expression));
    }

    public static void AssertIsDefined<T>([NotNull] T? value, string? message = null) where T : class
    {
        if (value is null) Fail(message ?? "Expected value to be defined");
    }

    [DoesNotReturn]
    public static void Fail(string message) => throw new DebugFailureException("Debug Failure. " + message);

    [DoesNotReturn]
    public static T Fail<T>(string message) => throw new DebugFailureException("Debug Failure. " + message);

    /// <summary>Go: <c>debug.FailBadSyntaxKind(node, message...)</c>.</summary>
    [DoesNotReturn]
    public static void FailBadSyntaxKind(TsSharp.Ast.Node node, string? message = null) =>
        Fail((message ?? "Unexpected node.") + "\nNode " + node.KindString() + " was unexpected.");

    [DoesNotReturn]
    public static void AssertNever(object? value, string? message = null) =>
        Fail((message ?? "Illegal value:") + " " + value);
}
