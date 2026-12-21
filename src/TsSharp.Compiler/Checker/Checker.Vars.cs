// Ported from TypeScript v7.1.2: tsc/internal/checker — the package-level variables of checker.go, flow.go, jsx.go and
// services.go (data shared by several lane 13 parts, so declared by the foundation).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // checker.go:1827
    internal static readonly Func<Dictionary<string, Symbol>> primitiveTypeAliasSuggestions = CoreUtil.Memoize(() =>
    {
        var result = new Dictionary<string, Symbol>(6);
        foreach (var (primitive, builtin) in new (string, string)[]
        {
            ("string", "String"),
            ("number", "Number"),
            ("boolean", "Boolean"),
            ("object", "Object"),
            ("bigint", "BigInt"),
            ("symbol", "Symbol"),
        })
        {
            var sym = AstUtil.NewSymbol();
            sym.SetFlags(SymbolFlags.TypeAlias | SymbolFlags.Transient);
            sym.SetName(primitive);
            result[builtin] = sym;
        }
        return result;
    });

    // flow.go:635
    internal static readonly Dictionary<string, TypeFacts> typeofNEFacts = new()
    {
        ["string"] = TypeFacts.TypeofNEString,
        ["number"] = TypeFacts.TypeofNENumber,
        ["bigint"] = TypeFacts.TypeofNEBigInt,
        ["boolean"] = TypeFacts.TypeofNEBoolean,
        ["symbol"] = TypeFacts.TypeofNESymbol,
        ["undefined"] = TypeFacts.NEUndefined,
        ["object"] = TypeFacts.TypeofNEObject,
        ["function"] = TypeFacts.TypeofNEFunction,
    };

    // flow.go:1663
    internal static readonly CacheHashKey nonDottedNameCacheKey = (CacheHashKey)Xxh3.HashString128("?");

    // services.go:934
    internal static readonly HashSet<string> knownGenericTypeNames =
    [
        "Array", "ArrayLike", "ReadonlyArray", "Promise", "PromiseLike", "Iterable", "IterableIterator", "AsyncIterable",
        "Set", "WeakSet", "ReadonlySet", "Map", "WeakMap", "ReadonlyMap", "Partial", "Required", "Readonly", "Pick",
        "Omit", "NonNullable",
    ];
}

/// <summary>Go: <c>var JsxNames = struct{...}{...}</c> (jsx.go:42).</summary>
public static class JsxNames
{
    public const string JSX = "JSX";
    public const string IntrinsicElements = "IntrinsicElements";
    public const string ElementClass = "ElementClass";
    public const string ElementAttributesPropertyNameContainer = "ElementAttributesProperty";
    public const string ElementChildrenAttributeNameContainer = "ElementChildrenAttribute";
    public const string Element = "Element";
    public const string ElementType = "ElementType";
    public const string IntrinsicAttributes = "IntrinsicAttributes";
    public const string IntrinsicClassAttributes = "IntrinsicClassAttributes";
    public const string LibraryManagedAttributes = "LibraryManagedAttributes";
}

/// <summary>Go: <c>var ReactNames = struct{...}{...}</c> (jsx.go:66).</summary>
public static class ReactNames
{
    public const string Fragment = "Fragment";
}
