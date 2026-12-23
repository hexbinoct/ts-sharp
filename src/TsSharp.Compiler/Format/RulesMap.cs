// Ported from TypeScript v7.1.2: tsc/internal/format/rulesmap.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Formatting;

/// <summary>
/// The rules, indexed for "which rules apply between these two tokens?".
/// </summary>
/// <remarks>
/// <para>Go (and Strada) build a 167 x 167 table of rule lists, one per token pair, and keep each list ordered by
/// inserting every rule into one of six consecutive sub-buckets (<c>addRule</c>):</para>
/// <list type="number">
/// <item>Ignore rules with specific token combination</item>
/// <item>Ignore rules with any token combination</item>
/// <item>Context rules with specific token combination</item>
/// <item>Context rules with any token combination</item>
/// <item>Non-context rules with specific token combination</item>
/// <item>Non-context rules with any token combination</item>
/// </list>
/// <para>The sub-bucket of a rule depends on the rule alone, never on the token pair, so every one of those lists is a
/// subsequence of one global order: all rules, stably sorted by sub-bucket. Here that order is <see cref="Rules"/>, and
/// a set of rules is a 256-bit mask over it. A rule applies to a pair if the left token is in its left range and the
/// right token in its right range, so the bucket of a pair is the intersection of one mask per left token and one per
/// right token: 2 x 167 masks instead of 27,889 lists. The masks for the settings and for the kind of the context node
/// intersect the same way, which leaves few rules whose remaining predicates have to be evaluated.</para>
/// </remarks>
internal static class RulesMap
{
    /// <summary>All rules in application order: the bit number in a rule mask is the index here.</summary>
    internal static readonly Rule[] Rules;

    private static readonly Vector256<ulong>[] s_byLeftToken;
    private static readonly Vector256<ulong>[] s_byRightToken;

    /// <summary>For each kind of context node, the rules whose <see cref="ContextFacts.ContextNodeKindFacts"/> hold.</summary>
    private static readonly Vector256<ulong>[] s_byContextNodeKind;

    /// <summary>The rules that need both tokens on one line.</summary>
    private static readonly Vector256<ulong> s_needsSameLine;

    private enum RulesPosition
    {
        StopRulesSpecific = 0,
        StopRulesAny = 1,
        ContextRulesSpecific = 2,
        ContextRulesAny = 3,
        NoContextRulesSpecific = 4,
        NoContextRulesAny = 5,
    }

    static RulesMap()
    {
        RuleSpec[] specs = FormatUtil.getAllRules();
        Debug.Assert(specs.Length <= 256, "A rule mask has 256 bits.");

        Rules = new Rule[specs.Length];
        s_byLeftToken = new Vector256<ulong>[(int)Kind.LastToken + 1];
        s_byRightToken = new Vector256<ulong>[(int)Kind.LastToken + 1];
        s_byContextNodeKind = new Vector256<ulong>[(int)Kind.Count];

        int index = 0;
        for (RulesPosition position = RulesPosition.StopRulesSpecific; position <= RulesPosition.NoContextRulesAny; position++)
        {
            foreach (ref readonly RuleSpec spec in specs.AsSpan())
            {
                if (getPosition(spec) != position)
                {
                    continue;
                }
                Vector256<ulong> bit = Bit(index);
                Rules[index++] = spec.Rule;
                for (int token = 0; token <= (int)Kind.LastToken; token++)
                {
                    if (spec.LeftTokenRange.Contains((Kind)token))
                    {
                        s_byLeftToken[token] |= bit;
                    }
                    if (spec.RightTokenRange.Contains((Kind)token))
                    {
                        s_byRightToken[token] |= bit;
                    }
                }
                if ((spec.Rule.Context & ContextFacts.TokensAreOnSameLine) != 0)
                {
                    s_needsSameLine |= bit;
                }
            }
        }

        for (int kind = 0; kind < s_byContextNodeKind.Length; kind++)
        {
            ContextFacts missing = ContextFacts.ContextNodeKindFacts & ~FormatUtil.getContextNodeKindFacts((Kind)kind);
            s_byContextNodeKind[kind] = Select(missing, static (in rule, missing) => (rule.Context & missing) == 0);
        }
    }

