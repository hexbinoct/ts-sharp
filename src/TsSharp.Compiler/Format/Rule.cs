// Ported from TypeScript v7.1.2: tsc/internal/format/rule.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Ast;

namespace TsSharp.Formatting;

[Flags]
internal enum RuleAction : byte
{
    None = 0,
    StopProcessingSpaceActions = 1 << 0,
    StopProcessingTokenActions = 1 << 1,
    InsertSpace = 1 << 2,
    InsertNewLine = 1 << 3,
    DeleteSpace = 1 << 4,
    DeleteToken = 1 << 5,
    InsertTrailingSemicolon = 1 << 6,

    StopAction = StopProcessingSpaceActions | StopProcessingTokenActions,
    ModifySpaceAction = InsertSpace | InsertNewLine | DeleteSpace,
    ModifyTokenAction = DeleteToken | InsertTrailingSemicolon,
}

internal enum RuleFlags : byte
{
    None = 0,
    CanDeleteNewLines = 1,
}

/// <summary>
/// A rule takes a two tokens (left/right) and a particular context
/// for which you're meant to look at them. You then declare what should the
/// whitespace annotation be between these tokens via the action param.
/// </summary>
/// <remarks>
/// Go: <c>ruleImpl</c>, whose context is a slice of predicate functions called one after the other for every rule of a
/// bucket. Here a rule names its predicates as two sets of bits: those that depend on the settings only
/// (<see cref="Options"/>, known once per request) and those that depend on the token pair (<see cref="Context"/>,
/// each computed at most once per pair). The predicates are pure and the rule needs all of them, so neither the order
/// nor the caching can change which rules apply.
/// </remarks>
internal readonly struct Rule(string debugName, OptionFacts options, ContextFacts context, RuleAction action, RuleFlags flags)
{
    internal readonly string DebugName = debugName;
    internal readonly OptionFacts Options = options;
    internal readonly ContextFacts Context = context;
    internal readonly RuleAction Action = action;
    internal readonly RuleFlags Flags = flags;

    public override string ToString() => DebugName;
}

/// <summary>
/// Go: <c>tokenRange</c>, a slice of kinds. Here a set of token kinds (<see cref="Kind.FirstToken"/> to
/// <see cref="Kind.LastToken"/>, 167 bits), so membership is a bit test and "any token except" is a set difference.
/// </summary>
internal readonly struct TokenRange
{
    private readonly ulong _bits0, _bits1, _bits2;

    /// <summary>Whether the range lists its tokens (Go: <c>isSpecific</c>); specific rules come before "any token" rules.</summary>
    internal readonly bool IsSpecific;

    private TokenRange(ulong bits0, ulong bits1, ulong bits2, bool isSpecific)
    {
        _bits0 = bits0;
        _bits1 = bits1;
        _bits2 = bits2;
        IsSpecific = isSpecific;
    }

    internal static TokenRange From(params ReadOnlySpan<Kind> tokens)
    {
        Span<ulong> bits = [0, 0, 0];
        foreach (Kind token in tokens)
        {
            bits[(int)token >> 6] |= 1UL << ((int)token & 63);
        }
        return new TokenRange(bits[0], bits[1], bits[2], isSpecific: true);
    }

    internal static TokenRange FromRange(Kind start, Kind end)
    {
        Span<ulong> bits = [0, 0, 0];
        for (Kind token = start; token <= end; token++)
        {
            bits[(int)token >> 6] |= 1UL << ((int)token & 63);
        }
        return new TokenRange(bits[0], bits[1], bits[2], isSpecific: true);
    }

    internal bool Contains(Kind token) => ((((int)token >> 6) switch { 0 => _bits0, 1 => _bits1, 2 => _bits2, _ => 0 }) >> ((int)token & 63) & 1) != 0;

    internal TokenRange Union(TokenRange other) => new(_bits0 | other._bits0, _bits1 | other._bits1, _bits2 | other._bits2, IsSpecific);

    internal TokenRange Except(params ReadOnlySpan<Kind> tokens)
    {
        TokenRange other = From(tokens);
        return new TokenRange(_bits0 & ~other._bits0, _bits1 & ~other._bits1, _bits2 & ~other._bits2, IsSpecific);
    }

    internal TokenRange WithSpecific(bool isSpecific) => new(_bits0, _bits1, _bits2, isSpecific);

    public static implicit operator TokenRange(Kind token) => From(token);

    public static implicit operator TokenRange(Kind[] tokens) => From(tokens);
}

/// <summary>Go: <c>ruleSpec</c>.</summary>
internal readonly record struct RuleSpec(TokenRange LeftTokenRange, TokenRange RightTokenRange, Rule Rule);
