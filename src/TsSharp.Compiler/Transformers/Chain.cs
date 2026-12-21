// Ported from TypeScript v7.1.2: tsc/internal/transformers/chain.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.TsPath;

namespace TsSharp.Transformers;

internal sealed class chainedTransformer : Transformer
{
    internal Transformer[] components;

    internal Node visit(Node node)
    {
        if (node.Kind != Kind.SourceFile)
        {
            throw new InvalidOperationException("Chained transform passed non-sourcefile initial node");
        }
        var result = node.AsSourceFile();
        foreach (var t in components)
        {
            result = t.TransformSourceFile(result);
        }
        return result.AsNode();
    }
}

public sealed class TransformOptions
{
    public EmitContext Context;
    public CompilerOptions CompilerOptions;
    public ReferenceResolver Resolver;
    public EmitResolver EmitResolver;
    public Func<HasFileName, ModuleKind> GetEmitModuleFormatOfFile;
    public ExtensionRewrite[] ContentMapperExtensionRewrites;
    public Func<RootedFilePath, string> ContentMapperExtensionForFileName;
    public CaseSensitivity CaseSensitivity;
}

/// <summary>Go: <c>type TransformerFactory = func(opt *TransformOptions) *Transformer</c>.</summary>
public delegate Transformer TransformerFactory(TransformOptions opt);

public static partial class TransformersUtil
{
    /// <summary>
    /// Chains transforms in left-to-right order, running them one at a time in order (as opposed to interleaved at each node)
    /// - the resulting combined transform only operates on SourceFile nodes
    /// </summary>
    public static TransformerFactory Chain(params ReadOnlySpan<TransformerFactory> transforms)
    {
        if (transforms.Length < 2)
        {
            if (transforms.Length == 0)
            {
                throw new InvalidOperationException("Expected some number of transforms to chain, but got none");
            }
            return transforms[0];
        }
        var factories = transforms.ToArray();
        return opt =>
        {
            var constructed = new List<Transformer>(factories.Length);
            foreach (var t in factories)
            {
                // TODO: flatten nested chains?
                var result = t(opt);
                if (result != null)
                {
                    constructed.Add(result);
                }
            }
            switch (constructed.Count)
            {
                case 0:
                    return null;
                case 1:
                    return constructed[0];
            }
            var ch = new chainedTransformer { components = constructed.ToArray() };
            return ch.NewTransformer(ch.visit, opt.Context);
        };
    }
}
