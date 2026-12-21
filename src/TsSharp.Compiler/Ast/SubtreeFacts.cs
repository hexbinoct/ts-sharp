// Ported from TypeScript v7.1.2: tsc/internal/ast/subtreefacts.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;

namespace TsSharp.Ast;

// Go constants are named SubtreeContains*/SubtreeExclusions*/SubtreeFacts*; the C# members keep the full Go
// name except for the SubtreeFacts-prefixed ones (SubtreeFactsNone -> SubtreeFacts.None,
// SubtreeFactsComputed -> SubtreeFacts.Computed).
[Flags]
public enum SubtreeFacts : uint
{
    // Facts
    // - Flags used to indicate that a node or subtree contains syntax relevant to a specific transform

    SubtreeContainsTypeScript = 1u << 0,
    SubtreeContainsJsx = 1u << 1,
    SubtreeContainsESDecorators = 1u << 2,
    SubtreeContainsUsing = 1u << 3,
    SubtreeContainsClassStaticBlocks = 1u << 4,
    SubtreeContainsESClassFields = 1u << 5,
    SubtreeContainsLogicalAssignments = 1u << 6,
    SubtreeContainsNullishCoalescing = 1u << 7,
    SubtreeContainsOptionalChaining = 1u << 8,
    SubtreeContainsMissingCatchClauseVariable = 1u << 9,
    SubtreeContainsESObjectRestOrSpread = 1u << 10, // subtree has a `...` somewhere inside it, never cleared
    SubtreeContainsForAwaitOrAsyncGenerator = 1u << 11,
    SubtreeContainsAnyAwait = 1u << 12,
    SubtreeContainsExponentiationOperator = 1u << 13,

    // Markers
    // - Flags used to indicate that a node or subtree contains a particular kind of syntax.

    SubtreeContainsLexicalThis = 1u << 14,
    SubtreeContainsLexicalSuper = 1u << 15,
    SubtreeContainsRestOrSpread = 1u << 16, // marker on any `...` - cleared on binding pattern exit
    SubtreeContainsObjectRestOrSpread = 1u << 17, // marker on any `{...x}` - cleared on most scope exits
    SubtreeContainsAwait = 1u << 18,
    SubtreeContainsDynamicImport = 1u << 19,
    SubtreeContainsClassFields = 1u << 20,
    SubtreeContainsDecorators = 1u << 21,
    SubtreeContainsIdentifier = 1u << 22,
    SubtreeContainsPrivateIdentifierInExpression = 1u << 23,
    SubtreeContainsInvalidTemplateEscape = 1u << 24,

    Computed = 1u << 25, // NOTE: This should always be last
    None = 0,

    // Aliases (unused, for documentation purposes only - correspond to combinations in transformers/estransforms/definitions.go)

    SubtreeContainsESNext = SubtreeContainsESDecorators | SubtreeContainsUsing,
    SubtreeContainsES2022 = SubtreeContainsClassStaticBlocks | SubtreeContainsESClassFields,
    SubtreeContainsES2021 = SubtreeContainsLogicalAssignments,
    SubtreeContainsES2020 = SubtreeContainsNullishCoalescing | SubtreeContainsOptionalChaining,
    SubtreeContainsES2019 = SubtreeContainsMissingCatchClauseVariable,
    SubtreeContainsES2018 = SubtreeContainsESObjectRestOrSpread | SubtreeContainsForAwaitOrAsyncGenerator | SubtreeContainsInvalidTemplateEscape,
    SubtreeContainsES2017 = SubtreeContainsAnyAwait,
    SubtreeContainsES2016 = SubtreeContainsExponentiationOperator,

    // Scope Exclusions
    // - Bitmasks that exclude flags from propagating out of a specific context
    //   into the subtree flags of their container.

