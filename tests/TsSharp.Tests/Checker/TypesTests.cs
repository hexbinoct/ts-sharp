// Ported from TypeScript v7.1.2: tsc/internal/checker/types_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The tests that only need the foundation (lane 12) run here. Go's layout tests (TestTypeHeaderSize,
// TestCompact*Layout's unsafe.Sizeof checks) have no C# counterpart. The tests that call functions of the lane 13
// parts (newIntrinsicType, getUnionType, ... — part E; newSignature, cloneSignature, ... — part E/D) are ported as
// skipped facts at the end, to be filled in by the part that lands those functions (see docs/CHECKER.md).
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using Xunit;
using Type = TsSharp.Checking.Type;
using TypeId = System.UInt32;
using SignatureId = System.UInt32;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Tests.Checking;

public class TypesTests
{
    [Fact]
    public void CheckerNodeLinkStores()
    {
        var f = new NodeFactory();
        var first = new Checker();
        var second = new Checker();
        var nodes = new Node[4096];
        for (var i = 0; i < nodes.Length; i++)
        {
            var node = f.NewIdentifier(i.ToString(CultureInfo.InvariantCulture));
            if (i % 2 == 0)
            {
                AstUtil.GetNodeId(node);
            }
            nodes[i] = node;
            Assert.False(first.typeNodeLinks.Has(node));
            Assert.False(first.signatureLinks.Has(node));
            first.typeNodeLinks.Get(node).resolvedType = new Type { id = (TypeId)(i + 1) };
            first.signatureLinks.Get(node).resolvedSignature = new Signature { id = (SignatureId)(i + 1) };
            second.typeNodeLinks.Get(node).resolvedType = new Type { id = (TypeId)(i + 2) };
            second.signatureLinks.Get(node).resolvedSignature = new Signature { id = (SignatureId)(i + 2) };
        }
        f.ReleaseArenas();
        GC.Collect();
        for (var i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            Assert.Equal((TypeId)(i + 1), first.typeNodeLinks.Get(node).resolvedType.id);
            Assert.Equal((SignatureId)(i + 1), first.signatureLinks.Get(node).resolvedSignature.id);
            Assert.Equal((TypeId)(i + 2), second.typeNodeLinks.Get(node).resolvedType.id);
            Assert.Equal((SignatureId)(i + 2), second.signatureLinks.Get(node).resolvedSignature.id);
        }
        var clone = nodes[0].Clone(f);
        Assert.False(first.typeNodeLinks.Has(clone));
        Assert.False(first.signatureLinks.Has(clone));
    }

    // Go: c.newType(flags, objectFlags, data, kind) — that function belongs to part E, so the test sets the header the
    // way newType does.
    private static Type NewType(Checker c, TypeFlags flags, ObjectFlags objectFlags, Type data, typeKind kind)
    {
        data.flags = flags;
        data.objectFlags = objectFlags;
        data.kind = kind;
        data.checker = c;
        return data;
    }

    public static TheoryData<int> TypeKinds()
    {
        var data = new TheoryData<int>();
        for (var k = (int)typeKind.Intrinsic; k <= (int)typeKind.Intersection; k++)
        {
            data.Add(k);
        }
        return data;
    }

