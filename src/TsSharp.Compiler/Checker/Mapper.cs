// Ported from TypeScript v7.1.2: tsc/internal/checker/mapper.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go embeds the TypeMapper kind header at offset zero of each concrete mapper and dispatches on the kind; here the
// concrete mappers derive from TypeMapper (via TypeMapperBase) and Map/MapsThisOnly switch on the same kind tag.
#nullable disable
using System;
using System.Runtime.CompilerServices;
using TsSharp.Core;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

// TypeMapper

public partial class TypeMapper
{
    internal TypeMapperKind kind;

    // C#-only: the hint of ArrayTypeMapper (see there). Beside kind it takes the padding that every mapper has anyway: in
    // ArrayTypeMapper it made each of them 8 bytes larger, 71 MB in type-fest.
    private protected int arrayHint;

    // The kind was just switched on, so the casts are Unsafe.As without castTypeMapper's second kind check.
    public Type Map(Type t)
    {
        switch (kind)
        {
            case TypeMapperKind.Simple:
                return Unsafe.As<SimpleTypeMapper>(this).Map(t);
            case TypeMapperKind.Array:
                return Unsafe.As<ArrayTypeMapper>(this).Map(t);
            case TypeMapperKind.ArrayToSingle:
                return Unsafe.As<ArrayToSingleTypeMapper>(this).Map(t);
            case TypeMapperKind.Deferred:
                return Unsafe.As<DeferredTypeMapper>(this).Map(t);
            case TypeMapperKind.Function:
                return Unsafe.As<FunctionTypeMapper>(this).Map(t);
            case TypeMapperKind.Merged:
                return Unsafe.As<MergedTypeMapper>(this).Map(t);
            case TypeMapperKind.Prepended:
                return Unsafe.As<PrependedTypeMapper>(this).Map(t);
            case TypeMapperKind.Appended:
                return Unsafe.As<AppendedTypeMapper>(this).Map(t);
            case TypeMapperKind.Composite:
                return Unsafe.As<CompositeTypeMapper>(this).Map(t);
            case TypeMapperKind.Inference:
                return Unsafe.As<InferenceTypeMapper>(this).Map(t);
            default:
                throw new InvalidOperationException("Invalid type mapper kind");
        }
    }

    public TypeMapperKind Kind() => kind;

    public bool MapsThisOnly()
    {
        switch (kind)
        {
            case TypeMapperKind.Simple:
                return castTypeMapper<SimpleTypeMapper>(this, TypeMapperKind.Simple).MapsThisOnly();
            case TypeMapperKind.Array:
                return castTypeMapper<ArrayTypeMapper>(this, TypeMapperKind.Array).MapsThisOnly();
            case TypeMapperKind.ArrayToSingle:
                return castTypeMapper<ArrayToSingleTypeMapper>(this, TypeMapperKind.ArrayToSingle).MapsThisOnly();
            case TypeMapperKind.Deferred:
                return castTypeMapper<DeferredTypeMapper>(this, TypeMapperKind.Deferred).MapsThisOnly();
            default:
                return false;
        }
    }
}

public enum TypeMapperKind : byte
{
    Unknown,
    Simple,
    Array,
    ArrayToSingle,
    Deferred,
    Function,
    Merged,
    Composite,
    Inference,
    // C#-only: a merged mapper of a mapper and one mapping, in one object instead of two. Only Map and the order of
    // types (compareTypeMappers) see the difference.
    Prepended,
    Appended,
}

public static partial class CheckerUtil
{
    // Each concrete mapper derives from TypeMapper.
    internal static T castTypeMapper<T>(TypeMapper m, TypeMapperKind kind) where T : TypeMapper
    {
        if (m.kind != kind)
        {
            throw new InvalidOperationException("Incorrect type mapper kind");
        }
        // SAFETY: Each kind is only assigned by the constructor of its concrete mapper, and every caller pairs T with
        // its kind.
        return System.Runtime.CompilerServices.Unsafe.As<T>(m);
    }

    // Factory functions