    SubtreeExclusionsNode = Computed,
    SubtreeExclusionsEraseable = ~SubtreeContainsTypeScript,
    SubtreeExclusionsOuterExpression = SubtreeExclusionsNode,
    SubtreeExclusionsPropertyAccess = SubtreeExclusionsNode,
    SubtreeExclusionsElementAccess = SubtreeExclusionsNode,
    SubtreeExclusionsArrowFunction = SubtreeExclusionsNode | SubtreeContainsAwait | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsFunction = SubtreeExclusionsNode | SubtreeContainsLexicalThis | SubtreeContainsLexicalSuper | SubtreeContainsAwait | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsConstructor = SubtreeExclusionsNode | SubtreeContainsLexicalThis | SubtreeContainsLexicalSuper | SubtreeContainsAwait | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsMethod = SubtreeExclusionsNode | SubtreeContainsLexicalThis | SubtreeContainsLexicalSuper | SubtreeContainsAwait | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsAccessor = SubtreeExclusionsNode | SubtreeContainsLexicalThis | SubtreeContainsLexicalSuper | SubtreeContainsAwait | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsProperty = SubtreeExclusionsNode | SubtreeContainsLexicalThis | SubtreeContainsLexicalSuper,
    SubtreeExclusionsClass = SubtreeExclusionsNode,
    SubtreeExclusionsModule = SubtreeExclusionsNode | SubtreeContainsLexicalThis | SubtreeContainsLexicalSuper,
    SubtreeExclusionsObjectLiteral = SubtreeExclusionsNode | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsArrayLiteral = SubtreeExclusionsNode,
    SubtreeExclusionsCall = SubtreeExclusionsNode,
    SubtreeExclusionsNew = SubtreeExclusionsNode,
    SubtreeExclusionsVariableDeclarationList = SubtreeExclusionsNode | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsParameter = SubtreeExclusionsNode,
    SubtreeExclusionsCatchClause = SubtreeExclusionsNode | SubtreeContainsObjectRestOrSpread,
    SubtreeExclusionsBindingPattern = SubtreeExclusionsNode | SubtreeContainsRestOrSpread,

    // Masks
    // - Additional bitmasks

    SubtreeContainsLexicalThisOrSuper = SubtreeContainsLexicalThis | SubtreeContainsLexicalSuper,
}

public static partial class AstUtil
{
    internal static SubtreeFacts propagateEraseableSyntaxListSubtreeFacts(NodeList children) =>
        children != null ? SubtreeFacts.SubtreeContainsTypeScript : SubtreeFacts.None;

    internal static SubtreeFacts propagateEraseableSyntaxSubtreeFacts(Node child) =>
        child != null ? SubtreeFacts.SubtreeContainsTypeScript : SubtreeFacts.None;

    internal static SubtreeFacts propagateObjectBindingElementSubtreeFacts(Node child)
    {
        var facts = propagateSubtreeFacts(child);
        if ((facts & SubtreeFacts.SubtreeContainsRestOrSpread) != 0)
        {
            facts &= ~SubtreeFacts.SubtreeContainsRestOrSpread;
            facts |= SubtreeFacts.SubtreeContainsObjectRestOrSpread | SubtreeFacts.SubtreeContainsESObjectRestOrSpread;
        }
        return facts;
    }

    internal static SubtreeFacts propagateBindingElementSubtreeFacts(Node child) =>
        propagateSubtreeFacts(child) & ~SubtreeFacts.SubtreeContainsRestOrSpread;

    internal static SubtreeFacts propagateSubtreeFacts(Node child)
    {
        if (child == null)
        {
            return SubtreeFacts.None;
        }
        return child.propagateSubtreeFacts();
    }

    internal static SubtreeFacts propagateNodeListSubtreeFacts(NodeList children, Func<Node, SubtreeFacts> propagate)
    {
        if (children == null)
        {
            return SubtreeFacts.None;
        }
        var facts = SubtreeFacts.None;
        foreach (var child in children.Nodes)
        {
            facts |= propagate(child);
        }
        return facts;
    }

    internal static SubtreeFacts propagateModifierListSubtreeFacts(ModifierList children)
    {
        if (children == null)
        {
            return SubtreeFacts.None;
        }
        return propagateNodeListSubtreeFacts(children, propagateSubtreeFacts);
    }
}