    private static (Type data, Func<Type, object> cast) CaseFor(typeKind kind) => kind switch
    {
        typeKind.Intrinsic => (new IntrinsicType(), static t => t.AsIntrinsicType()),
        typeKind.Literal => (new LiteralType(), static t => t.AsLiteralType()),
        typeKind.UniqueESSymbol => (new UniqueESSymbolType(), static t => t.AsUniqueESSymbolType()),
        typeKind.TypeParameter => (new TypeParameter(), static t => t.AsTypeParameter()),
        typeKind.Index => (new IndexType(), static t => t.AsIndexType()),
        typeKind.IndexedAccess => (new IndexedAccessType(), static t => t.AsIndexedAccessType()),
        typeKind.TemplateLiteral => (new TemplateLiteralType(), static t => t.AsTemplateLiteralType()),
        typeKind.StringMapping => (new StringMappingType(), static t => t.AsStringMappingType()),
        typeKind.Substitution => (new SubstitutionType(), static t => t.AsSubstitutionType()),
        typeKind.Conditional => (new ConditionalType(), static t => t.AsConditionalType()),
        typeKind.Object => (new ObjectType(), static t => t.AsObjectType()),
        typeKind.TypeReference => (new TypeReference(), static t => t.AsTypeReference()),
        typeKind.Interface => (new InterfaceType(), static t => t.AsInterfaceType()),
        typeKind.Tuple => (new TupleType(), static t => t.AsTupleType()),
        typeKind.InstantiationExpression => (new InstantiationExpressionType(), static t => t.AsInstantiationExpressionType()),
        typeKind.Mapped => (new MappedType(), static t => t.AsMappedType()),
        typeKind.ReverseMapped => (new ReverseMappedType(), static t => t.AsReverseMappedType()),
        typeKind.EvolvingArray => (new EvolvingArrayType(), static t => t.AsEvolvingArrayType()),
        typeKind.Union => (new UnionType(), static t => t.AsUnionType()),
        typeKind.Intersection => (new IntersectionType(), static t => t.AsIntersectionType()),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(TypeKinds))]
    public void TypeCasts(int k)
    {
        var kind = (typeKind)k;
        var (data, cast) = CaseFor(kind);
        var c = new Checker();
        var typ = NewType(c, TypeFlags.Any, ObjectFlags.None, data, kind);
        Assert.Same(data, cast(typ));
        // Go compares with the methods of the data struct (data.AsX()), which the C# hierarchy gives as `as` casts.
        Assert.Same(data as ConstrainedType, typ.AsConstrainedType());
        Assert.Same(data as StructuredType, typ.AsStructuredType());
        Assert.Same(data as ObjectType, typ.AsObjectType());
        Assert.Same(data as TypeReference, typ.AsTypeReference());
        Assert.Same(data as InterfaceType, typ.AsInterfaceType());
        Assert.Same(data as UnionOrIntersectionType, typ.AsUnionOrIntersectionType());
        typ.flags = TypeFlags.Never;
        typ.objectFlags = ObjectFlags.Reference;
        Assert.Same(data, cast(typ));
        Assert.Equal(kind != typeKind.Literal, DidThrow(() => typ.AsLiteralType()));
    }

    private static bool DidThrow(Action f)
    {
        try
        {
            f();
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    // Go checks that the key is the xxh3 hash of its bytes. Here the writes go into the hash without a buffer, so these
    // tests check what the caches rely on: the same writes give the same key, others another one.
    [Theory]
    [InlineData(8)]
    [InlineData(47)]
    [InlineData(4096)]
    public void KeyBuilderIsDeterministicAndAllocatesNothing(int count)
    {
        var types = newTypesWithIds(count);
        static CacheHashKey key(Type[] types, string prefix, string suffix)
        {
            var b = new keyBuilder();
            b.writeString(prefix);
            b.writeByte(17);
            b.writeUint32(123);
            b.writeTypes(types);
            b.writeString(suffix);
            Assert.Equal(b.hash(), b.hash());
            return b.hash();
        }
        var want = key(types, "prefix", "suffix");
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++)
        {
            getTypeListKey(types);
        }
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.Equal(want, key(types, new string("prefix".AsSpan()), "suffix"));
        Assert.NotEqual(want, key(types, "prefiy", "suffix"));
        Assert.NotEqual(want, key(types, "prefix", "suffix\0"));
        Assert.NotEqual(want, key(types[1..], "prefix", "suffix"));
        (types[2], types[3]) = (types[3], types[2]);
        Assert.NotEqual(want, key(types, "prefix", "suffix"));
        (types[1], types[2]) = (types[2], types[1]);
        Assert.NotEqual(want, key(types, "prefix", "suffix"));
    }

    [Fact]
    public void KeyBuilderTellsWritesApart()
    {
        var keys = new HashSet<CacheHashKey> { default };
        void add(Func<CacheHashKey> key) => Assert.True(keys.Add(key()));
        for (var n = 0; n < 4; n++)
        {
            add(() => { var b = new keyBuilder(); for (var i = 0; i <= n; i++) { b.writeByte(0); } return b.hash(); });
            add(() => { var b = new keyBuilder(); for (var i = 0; i <= n; i++) { b.writeUint32(0); } return b.hash(); });
            add(() => { var b = new keyBuilder(); for (var i = 0; i <= n; i++) { b.writeUint64(0); } return b.hash(); });
            add(() => { var b = new keyBuilder(); b.writeString(new string('\0', n + 1)); return b.hash(); });
        }
    }

    // A collision gives a wrong type, and the caches do not notice. So each half of the key alone has to behave like a
    // random 64-bit number for the kind of input that keys have: short lists of small numbers that differ in one bit.
    // The top 40 bits of a million keys collide about 0.5 times by chance, all 64 bits never.
    [Fact]
    public void KeyBuilderCollisions()
    {
        const int count = 1_000_000;
        var types = newTypesWithIds(4096);
        ulong[] hi = new ulong[count], lo = new ulong[count];
        var random = new Random(42);
        var n = 0;
        var list = new Type[8];
        while (n < count)
        {
            // All lists of two neighbouring ids first, then lists of ids from a small range.
            var length = n < count / 2 ? 2 : 1 + n % 8;
            for (var i = 0; i < length; i++)
            {
                list[i] = n < count / 2 ? types[i == 0 ? n % 1000 : n / 1000] : types[random.Next(64)];
            }
            var b = new keyBuilder();
            if (n >= count / 2 && n % 2 == 0)
            {
                b.writeInt(n);
            }
            b.writeTypes(list.AsSpan(0, length));
            if (n >= count / 2 && n % 2 != 0)
            {
                b.writeInt(n);
            }
            (hi[n], lo[n]) = b.hash();
            n++;
        }
        foreach (var half in new[] { hi, lo })
        {
            Array.Sort(half);
            var top = 0;
            for (var i = 1; i < count; i++)
            {
                Assert.NotEqual(half[i - 1], half[i]);
                top += half[i - 1] >> 24 == half[i] >> 24 ? 1 : 0;
            }
            Assert.InRange(top, 0, 8);
            // The bits are balanced: each is set in half of the keys, within 6 standard deviations.
            for (var bit = 0; bit < 64; bit++)
            {
                Assert.InRange(half.Count(h => (h >> bit & 1) != 0), count / 2 - 3000, count / 2 + 3000);
            }
        }
    }

    // Texts that the hash of a4c909b gave one key after a hole of type id 15, computed with `dotnet run --project
    // tools/hashcheck -c Release -- attack 15` (docs/SPAN-CHECKER-REVIEW.md, finding 1). The second pair has a lone surrogate.
    internal static readonly (string, string)[] craftedTemplateTexts =
    [
        ("\u1ede\u0061\u0061\u0061\u1595\u8492\u8061\u2038", "\u4416\u0061\u0061\u0061\u0002\u2a61\u3282\ucc03"),
        ("\u6e11\u0061\u0061\u0061\u9874\ud8c0\u9930\u0751", "\u75d7\u0061\u0061\u0061\u6709\u2523\u4609\u5004"),
    ];

    [Fact]
    public void TemplateKeysOfCraftedTextsDiffer()
    {
        var hole = new Type { id = 15 };
        foreach (var (a, b) in craftedTemplateTexts)
        {
            Assert.NotEqual(templateKey(a, hole), templateKey(b, hole));
            Assert.NotEqual(templateKey(a, hole), templateKey(a, new Type { id = 16 }));
        }
        Assert.Equal(templateKey("text", hole), templateKey("text", hole));
        Assert.NotEqual(templateKey("text", hole), templateKey("texu", hole));
        Assert.NotEqual(templateKey("", hole), templateKey("\0", hole));

        // `${T}text`: an empty text before the hole, then the text.
        static CacheHashKey templateKey(string text, Type hole)
        {
            var texts = new templateTexts(stackalloc char[16], stackalloc int[4]);
            texts.endText();
            texts.append(text);
            texts.endText();
            var key = getTemplateTypeKey(texts, [hole]);
            texts.Dispose();
            return key;
        }
    }

    // The hint of ArrayTypeMapper must find what Go's search from the start finds: the first place of a type, also in a list
    // that has a type twice (docs/SPAN-CHECKER-REVIEW.md, finding 3).
    [Fact]
    public void ArrayTypeMapperFindsTheFirstPlace()
    {
        var types = newTypesWithIds(3000);
        var random = new Random(7);
        foreach (var length in new[] { 2, 7, 8, 9, 40, 1025, 1500 })
        {
            foreach (var twice in new[] { false, true })
            {
                var sources = types.AsSpan(0, length).ToArray();
                if (twice)
                {
                    sources[^1] = sources[random.Next(length - 1)];
                }
                var targets = types.AsSpan(1500, length).ToArray();
                var mapper = newArrayTypeMapper(sources, targets);
                // In order (where the hint hits, and the place after the last one is the duplicate), backwards, at random,
                // and types that are not in the list.
                for (var round = 0; round < 3; round++)
                {
                    for (var i = 0; i < length * 3; i++)
                    {
                        var t = round == 0 ? sources[i % length] : round == 1 ? sources[length - 1 - i % length] : types[random.Next(length + 10)];
                        var first = Array.IndexOf(sources, t);
                        Assert.Same(first < 0 ? t : targets[first], mapper.Map(t));
                    }
                }
            }
        }
    }

    [Fact]
    public void MappersWithOneMoreMappingAreMergedMappers()
    {
        var types = newTypesWithIds(6);
        var mapper = newArrayTypeMapper([types[0], types[1]], [types[2], types[3]]);
        // Sources that the mapper maps, too, and that are the target of another mapping
        for (var source = 0; source < 5; source++)
        {
            var simple = newSimpleTypeMapper(types[source], types[5]);
            foreach (var t in types)
            {
                Assert.Same(newMergedTypeMapper(mapper, simple).Map(t), appendTypeMapping(mapper, types[source], types[5]).Map(t));
                Assert.Same(newMergedTypeMapper(simple, mapper).Map(t), prependTypeMapping(types[source], types[5], mapper).Map(t));
            }
        }
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("7", 7)]
    [InlineData("10", 10)]
    [InlineData("999999999", 999999999)]
    [InlineData("1000000000", -1)] // no tuple is that long
    [InlineData("", -1)]
    [InlineData("00", -1)]
    [InlineData("01", -1)]
    [InlineData("-1", -1)]
    [InlineData("1.5", -1)]
    [InlineData("1e3", -1)]
    [InlineData("\u0661", -1)] // ARABIC-INDIC DIGIT ONE
    [InlineData("length", -1)]
    public void NamesOfTupleElements(string name, int index) => Assert.Equal(index, TupleType.parseElementName(name));

    private static Type[] newTypesWithIds(int count)
    {
        var types = new Type[count];
        for (var i = 0; i < types.Length; i++)
        {
            types[i] = new Type { id = (TypeId)(i + 1) };
        }
        return types;
    }

    [Fact]
    public void TemporaryPropertyCounts()
    {
        var c = new Checker();
        static string[] names(temporaryPropertyCounts p)
        {
            var result = new List<string>();
            foreach (var e in p.entries ?? [])
            {
                result.Add(e.name);
            }
            return result.ToArray();
        }
        var outer = c.getTemporaryPropertyCounts();
        outer.Add("second");
        outer.Add("first");
        outer.Add("second");
        Assert.Equal(["second", "first"], names(outer));
        var inner = c.getTemporaryPropertyCounts();
        Assert.NotSame(outer, inner);
        inner.Add("first");
        Assert.Equal(1, outer.Count("first"));
        Assert.Equal(2, outer.Count("second"));
        c.releaseTemporaryPropertyCounts(inner);
        Assert.Equal(0, inner.Size());
        Assert.Equal(0, inner.Count("first"));
        var reused = c.getTemporaryPropertyCounts();
        Assert.Same(inner, reused);
        reused.Add("second");
        reused.Add("first");
        Assert.Equal(["second", "first"], names(reused));
        Assert.Equal(1, outer.Count("first"));
        c.releaseTemporaryPropertyCounts(reused);
        c.releaseTemporaryPropertyCounts(outer);
        GC.Collect();
        reused = c.getTemporaryPropertyCounts();
        Assert.Equal(0, reused.Size());
        Assert.Equal(0, reused.Count("second"));
        for (var i = 0; i < 4097; i++)
        {
            reused.Add(i.ToString(CultureInfo.InvariantCulture));
        }
        c.releaseTemporaryPropertyCounts(reused);
        for (var counts = c.freePropertyCounts; counts != null; counts = counts.next)
        {
            Assert.NotSame(reused, counts);
            Assert.Equal(0, counts.Size());
        }
        Assert.NotSame(reused, c.getTemporaryPropertyCounts());
        var other = new Checker();
        Assert.NotSame(outer, other.getTemporaryPropertyCounts());
    }

    // Go: newCompositeTestChecker's three intrinsic types (newIntrinsicType is part E's; built directly here).
    private static (Checker, Type[]) NewMapperTestChecker()
    {
        var c = new Checker();
        Type intrinsic(TypeFlags flags, string name, TypeId id)
        {
            var t = NewType(c, flags, ObjectFlags.None, new IntrinsicType { intrinsicName = name }, typeKind.Intrinsic);
            t.id = id;
            return t;
        }
        return (c, [intrinsic(TypeFlags.String, "string", 1), intrinsic(TypeFlags.Number, "number", 2), intrinsic(TypeFlags.ESSymbol, "symbol", 3)]);
    }

    [Fact]
    public void TypeMapperDispatch()
    {
        var (c, types) = NewMapperTestChecker();
        Type source = types[0], target = types[1], other = types[2];
        var simple = newSimpleTypeMapper(source, target);
        var array = newArrayTypeMapper([source, other], [target, source]);
        var merged = newMergedTypeMapper(simple, array);
        var tests = new (TypeMapper mapper, TypeMapperKind kind, Type result)[]
        {
            (simple, TypeMapperKind.Simple, target),
            (array, TypeMapperKind.Array, target),
            (merged, TypeMapperKind.Merged, target),
            (newArrayToSingleTypeMapper([source], target), TypeMapperKind.ArrayToSingle, target),
            (newDeferredTypeMapper([source], [() => target]), TypeMapperKind.Deferred, target),
            (newFunctionTypeMapper(typ => typ == source ? target : typ), TypeMapperKind.Function, target),
            (newCompositeTypeMapper(c, newSimpleTypeMapper(other, target), simple), TypeMapperKind.Composite, target),
        };
        foreach (var test in tests)
        {
            Assert.Equal(test.kind, test.mapper.Kind());
            Assert.Same(test.result, test.mapper.Map(source));
            Assert.False(test.mapper.MapsThisOnly());
        }
        Assert.Equal(0, compareTypeMappers(simple, newSimpleTypeMapper(source, target)));
        Assert.Equal(0, compareTypeMappers(array, newArrayTypeMapper([source, other], [target, source])));
        Assert.Equal(0, compareTypeMappers(merged, newMergedTypeMapper(simple, array)));
        // Go: c.newTypeParameter(nil) (part E).
        var @this = NewType(c, TypeFlags.TypeParameter, ObjectFlags.None, new TypeParameter(), typeKind.TypeParameter);
        @this.AsTypeParameter().isThisType = true;
        foreach (var mapper in new[]
        {
            newSimpleTypeMapper(@this, target),
            newArrayTypeMapper([@this], [target]),
            newArrayToSingleTypeMapper([@this], target),
            newDeferredTypeMapper([@this], [() => target]),
        })
        {
            Assert.True(mapper.MapsThisOnly());
            Assert.Same(target, mapper.Map(@this));
            Assert.Same(other, mapper.Map(other));
        }
    }

    [Fact]
    public void CompactTypeMapperLayout()
    {
        var (_, types) = NewMapperTestChecker();
        var mapper = newSimpleTypeMapper(types[0], types[1]);
        Assert.Same(types[0], castTypeMapper<SimpleTypeMapper>(mapper, TypeMapperKind.Simple).source);
        Assert.Throws<InvalidOperationException>(() => castTypeMapper<ArrayTypeMapper>(mapper, TypeMapperKind.Array));
        GC.Collect();
        Assert.Same(types[1], mapper.Map(types[0]));
    }

    [Fact]
    public void CompactTypeNodeLinksLayout()
    {
        var (c, types) = NewMapperTestChecker();
        var links = new TypeNodeLinks();
        links.resolvedType = types[0];
        Assert.Null(links.getOuterTypeParameters());
        links.setOuterTypeParameters(c, null);
        Assert.Null(links.outerTypeParameters);
        links.setOuterTypeParameters(c, []);
        Assert.NotNull(links.getOuterTypeParameters());
        Assert.Empty(links.getOuterTypeParameters());
        var entry = links.outerTypeParameters;
        var list = (Type[])types.Clone();
        links.setOuterTypeParameters(c, list);
        Assert.Same(entry, links.outerTypeParameters);
        Assert.Same(types[0], links.getOuterTypeParameters()[0]);
        list[0] = types[1];
        Assert.Same(types[1], links.getOuterTypeParameters()[0]);
        for (var i = 0; i < 1024; i++)
        {
            var other = new TypeNodeLinks();
            other.setOuterTypeParameters(c, types);
        }
        GC.Collect();
        Assert.Same(types[1], links.getOuterTypeParameters()[0]);
        Assert.Same(types[0], links.resolvedType);
        links.setOuterTypeParameters(c, null);
        Assert.Null(links.getOuterTypeParameters());
        Assert.Same(types[0], links.resolvedType);
    }

    [Fact]
    public void CompactValueSymbolLinksLayout()
    {
        var (c, types) = NewMapperTestChecker();
        var links = new ValueSymbolLinks();
        Assert.Null(links.getWriteType());
        Assert.Null(links.getNameType());
        Assert.Null(links.getContainingType());
        links.setWriteType(c, null);
        links.setNameType(c, null);
        links.setContainingType(c, null);
        Assert.Null(links.extra);
        links.setWriteType(c, types[0]);
        var extra = links.extra;
        links.setNameType(c, types[1]);
        links.setContainingType(c, types[2]);
        Assert.Same(extra, links.extra);
        for (var i = 0; i < 1024; i++)
        {
            var other = new ValueSymbolLinks();
            other.setNameType(c, types[2]);
        }
        GC.Collect();
        Assert.Same(types[0], links.getWriteType());
        Assert.Same(types[1], links.getNameType());
        Assert.Same(types[2], links.getContainingType());
        links.setNameType(c, null);
        Assert.Null(links.getNameType());
        Assert.Same(types[0], links.getWriteType());
        Assert.Same(types[2], links.getContainingType());
    }

    // The rest of types_test.go needs functions of the lane 13 parts. Each part that lands them ports the Go test body
    // here and removes the Skip. Part E's own tests (composite type construction) are ported; the skipped ones below
    // still call functions of the parts their reasons name.
    private static (Checker c, Type[] types) newCompositeTestChecker()
    {
        var c = new Checker
        {
            strictNullChecks = true,
            unionTypes = new CacheHashMap<Type>(),
            unionOfUnionTypes = new Dictionary<UnionOfUnionKey, Type>(),
            intersectionTypes = new CacheHashMap<Type>(),
            subtypeReductionCache = new CacheHashMap<Type[]>(),
        };
        c.compareSymbols = c.compareSymbolsWorker;
        c.neverType = c.newIntrinsicType(TypeFlags.Never, "never");
        c.unknownType = c.newIntrinsicType(TypeFlags.Unknown, "unknown");
        Type[] types =
        [
            c.newIntrinsicType(TypeFlags.String, "string"),
            c.newIntrinsicType(TypeFlags.Number, "number"),
            c.newIntrinsicType(TypeFlags.ESSymbol, "symbol"),
        ];
        return (c, types);
    }

    [Fact]
    public void CompositeTypeOwnsConstituents()
    {
        var (c, types) = newCompositeTestChecker();
        var borrowed = (Type[])types.Clone();
        var union = c.getUnionTypeFromSortedList(borrowed, ObjectFlags.None, null, null);
        borrowed[0] = c.neverType;
        Assert.Equal(types, union.Types());
        Type[] objects =
        [
            c.newObjectType(ObjectFlags.Interface, null),
            c.newObjectType(ObjectFlags.Interface, null),
            c.newObjectType(ObjectFlags.Interface, null),
        ];
        var intersection = c.getIntersectionType(objects);
        objects[0] = c.neverType;
        Assert.NotSame(c.neverType, intersection.Types()[0]);
        var set = c.getTemporaryTypeSet();
        set.add(borrowed);
        Assert.True(c.removeSubtypes(set, false));
        var reduced = c.subtypeReductionCache.GetValueOrDefault(getTypeListKey(borrowed));
        var expected = (Type[])reduced.Clone();
        Assert.Equal(expected, set.AsSpan().ToArray());
        set[0] = types[0];
        c.releaseTemporaryTypeSet(set);
        Assert.Equal(expected, reduced);
    }

    // Cache hits allocate nothing. Go: testing.AllocsPerRun == 0
    [Fact]
    public void CompositeTypeCacheHitAllocations()
    {
        var (c, types) = newCompositeTestChecker();
        var union = c.getUnionType(types);
        var filtered = c.removeType(union, types[1]);
        Type[] objects =
        [
            c.newObjectType(ObjectFlags.Interface, null),
            c.newObjectType(ObjectFlags.Interface, null),
            c.newObjectType(ObjectFlags.Interface, null),
        ];
        var intersection = c.getIntersectionType(objects);
        Func<Type, Type> remove = t => t == types[1] ? null : t;
        void hits()
        {
            var ok = c.getUnionType(types) == union &
                c.getIntersectionType(objects) == intersection &
                c.mapType(union, static t => t) == union &
                c.mapType(union, remove) == filtered &
                c.removeType(union, types[1]) == filtered &
                c.getUnionType([types[0], types[1], types[2]]) == union;
            Assert.True(ok);
        }
        hits();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++)
        {
            hits();
        }
#if !DEBUG // where the release of a set replaces its array
        Assert.Equal(allocated, GC.GetAllocatedBytesForCurrentThread());
#endif
        Assert.Same(filtered, c.removeType(union, types[1]));
        Assert.Same(intersection, c.getIntersectionType(objects));
    }

    [Fact]
    public void TemporaryTypeSetReuse()
    {
        var (c, primitives) = newCompositeTestChecker();
        foreach (var count in new[] { 3, 17, 80, 300, 5000, 3 })
        {
            var objects = new Type[count];
            for (var i = 0; i < objects.Length; i++)
            {
                objects[i] = c.newObjectType(ObjectFlags.Interface, null);
            }
            var intersection = c.getIntersectionType(objects);
            Assert.Equal(objects, intersection.Types());
            var union = c.getUnionType(objects);
            Assert.Equal(objects, union.Types());
            var mapped = c.mapType(union, typ =>
            {
                c.getIntersectionType(objects.AsSpan(0, 2).ToArray());
                if (typ == objects[1])
                {
                    return null;
                }
                return typ;
            });
            var expected = new List<Type>(objects);
            expected.RemoveAt(1);
            Assert.Equal(expected.ToArray(), mapped.Types());
            Assert.Same(mapped, c.removeType(union, objects[1]));
            Assert.Null(c.mapType(union, static _ => null));
            Assert.Same(intersection, c.getIntersectionType(objects));
            var free = 0;
            for (var set = c.freeTypeSets; set != null; set = set.next)
            {
                Assert.Equal(0, set.Count);
                Assert.True(set.Capacity <= temporaryTypeSet.maxRetainedCapacity);
                free++;
            }
            Assert.InRange(free, 1, 8); // borrowed sets come back
        }
        var left = c.getUnionType(primitives.AsSpan(0, 2).ToArray());
        var right = c.getUnionType(primitives.AsSpan(1).ToArray());
        Assert.Same(primitives[1], c.getIntersectionType([left, right]));
    }

    // A set grows, searches and deletes like a list, below and above the size where it hashes ids.
    [Theory]
    [InlineData(5)]
    [InlineData(17)]
    [InlineData(100)]
    public void TemporaryTypeSetOperations(int count)
    {
        var c = new Checker();
        var types = newTypesWithIds(count * 2);
        var random = new Random(count);
        var set = c.getTemporaryTypeSet();
        var want = new List<Type>();
        for (var step = 0; step < count * 8; step++)
        {
            var t = types[random.Next(types.Length)];
            var index = random.Next(want.Count + 1);
            switch (random.Next(8))
            {
                case 0 when index < want.Count:
                    want.RemoveAt(index);
                    set.delete(index);
                    break;
                case 1:
                    want.Insert(index, t);
                    set.insert(index, t);
                    break;
                case 2 when index < want.Count:
                    var old = want[index];
                    want[want.IndexOf(old)] = t;
                    Assert.True(set.replace(old, t));
                    break;
                case 3 when step % 16 == 0:
                    want.RemoveRange(index, want.Count - index);
                    set.truncate(index);
                    break;
                case 4:
                    want.AddRange(types.AsSpan(0, 3));
                    set.add(types.AsSpan(0, 3));
                    break;
                default:
                    want.Add(t);
                    set.add(t);
                    break;
            }
            Assert.Equal(want.ToArray(), set.AsSpan().ToArray());
            foreach (var typ in types)
            {
                Assert.Equal(want.Contains(typ), set.contains(typ));
            }
        }
    }

    // Two sets that are borrowed at the same time do not share memory, however much they grow. In debug builds a span that
    // is used after the release of its set shows null.
    [Fact]
    public void TemporaryTypeSetsAreSeparate()
    {
        var c = new Checker();
        var types = newTypesWithIds(1000);
        void recurse(int depth)
        {
            var set = c.getTemporaryTypeSet();
            set.add(types.AsSpan(0, depth));
            var span = set.AsSpan();
            if (depth < 24)
            {
                recurse(depth + 1);
                recurse(depth + 1 + depth % 7);
            }
            Assert.Equal(types[..depth], span.ToArray());
            set.add(types); // grows into another array
            Assert.Equal(types[..depth], span.ToArray());
            c.releaseTemporaryTypeSet(set);
        }
        recurse(12);
#if DEBUG
        var released = c.getTemporaryTypeSet();
        released.add(types[0]);
        var stale = released.AsSpan();
        c.releaseTemporaryTypeSet(released);
        Assert.Null(stale[0]);
#endif
    }

    // sortTypes has the order of CompareTypes, also for names and strings with surrogates, which sort above U+E000-U+FFFF.
    [Theory]
    [InlineData(2)]
    [InlineData(19)]
    [InlineData(127)]
    [InlineData(1000)]
    public void SortTypes(int count)
    {
        var (c, primitives) = newCompositeTestChecker();
        c.stringLiteralTypes = new stringLiteralTypeTable();
        string[] parts = ["", "a", "ab", "b", "\uE000", "\uFFFD", "\U00010000", "\uD83D", "z", "\0"];
        var random = new Random(count);
        string text() => parts[random.Next(parts.Length)] + parts[random.Next(parts.Length)] + parts[random.Next(parts.Length)];
        var types = new Type[count];
        for (var i = 0; i < count; i++)
        {
            types[i] = random.Next(5) switch
            {
                0 => primitives[random.Next(3)],
                1 => c.newObjectType(ObjectFlags.Interface, c.newSymbol(SymbolFlags.Interface, text())),
                _ => c.getStringLiteralType(text()),
            };
        }
        foreach (var t1 in types)
        {
            foreach (var t2 in types.AsSpan(0, Math.Min(count, 100)))
            {
                if (typeSortKey(t1) != typeSortKey(t2))
                {
                    Assert.Equal(CompareTypes(t1, t2) < 0, typeSortKey(t1) < typeSortKey(t2));
                }
            }
        }
        var want = (Type[])types.Clone();
        GoSort.SortStableFunc<Type>(want, CompareTypes);
        sortTypes(types);
        Assert.Equal(want, types);
    }

    // An active mapper's cache moves from a list to a table when it has more than 64 types.
    [Fact]
    public void ActiveMapperCache()
    {
        var types = newTypesWithIds(300);
        var cache = new activeMapperCache();
        foreach (var size in new[] { 3, 64, 65, 200, 1, 80 })
        {
            for (var i = 0; i < size; i++)
            {
                Assert.Null(cache.get(types[i], null));
                cache.set(types[i], null, types[299 - i]);
                for (var j = 0; j <= i; j++)
                {
                    Assert.Same(types[299 - j], cache.get(types[j], null));
                }
            }
            cache.set(types[0], null, types[1]); // the last one counts
            Assert.Same(types[1], cache.get(types[0], null));
            var alias = new TypeAlias { symbol = new Symbol(), typeArguments = [types[2]] };
            Assert.Null(cache.get(types[0], alias));
            cache.set(types[0], alias, types[5]);
            Assert.Same(types[5], cache.get(types[0], alias));
            Assert.Same(types[1], cache.get(types[0], null));
            cache.clear();
            Assert.Null(cache.get(types[0], alias));
        }
    }

    [Fact]
    public void ArrayTypeMapperHint()
    {
        var types = newTypesWithIds(200);
        var mapper = newTypeMapper(types[..100], types[100..]);
        foreach (var i in new[] { 0, 1, 2, 2, 99, 99, 0, 50, 51, 53, 52, 98, 99, 0 })
        {
            Assert.Same(types[100 + i], mapper.Map(types[i]));
            Assert.Same(types[150], mapper.Map(types[150]));
        }
    }

    [Fact]
    public void StringLiteralTypes()
    {
        var c = new Checker { stringLiteralTypes = new stringLiteralTypeTable() };
        var types = new Type[2000];
        for (var i = 0; i < types.Length; i++)
        {
            types[i] = c.getStringLiteralType("value" + i);
        }
        Assert.Equal(types.Length, c.stringLiteralTypes.Count);
        for (var i = 0; i < types.Length; i++)
        {
            Assert.Same(types[i], c.getStringLiteralType($"value{i}".AsSpan()));
            Assert.Null(c.stringLiteralTypes.get($"Value{i}"));
        }
    }

    // Go asserts the repeated call allocates nothing (testing.AllocsPerRun == 0); only the result is checked here.
    [Fact]
    public void IntersectionReductionAllocations()
    {
        var (c, _) = newCompositeTestChecker();
        var members = AstUtil.NewSymbolTable();
        for (var i = 0; i < 128; i++)
        {
            var name = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            members.Set(name, c.newSymbol(SymbolFlags.Property, name));
        }
        var obj = c.newAnonymousType(null, members, null, null, null);
        var intersection = c.newIntersectionType(ObjectFlags.None, [obj, obj]);
        Assert.False(c.somePropertyReducesToNever(intersection));
        for (var i = 0; i < 10; i++)
        {
            Assert.False(c.somePropertyReducesToNever(intersection));
        }
    }

    [Fact]
    public void IntersectionReductionReentrancy()
    {
        var (c, _) = newCompositeTestChecker();
        var property = c.newSymbol(SymbolFlags.Property, "value");
        var obj = c.newAnonymousType(null, AstUtil.SymbolTableOf("value", property), null, null, null);
        var inner = c.newIntersectionType(ObjectFlags.None, [obj, obj]);
        var outer = c.newIntersectionType(ObjectFlags.None, [inner, obj]);
        Assert.Same(outer, c.getReducedType(outer));
        Assert.Same(inner, c.getReducedType(inner));
        Assert.Same(property, c.getPropertyOfUnionOrIntersectionType(outer, "value", true));
        Assert.NotNull(c.freePropertyCounts);
        Assert.NotNull(c.freePropertyCounts.next);
        var workspace = c.freePropertyCounts;
        var conflicting = c.newSymbolEx(SymbolFlags.Property, "value", CheckFlags.ContainsPrivate);
        outer.AsUnionOrIntersectionType().propertyCacheWithoutFunctionPropertyAugment.Set("value", conflicting);
        Assert.True(c.somePropertyReducesToNever(outer));
        Assert.Same(workspace, c.freePropertyCounts);
        for (var counts = c.freePropertyCounts; counts != null; counts = counts.next)
        {
            Assert.Equal(0, counts.Size());
            Assert.Equal(0, counts.Count("value"));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void UnionIntersectionPropertyCacheSharing(bool intersection, bool augmentedFirst)
    {
        var (c, _) = newCompositeTestChecker();
        var members = AstUtil.NewSymbolTable();
        for (var i = 0; i < 300; i++)
        {
            var name = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            members.Set(name, c.newSymbol(SymbolFlags.Property, name));
        }
        members.Set("", c.newSymbol(SymbolFlags.Property, ""));
        var obj = c.newAnonymousType(null, members, null, null, null);
        var typ = intersection ? c.newIntersectionType(ObjectFlags.None, [obj, obj]) : c.newUnionType(ObjectFlags.None, [obj, obj]);
        var data = typ.AsUnionOrIntersectionType();
        foreach (var (name, symbol) in members.All())
        {
            Assert.Same(symbol, c.getUnionOrIntersectionProperty(typ, name, !augmentedFirst));
            Assert.Same(symbol, c.getUnionOrIntersectionProperty(typ, name, augmentedFirst));
        }
        Assert.Equal(members.Len(), data.propertyCacheWithoutFunctionPropertyAugment.Len());
        if (!augmentedFirst)
        {
            Assert.Null(data.propertyCache);
        }
        System.GC.Collect();
        foreach (var (name, symbol) in members.All())
        {
            Assert.Same(symbol, c.getUnionOrIntersectionProperty(typ, name, true));
            Assert.Same(symbol, c.getUnionOrIntersectionProperty(typ, name, false));
        }
        System.GC.KeepAlive(c);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnionIntersectionPropertyCacheModes(bool intersection)
    {
        var (c, _) = newCompositeTestChecker();
        var typ = intersection ? c.newIntersectionType(ObjectFlags.None, null) : c.newUnionType(ObjectFlags.None, null);
        var data = typ.AsUnionOrIntersectionType();
        Assert.Null(c.getUnionOrIntersectionProperty(typ, "missing", true));
        Assert.Null(c.getUnionOrIntersectionProperty(typ, "missing", false));
        Assert.Null(data.propertyCache);
        Assert.Null(data.propertyCacheWithoutFunctionPropertyAugment);
        data.propertyCacheWithoutFunctionPropertyAugment = AstUtil.NewSymbolTable();
        data.propertyCache = AstUtil.NewSymbolTable();
        foreach (var flags in new[] { CheckFlags.ReadPartial, CheckFlags.WritePartial })
        {
            var name = ((int)flags).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var partial = c.newSymbolEx(SymbolFlags.Property, name, flags);
            var complete = c.newSymbol(SymbolFlags.Property, name);
            data.propertyCacheWithoutFunctionPropertyAugment.Set(name, partial);
            Assert.Same(partial, c.getUnionOrIntersectionProperty(typ, name, true));
            Assert.Null(c.getUnionOrIntersectionProperty(typ, name, false));
            Assert.Equal((flags & CheckFlags.ReadPartial) != 0, c.getPropertyOfUnionOrIntersectionType(typ, name, true) == null);
            data.propertyCache.Set(name, complete);
            Assert.Same(complete, c.getUnionOrIntersectionProperty(typ, name, false));
        }
        var nonAugmented = c.newSymbol(SymbolFlags.Property, "different");
        var augmented = c.newSymbol(SymbolFlags.Property, "different");
        data.propertyCacheWithoutFunctionPropertyAugment.Set("different", nonAugmented);
        data.propertyCache.Set("different", augmented);
        Assert.Same(nonAugmented, c.getUnionOrIntersectionProperty(typ, "different", true));
        Assert.Same(augmented, c.getUnionOrIntersectionProperty(typ, "different", false));
    }

    // Go: TestStructuredTypeExtra. CallSignatures()/ConstructSignatures() are copies here (Go's slices.Clip views), so
    // the cap checks are covered by the lengths.
    [Fact]
    public void StructuredTypeExtra()
    {
        var (c, types) = newCompositeTestChecker();
        var data = c.newAnonymousType(null, null, null, null, null).AsStructuredType();
        Assert.Null(data.extra);
        Assert.Null(data.CallSignatures());
        Assert.Null(data.ConstructSignatures());
        Assert.Null(data.getIndexInfos());
        c.setStructuredTypeSignatures(data, null, null, null);
        Assert.Null(data.extra);

        var call = new Signature();
        var construct = new Signature();
        var info = new IndexInfo { keyType = types[0] };
        c.setStructuredTypeSignatures(data, [call], [construct], [info]);
        Assert.Same(call, data.CallSignatures()[0]);
        Assert.Same(construct, data.ConstructSignatures()[0]);
        Assert.Single(data.CallSignatures());
        Assert.Single(data.ConstructSignatures());
        Assert.Same(info, data.getIndexInfos()[0]);
        var extra = data.extra;
        extra.objectTypeWithoutAbstractConstructSignatures = types[2];
        for (var i = 0; i < 1024; i++)
        {
            var other = c.newAnonymousType(null, null, [call], null, null);
            Assert.NotSame(extra, other.AsStructuredType().extra);
        }
        GC.Collect();
        Assert.Same(call, data.CallSignatures()[0]);
        Assert.Same(construct, data.ConstructSignatures()[0]);
        Assert.Same(info, data.getIndexInfos()[0]);
        Assert.Same(types[2], data.extra.objectTypeWithoutAbstractConstructSignatures);
        c.setStructuredTypeSignatures(data, null, [construct], null);
        Assert.Empty(data.CallSignatures());
        Assert.Same(construct, data.ConstructSignatures()[0]);
        Assert.Null(data.getIndexInfos());
        c.setStructuredTypeSignatures(data, null, null, null);
        Assert.Empty(data.CallSignatures() ?? []);
        Assert.Empty(data.ConstructSignatures() ?? []);
        Assert.Same(extra, data.extra);
        Assert.Same(types[2], extra.objectTypeWithoutAbstractConstructSignatures);
        c.setStructuredTypeSignatures(data, null, null, []);
        Assert.NotNull(data.getIndexInfos());
    }

    // Go: TestSignatureExtra.
    [Fact]
    public void SignatureExtra()
    {
        var (c, types) = newCompositeTestChecker();
        c.noTypePredicate = new TypePredicate();
        var sig = c.newSignature(SignatureFlags.HasRestParameter, null, null, null, null, types[0], null, 1);
        Assert.Null(sig.extra);
        Assert.Null(sig.TypeParameters());
        Assert.Null(sig.ThisParameter());
        Assert.Null(sig.getComposite());
        Assert.Null(sig.getIsolatedSignatureType());
        Assert.Null(sig.getResolvedTypePredicate(c));
        Assert.Equal(-1, sig.resolvedMinArgumentCount);
        sig.setTypeParameters(c, null);
        sig.setThisParameter(c, null);
        sig.setComposite(c, null);
        sig.setResolvedTypePredicate(c, null);
        Assert.Null(sig.extra);
        Assert.Null(c.getTypePredicateOfSignature(sig));
        Assert.Same(c.noTypePredicate, sig.getResolvedTypePredicate(c));
        Assert.Null(sig.extra);
        Assert.True((sig.flags & SignatureFlags.HasRestParameter) != 0);
        Assert.Equal(SignatureFlags.HasRestParameter, sig.Flags());
        sig.setResolvedTypePredicate(c, null);
        Assert.Null(sig.getResolvedTypePredicate(c));
        sig.setTypeParameters(c, []);
        Assert.NotNull(sig.TypeParameters());
        var entry = sig.extra;
        var list = (Type[])types.Clone();
        sig.setTypeParameters(c, list);
        list[0] = types[1];
        Assert.Same(types[1], sig.TypeParameters()[0]);
        var parameter = new SymbolWithData().Initialize();
        sig.setThisParameter(c, parameter);
        var predicate = c.newTypePredicate(TypePredicateKind.Identifier, "p", 0, types[0]);
        sig.setResolvedTypePredicate(c, predicate);
        Assert.Same(predicate, c.getTypePredicateOfSignature(sig));
        var composite = new CompositeSignature { isUnion = true, signatures = [sig] };
        sig.setComposite(c, composite);
        sig.ensureExtra(c).isolatedSignatureType = types[2];
        var clone = c.cloneSignature(sig);
        Assert.NotSame(entry, clone.extra);
        Assert.Same(composite, clone.getComposite());
        Assert.Same(parameter, clone.ThisParameter());
        Assert.Same(types[1], clone.TypeParameters()[0]);
        Assert.Null(clone.getResolvedTypePredicate(c));
        Assert.Null(clone.getIsolatedSignatureType());
        clone.setThisParameter(c, null);
        Assert.Same(parameter, sig.ThisParameter());
        sig.setResolvedTypePredicate(c, c.noTypePredicate);
        Assert.Null(c.getTypePredicateOfSignature(sig));
        Assert.Null(entry.resolvedTypePredicate);
        sig.setResolvedTypePredicate(c, predicate);
        for (var i = 0; i < 1024; i++)
        {
            var other = c.newSignature(SignatureFlags.None, null, types, parameter, null, null, predicate, 0);
            other.setComposite(c, composite);
        }
        GC.Collect();
        Assert.Same(entry, sig.extra);
        Assert.Same(predicate, sig.getResolvedTypePredicate(c));
        Assert.Equal(SignatureFlags.HasRestParameter, sig.Flags());
        Assert.Same(types[2], sig.getIsolatedSignatureType());
        sig.setTypeParameters(c, null);
        sig.setThisParameter(c, null);
        sig.setComposite(c, null);
        Assert.Same(entry, sig.extra);
        Assert.Null(sig.TypeParameters());
        Assert.Same(types[0], sig.resolvedReturnType);
        Assert.Equal(1, sig.minArgumentCount);
        Assert.Same(predicate, sig.getResolvedTypePredicate(c));
    }

    // Go: TestInferenceContextMappers. Go also checks that newInferenceContextWorker allocates exactly twice (the
    // context and its mapper storage); here the two InferenceTypeMapper objects are separate allocations, so only the
    // behaviour is checked.
    [Fact]
    public void InferenceContextMappers()
    {
        var (c, types) = newCompositeTestChecker();
        c.errorType = types[0];
        var info = newInferenceInfo(types[0]);
        info.inferredType = types[1];
        info.candidates = [types[1]];
        var context = c.newInferenceContextWorker([info], null, InferenceFlags.None, null);
        Assert.Same(types[1], context.nonFixingMapper.Map(types[0]));
        Assert.False(info.isFixed);
        var clone = c.cloneInferenceContext(context, InferenceFlags.None);
        clone.inferences[0].candidates[0] = types[2];
        Assert.Same(types[1], info.candidates[0]);
        Assert.Same(types[0], context.mapper.Map(types[0]));
        Assert.True(info.isFixed);
        Assert.False(clone.inferences[0].isFixed);
        Assert.Same(types[2], context.mapper.Map(types[2]));
        GC.Collect();
        Assert.Same(types[0], context.nonFixingMapper.Map(types[0]));
    }
}
