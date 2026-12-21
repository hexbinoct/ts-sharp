// Ported from TypeScript v7.1.2: tsc/internal/transformers/estransforms/definitions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Core;

namespace TsSharp.Transformers.EsTransforms;

public static partial class EsTransformsUtil
{
    internal static readonly TransformerFactory esDecoratorAndClassFields = TransformersUtil.Chain(newESDecoratorTransformer, newClassFieldsTransformer);
    public static readonly TransformerFactory NewESNextTransformer = TransformersUtil.Chain(newUsingDeclarationTransformer, esDecoratorAndClassFields);
    // 2026: no new downlevel syntax
    // 2025: only module system syntax (import attributes, json modules), untransformed regex modifiers
    // 2024: no new downlevel syntax
    // 2023: no new downlevel syntax
    // 2022: class static blocks and class fields are handled by newClassFieldsTransformer
    public static readonly TransformerFactory NewES2021Transformer = TransformersUtil.Chain(NewESNextTransformer, newLogicalAssignmentTransformer);
    public static readonly TransformerFactory NewES2020Transformer = TransformersUtil.Chain(NewES2021Transformer, newNullishCoalescingTransformer, newOptionalChainTransformer);
    public static readonly TransformerFactory NewES2019Transformer = TransformersUtil.Chain(NewES2020Transformer, newOptionalCatchTransformer);
    public static readonly TransformerFactory NewES2018Transformer = TransformersUtil.Chain(NewES2019Transformer, newObjectRestSpreadTransformer, newforawaitTransformer, newTaggedTemplateLiftRestrictionTransformer);
    public static readonly TransformerFactory NewES2017Transformer = TransformersUtil.Chain(NewES2018Transformer, newAsyncTransformer);
    public static readonly TransformerFactory NewES2016Transformer = TransformersUtil.Chain(NewES2017Transformer, newExponentiationTransformer);

    public static Transformer GetESTransformer(TransformOptions opts)
    {
        var options = opts.CompilerOptions;
        switch (options.GetEmitScriptTarget())
        {
            case ScriptTarget.ESNext:
                return esDecoratorAndClassFields(opts);
            case ScriptTarget.ES2026:
            case ScriptTarget.ES2025:
            case ScriptTarget.ES2024:
            case ScriptTarget.ES2023:
            case ScriptTarget.ES2022:
            case ScriptTarget.ES2021:
                return NewESNextTransformer(opts);
            case ScriptTarget.ES2020:
                return NewES2021Transformer(opts);
            case ScriptTarget.ES2019:
                return NewES2020Transformer(opts);
            case ScriptTarget.ES2018:
                return NewES2019Transformer(opts);
            case ScriptTarget.ES2017:
                return NewES2018Transformer(opts);
            case ScriptTarget.ES2016:
                return NewES2017Transformer(opts);
            default: // other, older, option, transform maximally
                return NewES2016Transformer(opts);
        }
    }
}