    internal static Type getMappedType(Type t, TypeMapper mapper) => mapper.Map(getNonDistributedTypeParameter(t));

    internal static TypeMapper newTypeMapper(Type[] sources, Type[] targets)
    {
        if ((sources?.Length ?? 0) == 1) // Go: len(nil) == 0
        {
            return newSimpleTypeMapper(sources[0], targets[0]);
        }
        return newArrayTypeMapper(sources, targets);
    }

    // The mapper keeps a copy of targets, unless it is a mapper for a single type.
    internal static TypeMapper newTypeMapper(Type[] sources, ReadOnlySpan<Type> targets) =>
        sources.Length == 1 ? newSimpleTypeMapper(sources[0], targets[0]) : newArrayTypeMapper(sources, targets.ToArray());

    internal static TypeMapper mergeTypeMappers(TypeMapper m1, TypeMapper m2)
    {
        if (m1 != null)
        {
            return newMergedTypeMapper(m1, m2);
        }
        return m2;
    }

    internal static TypeMapper prependTypeMapping(Type source, Type target, TypeMapper mapper)
    {
        if (mapper == null)
        {
            return newSimpleTypeMapper(getNonDistributedTypeParameter(source), target);
        }
        return new PrependedTypeMapper { kind = TypeMapperKind.Prepended, source = getNonDistributedTypeParameter(source), target = target, mapper = mapper };
    }

    internal static TypeMapper appendTypeMapping(TypeMapper mapper, Type source, Type target)
    {
        if (mapper == null)
        {
            return newSimpleTypeMapper(getNonDistributedTypeParameter(source), target);
        }
        return new AppendedTypeMapper { kind = TypeMapperKind.Appended, mapper = mapper, source = getNonDistributedTypeParameter(source), target = target };
    }

    internal static TypeMapper newSimpleTypeMapper(Type source, Type target)
    {
        var m = new SimpleTypeMapper();
        m.kind = TypeMapperKind.Simple;
        m.source = source;
        m.target = target;
        return m;
    }

    internal static TypeMapper newArrayTypeMapper(Type[] sources, Type[] targets)
    {
        var m = new ArrayTypeMapper();
        m.kind = TypeMapperKind.Array;
        m.sources = sources;
        m.targets = targets;
        return m;
    }

    internal static TypeMapper newArrayToSingleTypeMapper(Type[] sources, Type target)
    {
        var m = new ArrayToSingleTypeMapper();
        m.kind = TypeMapperKind.ArrayToSingle;
        m.sources = sources;
        m.target = target;
        return m;
    }

    internal static TypeMapper newDeferredTypeMapper(Type[] sources, Func<Type>[] targets)
    {
        var m = new DeferredTypeMapper();
        m.kind = TypeMapperKind.Deferred;
        m.sources = sources;
        m.targets = targets;
        return m;
    }

    internal static TypeMapper newFunctionTypeMapper(Func<Type, Type> fn)
    {
        var m = new FunctionTypeMapper();
        m.kind = TypeMapperKind.Function;
        m.fn = fn;
        return m;
    }

    internal static TypeMapper newMergedTypeMapper(TypeMapper m1, TypeMapper m2)
    {
        var m = new MergedTypeMapper();
        m.kind = TypeMapperKind.Merged;
        m.m1 = m1;
        m.m2 = m2;
        return m;
    }

    internal static TypeMapper newCompositeTypeMapper(Checker c, TypeMapper m1, TypeMapper m2)
    {
        var m = new CompositeTypeMapper();
        m.kind = TypeMapperKind.Composite;
        m.c = c;
        m.m1 = m1;
        m.m2 = m2;
        return m;
    }
}

public sealed partial class Checker
{
    internal TypeMapper combineTypeMappers(TypeMapper m1, TypeMapper m2)
    {
        if (m1 != null)
        {
            return newCompositeTypeMapper(this, m1, m2);
        }
        return m2;
    }

    internal Type mapTypeWithCompositeMapper(Type t, TypeMapper m1, TypeMapper m2)
    {
        if (m1 == null)
        {
            return getMappedType(t, m2);
        }
        var t1 = getMappedType(t, m1);
        if (t1 != t)
        {
            return instantiateType(t1, m2);
        }
        return getMappedType(t, m2);
    }