    private static RulesPosition getPosition(in RuleSpec spec)
    {
        bool specific = spec.LeftTokenRange.IsSpecific && spec.RightTokenRange.IsSpecific;
        if ((spec.Rule.Action & RuleAction.StopAction) != 0)
        {
            return specific ? RulesPosition.StopRulesSpecific : RulesPosition.StopRulesAny;
        }
        if (spec.Rule.Context != ContextFacts.None || spec.Rule.Options != OptionFacts.None)
        {
            return specific ? RulesPosition.ContextRulesSpecific : RulesPosition.ContextRulesAny;
        }
        return specific ? RulesPosition.NoContextRulesSpecific : RulesPosition.NoContextRulesAny;
    }

    private static Vector256<ulong> Bit(int index) => Vector256<ulong>.Zero.WithElement(index >> 6, 1UL << (index & 63));

    private delegate bool RulePredicate<TState>(in Rule rule, TState state);

    private static Vector256<ulong> Select<TState>(TState state, RulePredicate<TState> predicate)
    {
        Vector256<ulong> result = default;
        for (int i = 0; i < Rules.Length; i++)
        {
            if (predicate(Rules[i], state))
            {
                result |= Bit(i);
            }
        }
        return result;
    }

    /// <summary>The rules whose settings predicates hold; computed once per request.</summary>
    internal static Vector256<ulong> RulesForOptions(OptionFacts facts) =>
        Select(facts, static (in rule, facts) => (rule.Options & ~facts) == 0);

    /// <summary>The rules of the bucket for a token pair, in application order (Go: <c>getRulesMap()[getRuleBucketIndex(left, right)]</c>).</summary>
    internal static Vector256<ulong> GetBucket(Kind left, Kind right)
    {
        Debug.Assert(left <= Kind.LastKeyword && right <= Kind.LastKeyword, "Must compute formatting context from tokens");
        return s_byLeftToken[(int)left] & s_byRightToken[(int)right];
    }

    /// <summary>The largest number of rules <see cref="getRules"/> can return: each one excludes all others of its group of actions.</summary>
    internal const int MaxAppliedRules = 32;

    /// <summary>Writes the indexes of the rules that apply to the current pair to <paramref name="rules"/> and returns their number.</summary>
    internal static int getRules(FormattingContext context, Span<byte> rules)
    {
        Vector256<ulong> bucket = GetBucket(context.currentTokenSpan.Kind, context.nextTokenSpan.Kind)
            & context.rulesForOptions
            & s_byContextNodeKind[(int)context.contextNode.Kind];
        if (!context.TokensAreOnSameLine())
        {
            bucket = Vector256.AndNot(bucket, s_needsSameLine);
        }

        int count = 0;
        var excluded = RuleAction.None;
        for (int word = 0; word < Vector256<ulong>.Count; word++)
        {
            for (ulong bits = bucket.GetElement(word); bits != 0; bits &= bits - 1)
            {
                int index = (word << 6) + BitOperations.TrailingZeroCount(bits);
                ref readonly Rule rule = ref Rules[index];
                if ((rule.Action & ~excluded) != 0 && context.Satisfies(rule.Context))
                {
                    rules[count++] = (byte)index;
                    excluded |= getRuleActionExclusion(rule.Action);
                }
            }
        }
        return count;
    }

    /// <summary>
    /// For a given rule action, gets a mask of other rule actions that
    /// cannot be applied at the same position.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static RuleAction getRuleActionExclusion(RuleAction ruleAction)
    {
        var mask = RuleAction.None;
        if ((ruleAction & (RuleAction.StopProcessingSpaceActions | RuleAction.ModifySpaceAction)) != 0)
        {
            mask |= RuleAction.ModifySpaceAction;
        }
        if ((ruleAction & (RuleAction.StopProcessingTokenActions | RuleAction.ModifyTokenAction)) != 0)
        {
            mask |= RuleAction.ModifyTokenAction;
        }
        return mask;
    }
}