    // Maps forward-references to later types parameters to the empty object type.
    // This is used during inference when instantiating type parameter defaults.
    internal TypeMapper newBackreferenceMapper(InferenceContext context, int index)
    {
        var forwardInferences = context.inferences.AsSpan(index);
        var typeParameters = new Type[forwardInferences.Length];
        for (var i = 0; i < forwardInferences.Length; i++)
        {
            typeParameters[i] = forwardInferences[i].typeParameter;
        }
        return newArrayToSingleTypeMapper(typeParameters, unknownType);
    }

    internal TypeMapper initInferenceTypeMapper(InferenceTypeMapper m, InferenceContext n, bool fixing)
    {
        m.kind = TypeMapperKind.Inference;
        m.c = this;
        m.n = n;
        m.fixing = fixing;
        return m;
    }
}

// TypeMapperBase

public partial class TypeMapperBase : TypeMapper
{
    public new Type Map(Type t) => t;

    public new bool MapsThisOnly() => false;
}

// SimpleTypeMapper

public sealed partial class SimpleTypeMapper : TypeMapperBase
{
    internal Type source;
    internal Type target;

    public new Type Map(Type t)
    {
        if (t == source)
        {
            return target;
        }
        return t;
    }

    public new bool MapsThisOnly() => isThisTypeParameter(source);
}

// ArrayTypeMapper

public sealed partial class ArrayTypeMapper : TypeMapperBase
{
    internal Type[] sources;
    internal Type[] targets;

    // C#-only: the index after that of the last hit in a long list. A tuple type has a type parameter for each of its
    // elements, and they are mapped one after the other, mostly in order. Without the hint each search starts at the first
    // element, which is quadratic: in type-fest the type is at index 86 on average.
    //
    // Go returns the target of the first place of a type. The hint can only find the same one if no type stands twice in
    // the sources. Lists of type parameters are made unique where they are made, but rather than prove that for each list
    // that reaches a mapper, the first lookup checks it (hintUnchecked). A list with a type twice is searched from the
    // start, as in Go (hintOff). Any other value from 1 to the length is a place to look first; the search from the start
    // finds what it misses. The field is TypeMapper.arrayHint.
    private const int hintMin = 8;
    private const int hintUnchecked = 0;
    private const int hintOff = -1;

    public new Type Map(Type t)
    {
        // Locals, so the loop reads each field once and bounds-checks only sources (Go: ranging over a nil slice).
        var sources = this.sources;
        if (sources != null)
        {
            if (sources.Length >= hintMin && arrayHint != hintOff)
            {
                return MapLong(t, sources);
            }
            for (var i = 0; i < sources.Length; i++)
            {
                if (t == sources[i])
                {
                    return targets[i];
                }
            }
        }
        return t;
    }

    private Type MapLong(Type t, Type[] sources)
    {
        var i = arrayHint;
        if (i == hintUnchecked)
        {
            if (!hasDistinctIds(sources))
            {
                arrayHint = hintOff;
                return Map(t);
            }
            i = arrayHint = 1;
        }
        if (i > 0 && sources[i - 1] == t)
        {
            i--; // the same type again
        }
        else if (i == sources.Length || sources[i] != t)
        {
            i = 0;
            while (sources[i] != t)
            {
                i++;
                if (i == sources.Length)
                {
                    return t;
                }
            }
        }
        System.Diagnostics.Debug.Assert(Array.IndexOf(sources, t) == i);
        arrayHint = i + 1;
        return targets[i];
    }

    // Types of one checker have different ids, and no id is 0. An open table of ids on the stack: lists of type parameters
    // have a few hundred at most, and the rare longer one goes to a HashSet.
    private static bool hasDistinctIds(Type[] types)
    {
        if (types.Length > 1024)
        {
            var set = new System.Collections.Generic.HashSet<Type>(types.Length, System.Collections.Generic.ReferenceEqualityComparer.Instance);
            foreach (var t in types)
            {
                if (!set.Add(t))
                {
                    return false;
                }
            }
            return true;
        }
        var size = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)types.Length * 2);
        Span<uint> table = stackalloc uint[size];
        table.Clear();
        var mask = size - 1;
        foreach (var t in types)
        {
            var id = t.id;
            var slot = (int)(id * 0x9e3779b1u >> 16) & mask;
            while (table[slot] != 0)
            {
                if (table[slot] == id)
                {
                    return false;
                }
                slot = (slot + 1) & mask;
            }
            table[slot] = id;
        }
        return true;
    }

    public new bool MapsThisOnly() => (sources?.Length ?? 0) == 1 && isThisTypeParameter(sources[0]);
}

// ArrayToSingleTypeMapper

public sealed partial class ArrayToSingleTypeMapper : TypeMapperBase
{
    internal Type[] sources;
    internal Type target;

    public new Type Map(Type t)
    {
        // Go: slices.Contains. A reference-comparing loop rather than Array.IndexOf, which calls Object.Equals.
        foreach (var s in sources)
        {
            if (s == t)
            {
                return target;
            }
        }
        return t;
    }

    public new bool MapsThisOnly() => sources.Length == 1 && isThisTypeParameter(sources[0]);
}

// DeferredTypeMapper

public sealed partial class DeferredTypeMapper : TypeMapperBase
{
    internal Type[] sources;
    internal Func<Type>[] targets;

    public new Type Map(Type t)
    {
        var sources = this.sources;
        for (var i = 0; i < sources.Length; i++)
        {
            if (t == sources[i])
            {
                return targets[i]();
            }
        }
        return t;
    }

    public new bool MapsThisOnly() => sources.Length == 1 && isThisTypeParameter(sources[0]);
}

// FunctionTypeMapper

public sealed partial class FunctionTypeMapper : TypeMapperBase
{
    internal Func<Type, Type> fn;

    public new Type Map(Type t) => fn(t);
}

// MergedTypeMapper

public sealed partial class MergedTypeMapper : TypeMapperBase
{
    internal TypeMapper m1;
    internal TypeMapper m2;

    public new Type Map(Type t) => m2.Map(m1.Map(t));
}

// C#-only: MergedTypeMapper of SimpleTypeMapper(source, target) and mapper

public sealed partial class PrependedTypeMapper : TypeMapperBase
{
    internal Type source;
    internal Type target;
    internal TypeMapper mapper;

    public new Type Map(Type t) => mapper.Map(t == source ? target : t);
}

// C#-only: MergedTypeMapper of mapper and SimpleTypeMapper(source, target)

public sealed partial class AppendedTypeMapper : TypeMapperBase
{
    internal TypeMapper mapper;
    internal Type source;
    internal Type target;

    public new Type Map(Type t)
    {
        var mapped = mapper.Map(t);
        return mapped == source ? target : mapped;
    }
}

// CompositeTypeMapper

public sealed partial class CompositeTypeMapper : TypeMapperBase
{
    internal Checker c;
    internal TypeMapper m1;
    internal TypeMapper m2;

    public new Type Map(Type t)
    {
        var t1 = m1.Map(t);
        if (t1 != t)
        {
            return c.instantiateType(t1, m2);
        }
        return m2.Map(t);
    }
}

// InferenceTypeMapper

public sealed partial class InferenceTypeMapper : TypeMapperBase
{
    internal Checker c;
    internal InferenceContext n;
    internal bool fixing;

    public new Type Map(Type t)
    {
        var inferences = n.inferences;
        for (var i = 0; i < inferences.Length; i++)
        {
            var inference = inferences[i];
            if (t == inference.typeParameter)
            {
                if (fixing && !inference.isFixed)
                {
                    // Before we commit to a particular inference (and thus lock out any further inferences),
                    // we infer from any intra-expression inference sites we have collected.
                    c.inferFromIntraExpressionSites(n);
                    clearCachedInferences(n.inferences);
                    inference.isFixed = true;
                }
                return c.getInferredType(n, i);
            }
        }
        return t;
    }
}
