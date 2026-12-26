using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace TsSharp.GcStress;

/// <summary>Object graphs whose true shape is known from elsewhere: every edge and every byte is compared.</summary>
internal static class GraphTests
{
    public static readonly Test[] All =
    [
        new("graph.random", Random),
        new("graph.old-to-new", OldToNew, Alone: true), // it stores into static fields
        new("graph.just-old", JustOld),
        new("graph.large-neighbours", LargeNeighbours),
        new("graph.handed-over", HandedOver),
        new("graph.stores-through-null", StoresThroughNull),
        new("graph.stores-through-null-caught-here", StoresThroughNullCaughtHere),
        new("graph.stores-in-loops-without-calls", StoresInLoopsWithoutCalls),
        new("graph.long-list", LongList),
        new("graph.deep-tree", DeepTree),
        new("graph.comb", Comb),
        new("graph.wide", Wide),
        new("graph.shapes", Shapes),
        new("graph.copy-references", CopyReferences),
    ];

    // One class for each kind of pointer map that a collector has to understand.

    internal abstract class Node
    {
        public int Id;

        public abstract int Count { get; }
        public abstract ref Node? this[int index] { get; }
        /// <summary>Writes numbers derived from the id into all fields that are not references.</summary>
        public abstract void Fill();
        public abstract bool Intact();

        protected long Expected(int salt) => (long)Rng.Mix((ulong)Id * 1000003 + (ulong)salt);
    }

    private sealed class Leaf(int length) : Node
    {
        private readonly byte[] _data = new byte[length];

        public override int Count => 0;
        public override ref Node? this[int index] => throw new IndexOutOfRangeException();
        public override void Fill() => _data.AsSpan().Fill((byte)Expected(1));
        public override bool Intact() => !_data.AsSpan().ContainsAnyExcept((byte)Expected(1));
    }

    private class Sandwich : Node
    {
        private long _a;
        private Node? _x;
        private int _b;
        private Node? _y;
        private double _c;

        public override int Count => 2;
        public override ref Node? this[int index]
        {
            get
            {
                if (index == 0) return ref _x;
                return ref _y;
            }
        }
        public override void Fill() => (_a, _b, _c) = (Expected(1), (int)Expected(2), (short)Expected(3));
        public override bool Intact() => _a == Expected(1) && _b == (int)Expected(2) && _c == (short)Expected(3);
    }

    /// <summary>References before and after the fields of the base class: several runs of pointers in one object.</summary>
    private sealed class Derived : Sandwich
    {
        private Node? _z;
        private long _d;
        private string? _text;
        private Node? _w;
        private byte _e;

        public override int Count => 4;
        public override ref Node? this[int index]
        {
            get
            {
                if (index < 2) return ref base[index];
                if (index == 2) return ref _z;
                return ref _w;
            }
        }
        public override void Fill()
        {
            base.Fill();
            (_d, _e, _text) = (Expected(4), (byte)Expected(5), Expected(6).ToString());
        }
        public override bool Intact() => base.Intact() && _d == Expected(4) && _e == (byte)Expected(5) && _text == Expected(6).ToString();
    }

    private sealed class ArrayNode(int length) : Node
    {
        private readonly Node?[] _items = new Node?[length];

        public override int Count => _items.Length;
        public override ref Node? this[int index] => ref _items[index];
        public override void Fill() { }
        public override bool Intact() => true;
    }

    /// <summary>
    /// Runtimes put the references of a struct first, but not those of the structs in it: X, then Y and Z with a number
    /// behind each.
    /// </summary>
    private struct Mixed
    {
        public Node? X;
        public int A;
        public Part Y;
        public byte C;
        public Part Z;

        public long B
        {
            readonly get => Y.Number;
            set => (Y.Number, Z.Number) = (value, ~value);
        }
        public readonly bool Consistent => Z.Number == ~Y.Number;
    }

    private struct Part
    {
        public Node? Node;
        public long Number;
    }

    /// <summary>An array of structs with two runs of references each.</summary>
    private sealed class StructArrayNode(int length) : Node
    {
        private readonly Mixed[] _items = new Mixed[length];

        public override int Count => _items.Length * 3;
        public override ref Node? this[int index]
        {
            get
            {
                ref var item = ref _items[index / 3];
                switch (index % 3)
                {
                    case 0: return ref item.X;
                    case 1: return ref item.Y.Node;
                    default: return ref item.Z.Node;
                }
            }
        }
        public override void Fill()
        {
            for (int i = 0; i < _items.Length; i++)
            {
                (_items[i].A, _items[i].B, _items[i].C) = ((int)Expected(i), Expected(i + 1), (byte)Expected(i + 2));
            }
        }
        public override bool Intact()
        {
            for (int i = 0; i < _items.Length; i++)
            {
                if ((_items[i].A, _items[i].B, _items[i].C) != ((int)Expected(i), Expected(i + 1), (byte)Expected(i + 2)) || !_items[i].Consistent)
                {
                    return false;
                }
            }
            return true;
        }
    }

    [InlineArray(5)]
    private struct FiveNodes
    {
        private Node? _first;
    }

    [InlineArray(3)]
    private struct ThreeMixed
    {
        private Mixed _first;
    }

    [InlineArray(700)]
    private struct ManyLongs
    {
        private long _first;
    }

    private sealed class InlineNode : Node
    {
        private short _a;
        private FiveNodes _nodes;
        private ThreeMixed _mixed;

        public override int Count => 8;
        public override ref Node? this[int index]
        {
            get
            {
                if (index < 5) return ref _nodes[index];
                return ref _mixed[index - 5].Z.Node;
            }
        }
        public override void Fill()
        {
            _a = (short)Expected(1);
            for (int i = 0; i < 3; i++)
            {
                _mixed[i].B = Expected(i);
            }
        }
        public override bool Intact() => _a == (short)Expected(1) && _mixed[0].B == Expected(0) && _mixed[1].B == Expected(1) && _mixed[2].B == Expected(2);
    }

    /// <summary>One object of 5.6 KB, with its references at the far end.</summary>
    private sealed class BigNode : Node
    {
        private ManyLongs _numbers;
        private Node? _x;
        private Node? _y;

        public override int Count => 2;
        public override ref Node? this[int index]
        {
            get
            {
                if (index == 0) return ref _x;
                return ref _y;
            }
        }
        public override void Fill() => ((Span<long>)_numbers).Fill(Expected(1));
        public override bool Intact() => !((Span<long>)_numbers).ContainsAnyExcept(Expected(1));
    }

    private sealed class GridNode(int rows, int columns) : Node
    {
        private readonly Node?[,] _grid = new Node?[rows, columns];
        private readonly int[,,] _numbers = new int[2, rows, columns];

        public override int Count => _grid.Length;
        public override ref Node? this[int index] => ref _grid[index / columns, index % columns];
        public override void Fill()
        {
            for (int i = 0; i < _numbers.Length; i++)
            {
                _numbers[i / _grid.Length, i % _grid.Length / columns, i % columns] = (int)Expected(i);
            }
        }
        public override bool Intact()
        {
            for (int i = 0; i < _numbers.Length; i++)
            {
                if (_numbers[i / _grid.Length, i % _grid.Length / columns, i % columns] != (int)Expected(i))
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>Its references are in a boxed struct, and in one of a generic type.</summary>
    private sealed class BoxNode : Node
    {
        private readonly object _boxed = new Mixed();
        private readonly KeyValue<Node?, int>[] _pairs = new KeyValue<Node?, int>[2];

        public override int Count => 5;
        public override ref Node? this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return ref Unsafe.Unbox<Mixed>(_boxed).X;
                    case 1: return ref Unsafe.Unbox<Mixed>(_boxed).Y.Node;
                    case 2: return ref Unsafe.Unbox<Mixed>(_boxed).Z.Node;
                    default: return ref _pairs[index - 3].Key;
                }
            }
        }
        public override void Fill()
        {
            ref var box = ref Unsafe.Unbox<Mixed>(_boxed);
            (box.A, box.B, box.C) = ((int)Expected(1), Expected(2), (byte)Expected(3));
            (_pairs[0].Value, _pairs[1].Value) = ((int)Expected(4), (int)Expected(5));
        }
        public override bool Intact()
        {
            var box = (Mixed)_boxed;
            return (box.A, box.B, box.C) == ((int)Expected(1), Expected(2), (byte)Expected(3)) && box.Consistent
                && (_pairs[0].Value, _pairs[1].Value) == ((int)Expected(4), (int)Expected(5));
        }
    }

    private struct KeyValue<TKey, TValue>
    {
        public TValue Value;
        public TKey Key;
    }

    internal static Node Create(int id, Rng rng)
    {
        Node node = rng.Next(16) switch
        {
            0 or 1 or 2 => new Sandwich(),
            3 or 4 or 5 => new Derived(),
            6 or 7 => new ArrayNode(rng.Next(12)),
            8 => new ArrayNode(rng.OneIn(30) ? rng.Next(30000) : rng.Next(300)),
            9 => new StructArrayNode(rng.OneIn(30) ? rng.Next(5000) : rng.Next(8)),
            10 => new InlineNode(),
            11 => new BigNode(),
            12 => new GridNode(rng.Between(1, 6), rng.Between(1, 6)),
            13 => new BoxNode(),
            _ => new Leaf(rng.OneIn(20) ? rng.Next(200_000) : rng.Next(500)),
        };
        node.Id = id;
        node.Fill();
        return node;
    }

    /// <summary>
    /// A graph that keeps changing, and next to it the list of its edges as numbers. Nodes are only reachable through other
    /// nodes and a few roots, so that one lost edge means a freed node.
    /// </summary>
    internal sealed class Model(Rng rng)
    {
        private const int None = -1;

        private readonly Node?[] _roots = new Node?[24];
        private readonly int[] _rootIds = [.. System.Linq.Enumerable.Repeat(None, 24)];
        private Dictionary<int, int[]> _edges = [];
        private int _next;

        public int Size => _edges.Count;

        private Node Add()
        {
            var node = Create(_next++, rng);
            var edges = new int[node.Count];
            edges.AsSpan().Fill(None);
            _edges.Add(node.Id, edges);
            return node;
        }

        private Node? Pick()
        {
            var node = _roots[rng.Next(_roots.Length)];
            for (int steps = rng.Next(30); steps > 0 && node is { Count: > 0 }; steps--)
            {
                node = node[rng.Next(node.Count)] ?? node;
            }
            return node;
        }

        private void Link(Node from, int index, Node? to)
        {
            from[index] = to;
            _edges[from.Id][index] = to?.Id ?? None;
        }

        public void Change(int steps)
        {
            for (; steps > 0; steps--)
            {
                int kind = rng.Next(20);
                if (kind == 0 || Pick() is not { Count: > 0 } from)
                {
                    int root = rng.Next(_roots.Length);
                    var node = rng.OneIn(4) ? Pick() : Add();
                    (_roots[root], _rootIds[root]) = (node, node?.Id ?? None);
                    continue;
                }
                int index = rng.Next(from.Count);
                if (kind < 3)
                {
                    Link(from, index, null);
                }
                else if (kind < 8)
                {
                    Link(from, index, Pick());
                }
                else
                {
                    var node = Add();
                    for (int i = Math.Min(node.Count, rng.Next(4)); i > 0; i--)
                    {
                        Link(node, rng.Next(node.Count), Pick());
                    }
                    Link(from, index, node);
                }
            }
        }

        public void Shrink(int limit)
        {
            for (int i = 0; _edges.Count > limit && i < 100; i++)
            {
                int root = rng.Next(_roots.Length);
                (_roots[root], _rootIds[root]) = (null, None);
                Verify();
            }
        }

        /// <summary>Compares everything that is reachable, and forgets the edges of the rest.</summary>
        public void Verify()
        {
            var seen = new Dictionary<int, int[]>(_edges.Count);
            var queue = new Queue<Node>();
            void Visit(Node? node, int expected, string where)
            {
                if ((node?.Id ?? None) != expected)
                {
                    Check.Fail($"{where} should point to node {expected}, but points to {(node == null ? "null" : $"node {node.Id}")}");
                }
                if (node != null && seen.TryAdd(expected, _edges[expected]))
                {
                    queue.Enqueue(node);
                }
            }
            for (int i = 0; i < _roots.Length; i++)
            {
                Visit(_roots[i], _rootIds[i], "a root");
            }
            while (queue.TryDequeue(out var node))
            {
                var edges = seen[node.Id];
                if (!node.Intact())
                {
                    Check.Fail($"the contents of node {node.Id} ({node.GetType().Name}) changed");
                }
                if (node.Count != edges.Length)
                {
                    Check.Fail($"node {node.Id} ({node.GetType().Name}) has {node.Count} edges instead of {edges.Length}");
                }
                for (int i = 0; i < edges.Length; i++)
                {
                    if (node[i] != null || edges[i] != None)
                    {
                        Visit(node[i], edges[i], node.GetType().Name);
                    }
                }
            }
            _edges = seen;
        }
    }

    private static void Random(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var model = new Model(rng);
            for (int i = run.Scale(25); i > 0; i--)
            {
                model.Change(rng.Next(1500));
                Heap.Garbage(rng, 500);
                if (rng.OneIn(2))
                {
                    Heap.Some(rng);
                }
                model.Verify();
                model.Shrink(6000);
            }
        });
    }

    private sealed class Link
    {
        public Link? Next;
        public Link? Other;
        public int Value;
    }

    /// <summary>An object and what only it refers to: a collector must not only find it, but also look inside.</summary>
    private sealed class Young(int number)
    {
        public readonly int Number = number;
        public readonly int[][] Inner = [[number, ~number]];

        public bool Intact => Inner[0][0] == Number && Inner[0][1] == ~Number;
    }

    private sealed class Old
    {
        public Young? Field;
        public KeyValue<Young?, long> Struct;
        public FiveNodes Unused;
        public FiveYoung Five;
        public object? Any;

        public Old Copy() => (Old)MemberwiseClone();
    }

    [InlineArray(5)]
    private struct FiveYoung
    {
        private Young? _first;
    }

    private interface IMarker;

    private sealed class Marked(Young? young) : IMarker
    {
        public readonly Young? Young = young;
    }

    /// <summary>The store is the last thing a method does, so the compiler may jump to the write barrier instead of calling it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetField(Old old, Young? young) => old.Field = young;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetRef(ref Young? to, Young? young) => to = young;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetStruct(Old old, in KeyValue<Young?, long> value) => old.Struct = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetElement(object?[] array, int index, object? value) => array[index] = value;

    private static Young? s_young;
    [ThreadStatic] private static Young? t_young;

    /// <summary>Every way to store a reference, each into an object of its own, which is old by now.</summary>
    private static (string Name, Action<Young?> Put, Func<Young?> Get)[] Stores(bool alone)
    {
        // Behind each holder is something large enough that no other shares its card, line or block entry.
        var padding = new List<byte[]>();
        Old New()
        {
            padding.Add(new byte[2000]);
            return new Old { Any = padding };
        }
        Old field = New(), structure = New(), inline = New(), exchange = New(), compare = New(), written = New(), byRef = New(), cloned = New(), copied = New(), watched = New();
        Young?[] small = new Young?[3], large = new Young?[200_000], copy = new Young?[500], overlapping = new Young?[60_000], filled = new Young?[100], sorted = new Young?[50];
        var pairs = new KeyValue<Young?, long>[300];
        var pairsCopied = new KeyValue<Young?, long>[300];
        var grid = new Young?[30, 30];
        object box = new KeyValue<Young?, long>();
        var list = new List<Young?>();
        var dictionary = new Dictionary<int, Young?>();
        object key = new();
        var dependentKey = new Old();
        var table = new ConditionalWeakTable<object, object>();
        var dependent = new System.Runtime.DependentHandle(dependentKey, null);
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(null);
        var weak = new WeakReference(null);
        Old called = New(), byStruct = New(), byRefCall = New(), boxed = New();
        object?[] objects = new object?[40], markers = new Marked?[40]; // the second needs a check for each store
        var spanCopy = new Young?[300];
        Young? captured = null;
        int at = 0, slot = 0;
        var stores = new List<(string, Action<Young?>, Func<Young?>)>
        {
            ("a field", y => field.Field = y, () => field.Field),
            ("a field that is a struct", y => structure.Struct = new KeyValue<Young?, long> { Key = y, Value = 1 }, () => structure.Struct.Key),
            ("a method that ends with the store", y => SetField(called, y), () => called.Field),
            ("a method that copies a struct", y => SetStruct(byStruct, new KeyValue<Young?, long> { Key = y, Value = 3 }), () => byStruct.Struct.Key),
            ("a method that gets a ref", y => SetRef(ref byRefCall.Field, y), () => byRefCall.Field),
            ("an array of objects", y => SetElement(objects, 21, y), () => (Young?)objects[21]),
            ("an array with a check of the type", y => SetElement(markers, 21, y == null ? null : new Marked(y)), () => ((Marked?)markers[21])?.Young),
            ("Span.CopyTo", y => new Young?[] { null, y }.AsSpan().CopyTo(spanCopy.AsSpan(150)), () => spanCopy[151]),
            ("a new box", y => boxed.Any = new KeyValue<Young?, long> { Key = y }, () => boxed.Any is KeyValue<Young?, long> pair ? pair.Key : null),
            ("an inline array", y => inline.Five[3] = y, () => inline.Five[3]),
            ("Interlocked.Exchange", y => Interlocked.Exchange(ref exchange.Field, y), () => exchange.Field),
            ("Interlocked.CompareExchange", y => Interlocked.CompareExchange(ref compare.Field, y, compare.Field), () => compare.Field),
            ("Volatile.Write", y => Volatile.Write(ref written.Field, y), () => written.Field),
            ("a ref", y => { ref Young? to = ref byRef.Struct.Key; to = y; }, () => byRef.Struct.Key),
            ("a small array", y => small[2] = y, () => small[2]),
            ("a large array", y => large[at = (at + 71_993) % large.Length] = y, () => large[at]),
            ("a struct in an array", y => pairs[177] = new KeyValue<Young?, long> { Key = y, Value = 2 }, () => pairs[177].Key),
            ("a copied array of structs", y => new KeyValue<Young?, long>[] { new(), new() { Key = y } }.CopyTo(pairsCopied, 100), () => pairsCopied[101].Key),
            ("a two-dimensional array", y => grid[17, 5] = y, () => grid[17, 5]),
            ("Array.Copy", y => Array.Copy(new Young?[] { null, y, null }, 0, copy, 300, 3), () => copy[301]),
            ("Array.Copy within a large array", y => { overlapping[10] = y; Array.Copy(overlapping, 0, overlapping, 20_000, 30_000); overlapping[10] = null; }, () => overlapping[20_010]),
            ("Span.Fill", y => filled.AsSpan(50).Fill(y), () => filled[99]),
            ("Array.Reverse", y => { Array.Clear(sorted); sorted[0] = y; Array.Reverse(sorted); }, () => sorted[49]),
            ("a box", y => Unsafe.Unbox<KeyValue<Young?, long>>(box).Key = y, () => ((KeyValue<Young?, long>)box).Key),
            ("a list", y => { if (list.Count > 5000) list.Clear(); list.Add(y); }, () => list.Count == 0 ? null : list[^1]),
            ("a dictionary", y => dictionary[slot = (slot + 1) % 100] = y, () => dictionary.GetValueOrDefault(slot)),
            ("a cloned array", y => cloned.Any = new object?[] { y }.Clone(), () => (Young?)(cloned.Any as object?[])?[0]),
            ("a cloned object", y => copied.Any = new Old { Field = y }.Copy(), () => (copied.Any as Old)?.Field),
            ("a dependent handle", y => dependent.Dependent = y, () => (Young?)dependent.Dependent),
            ("a ConditionalWeakTable", y => { if (y == null) table.Remove(key); else table.AddOrUpdate(key, y); }, () => table.TryGetValue(key, out object? y) ? (Young)y : null),
            ("a GCHandle", y => handle.Target = y, () => (Young?)handle.Target),
            ("a weak reference", y => { watched.Field = y; weak.Target = y; }, () => watched.Field == weak.Target ? watched.Field : throw new CheckFailedException("a weak reference lost a new object")),
            ("a captured variable", y => captured = y, () => { GC.KeepAlive(dependentKey); return captured; }),
            ("a thread static", y => t_young = y, () => t_young),
        };
        if (alone)
        {
            stores.Add(("a static field", y => s_young = y, () => s_young));
        }
        return [.. stores];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Put(Action<Young?> put, int number) => put(new Young(number));

    /// <summary>
    /// The only reference to a new object is in an old one. A collector that looks only at what is new has to notice each kind
    /// of store, and must not forget it before the object is old itself.
    /// </summary>
    private static void OldToNew(Run run)
    {
        int first = 0;
        run.Parallel(run.Threads, (index, rng) =>
        {
            var stores = Stores(alone: index == 0 && Interlocked.Exchange(ref first, 1) == 0 && s_oldToNew.TryEnter());
            var expected = new int[stores.Length]; // 0: null
            Heap.Full();
            Heap.Full();
            for (int round = run.Scale(120); round > 0; round--)
            {
                for (int i = 0; i < stores.Length; i++)
                {
                    if (rng.OneIn(3))
                    {
                        // The others keep what they have, for several collections.
                        expected[i] = rng.OneIn(8) ? 0 : rng.Between(1, 1 << 30);
                        if (expected[i] == 0) stores[i].Put(null); else Put(stores[i].Put, expected[i]);
                    }
                    if (rng.OneIn(10))
                    {
                        Heap.Garbage(rng, 10);
                    }
                }
                Heap.Garbage(rng, 50);
                if (rng.OneIn(20)) GC.Collect(); else GC.Collect(rng.Next(2), GCCollectionMode.Forced, blocking: true);
                Heap.Garbage(rng, 200);
                for (int i = 0; i < stores.Length; i++)
                {
                    var actual = stores[i].Get();
                    if (expected[i] == 0 ? actual != null : actual == null || actual.Number != expected[i] || !actual.Intact)
                    {
                        Check.Fail($"what was stored through {stores[i].Name} in an old object is {(actual == null ? "gone" : "changed")}");
                    }
                }
            }
            if (Array.Exists(stores, s => s.Name == "a static field"))
            {
                s_oldToNew.Exit();
            }
        });
    }

    private static readonly Lock s_oldToNew = new();

    // Objects of all sizes with places for references. What was stored last in each place is known.

    private abstract class Place
    {
        public readonly int[] Expected = new int[3];

        protected abstract ref Young? this[int index] { get; }
        protected virtual int Count => 3;

        /// <summary>In one of the places: the first, one in the middle, the last (small objects have only two).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Store(int index, int number, int way)
        {
            index %= Count;
            Expected[index] = number;
            var young = new Young(number);
            switch (way)
            {
                case 0: this[index] = young; break;
                case 1: Interlocked.Exchange(ref this[index], young); break;
                case 2: Volatile.Write(ref this[index], young); break;
                default: Copy(index, young); break;
            }
        }

        protected virtual void Copy(int index, Young young) => new Young?[] { young }.AsSpan().CopyTo(new Span<Young?>(ref this[index]));

        public void Verify(string where)
        {
            for (int i = 0; i < Expected.Length; i++)
            {
                if (Expected[i] != 0 && (this[i] is not { } young || young.Number != Expected[i] || !young.Intact))
                {
                    Check.Fail($"what was stored in place {i} of a {GetType().Name} {where} is {(this[i] == null ? "gone" : "changed")}");
                }
            }
        }
    }

    private struct Longs<T>
    {
        public T Numbers;
        public Young? Last;
    }

    /// <summary>16 to 56 bytes, also those that are no multiple of 16, so that neighbours share what a table has one entry for.</summary>
    private sealed class SmallPlace<T> : Place
    {
        private Young? _first;
        private Longs<T> _rest;

        protected override int Count => 2;
        protected override ref Young? this[int index]
        {
            get
            {
                if (index == 0) return ref _first;
                return ref _rest.Last;
            }
        }
    }

    private sealed class ArrayPlace(int length) : Place
    {
        private readonly Young?[] _items = new Young?[length];

        private int Position(int index) => index switch { 0 => 0, 1 => _items.Length / 2, _ => _items.Length - 1 };
        protected override ref Young? this[int index] => ref _items[Position(index)];
        protected override void Copy(int index, Young young)
        {
            // Its neighbours are written, too, with what they had.
            int from = Math.Max(0, Position(index) - 2), count = Math.Min(5, _items.Length - from);
            var some = new Young?[count];
            Array.Copy(_items, from, some, 0, count);
            some[Position(index) - from] = young;
            Array.Copy(some, 0, _items, from, count);
        }
    }

    private sealed class StructArrayPlace(int length) : Place
    {
        private readonly KeyValue<Young?, (long, long)>[] _items = new KeyValue<Young?, (long, long)>[length];

        private int Position(int index) => index switch { 0 => 0, 1 => _items.Length / 2, _ => _items.Length - 1 };
        protected override ref Young? this[int index] => ref _items[Position(index)].Key;
        protected override void Copy(int index, Young young) =>
            _items[Position(index)] = new KeyValue<Young?, (long, long)> { Key = young, Value = (young.Number, 0) };
    }

    private static Place NewPlace(Rng rng)
    {
        return rng.Next(12) switch
        {
            0 or 1 => new SmallPlace<byte>(),
            2 or 3 => new SmallPlace<(long, long)>(),
            4 => new SmallPlace<(long, long, long)>(),
            5 => new SmallPlace<ManyLongs>(), // 5.6 KB
            6 or 7 => new ArrayPlace(rng.Between(3, 30)),
            8 => new ArrayPlace(rng.Between(32, 2050)), // up to 16 KB
            9 => new ArrayPlace(rng.OneIn(4) ? rng.Between(2040, 20_000) : rng.Between(3, 60)),
            10 => new StructArrayPlace(rng.Between(3, 40)),
            _ => new StructArrayPlace(rng.OneIn(4) ? rng.Between(500, 3000) : rng.Between(3, 100)),
        };
    }

    /// <summary>
    /// Objects that have survived exactly one collection, or none, next to older ones, in gaps that others have left; into each a reference to a new
    /// object is stored, which nothing else refers to. The heap grows during the test, so a collector that changes its ways with a
    /// certain size does so while threads store.
    /// </summary>
    private static void JustOld(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var places = new Place?[run.Scale(6000)];
            int filled = Math.Min(50, places.Length);
            for (int round = run.Scale(120); round > 0; round--)
            {
                for (int i = 0; i < filled; i++)
                {
                    if (places[i] == null || rng.OneIn(4))
                    {
                        places[i] = NewPlace(rng);
                    }
                }
                if (!rng.OneIn(3))
                {
                    GC.Collect(0);
                }
                for (int i = 0; i < filled; i++)
                {
                    if (rng.OneIn(3))
                    {
                        places[i]!.Store(rng.Next(3), rng.Between(1, 1 << 30), rng.Next(4));
                    }
                }
                Heap.Garbage(rng, 20);
                GC.Collect(rng.OneIn(20) ? 2 : 0);
                Heap.Garbage(rng, 200);
                for (int i = 0; i < filled; i++)
                {
                    places[i]!.Verify("that was new or had survived few collections");
                }
                filled = Math.Min(places.Length, filled + filled / 8 + 1);
            }
        });
    }

    /// <summary>
    /// Large arrays that fill their pages nearly to the end, one behind the other. Stores into the last elements of one and the first of
    /// the next are close to each other in memory, but belong to different objects.
    /// </summary>
    private static void LargeNeighbours(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int round = run.Scale(20); round > 0; round--)
            {
                var arrays = new Young?[30][];
                for (int i = 0; i < arrays.Length; i++)
                {
                    int bytes = rng.Between(5, 12) * 4096 - 16 - Heap.HeaderSize; // for the elements
                    arrays[i] = new Young?[bytes / 8 - rng.Next(3)];
                }
                var expected = new (int First, int Last)[arrays.Length];
                GC.Collect();
                for (int step = 0; step < 10; step++)
                {
                    for (int i = 0; i < arrays.Length; i++)
                    {
                        if (rng.OneIn(2))
                        {
                            PutAt(arrays[i], arrays[i].Length - 1, expected[i].Last = rng.Between(1, 1 << 30));
                        }
                        if (rng.OneIn(2))
                        {
                            PutAt(arrays[i], 0, expected[i].First = rng.Between(1, 1 << 30));
                        }
                    }
                    GC.Collect(0);
                    Heap.Garbage(rng, 200);
                    for (int i = 0; i < arrays.Length; i++)
                    {
                        Verify(arrays[i][0], expected[i].First, "first");
                        Verify(arrays[i][^1], expected[i].Last, "last");
                    }
                }
            }
        });

        static void Verify(Young? actual, int expected, string which)
        {
            if (expected != 0 && (actual == null || actual.Number != expected || !actual.Intact))
            {
                Check.Fail($"the {which} element of a large array {(actual == null ? "is gone" : "changed")}");
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PutAt(Young?[] array, int index, int number) => array[index] = new Young(number);

    /// <summary>One thread makes an object, another one stores into it at once, and the first forgets it.</summary>
    private static void HandedOver(Run run)
    {
        int count = Math.Max(2, run.Threads);
        var slots = new Place?[count];
        run.Parallel(count, (index, rng) =>
        {
            var mine = new Place?[500];
            for (int i = run.Scale(30_000); i > 0; i--)
            {
                // To the next thread, or away if it has not taken the last one.
                Volatile.Write(ref slots[(index + 1) % count], NewPlace(rng));
                if (Interlocked.Exchange(ref slots[index], null) is { } place)
                {
                    place.Store(rng.Next(3), i, rng.Next(4));
                    int at = rng.Next(mine.Length);
                    mine[at]?.Verify("that another thread had made");
                    mine[at] = place;
                }
                else if (mine[rng.Next(mine.Length)] is { } other)
                {
                    other.Store(rng.Next(3), i, rng.Next(4));
                }
                if (rng.OneIn(300))
                {
                    GC.Collect(rng.OneIn(20) ? 2 : 0);
                }
            }
            foreach (var place in mine)
            {
                place?.Verify("that another thread had made");
            }
        });
    }

    /// <summary>A store to null has to be an exception, also where a write barrier or a collector's own code does the store.</summary>
    private static void StoresThroughNull(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var young = new Young(1);
            var value = new KeyValue<Young?, long> { Key = young };
            for (int round = run.Scale(30); round > 0; round--)
            {
                Throws("a field", () => Heap.Opaque<Old?>(null)!.Field = young);
                Throws("a method that ends with the store", () => SetField(null!, young));
                Throws("a ref", () => SetRef(ref Unsafe.NullRef<Young?>(), young));
                Throws("a struct", () => SetStruct(null!, value));
                Throws("an array", () => SetElement(null!, 0, young));
                Throws("Interlocked.Exchange", () => Interlocked.Exchange(ref Unsafe.NullRef<Young?>(), young));
                Throws("Volatile.Write", () => Volatile.Write(ref Unsafe.NullRef<Young?>(), young));
                Heap.Garbage(rng, 2000);
                Heap.Some(rng);
                Check.That(young.Intact, "an object changed that was to be stored through null");
            }
        });

        static void Throws(string how, Action store)
        {
            try
            {
                store();
            }
            catch (NullReferenceException)
            {
                return;
            }
            Check.Fail($"a store through null, by {how}, was no exception");
        }
    }

    /// <summary>
    /// The method that stores through null also catches the exception, and there is a collection before, in the filter and in the catch: everything that the
    /// method holds must be found from a place in the middle of the store, whatever that is at the moment, an instruction or a call.
    /// </summary>
    private static void StoresThroughNullCaughtHere(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int round = run.Scale(10); round > 0; round--)
            {
                Check.Equal(33 * 4, StoreAndCatch(null, rng, 3), "what the handlers of a store through null did");
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int StoreAndCatch(Old? target, Rng rng, int depth)
    {
        Young a = new(1), b = new(2), c = new(3);
        int sum = 0;
        for (int i = 0; i < 3; i++)
        {
            var d = new Young(4 + i);
            long number = i * 7L;
            double real = i + 0.5;
            try
            {
                target!.Field = a;
                Check.Fail("a store through null was no exception");
            }
            catch (NullReferenceException) when (CollectAndCheck(d, rng))
            {
                Heap.Garbage(rng, 200);
                GC.Collect(0);
                Check.That(a.Intact && b.Intact && c.Intact && d.Intact && a.Number == 1 && b.Number == 2 && c.Number == 3 && d.Number == 4 + i,
                    "an object of a method changed that caught its own store through null");
                Check.That(number == i * 7L && real == i + 0.5, "a number of a method changed that caught its own store through null");
                sum++;
            }
            finally
            {
                sum += 10;
            }
        }
        return depth == 0 ? sum : sum + StoreAndCatch(target, rng, depth - 1);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CollectAndCheck(Young young, Rng rng)
    {
        Heap.Garbage(rng, 200);
        GC.Collect(0);
        return young.Intact;
    }

    /// <summary>
    /// Threads are stopped anywhere in a loop without calls, also right at a store. Alone, this is the test for a collector that changes the code of the stores
    /// while the program runs: the first collections of the process find all threads in such loops.
    /// </summary>
    private static void StoresInLoopsWithoutCalls(Run run)
    {
        bool stop = false;
        run.Parallel(run.Threads + 1, (index, rng) =>
        {
            if (index == 0)
            {
                try
                {
                    for (int i = run.Scale(500); i > 0; i--)
                    {
                        GC.Collect(i % 10 == 0 ? 2 : 0);
                        if (i % 4 == 0)
                        {
                            Thread.Yield();
                        }
                    }
                }
                finally
                {
                    Volatile.Write(ref stop, true);
                }
                return;
            }
            var array = new Young?[64];
            var old = new Old();
            var pool = new Young[16];
            while (!Volatile.Read(ref stop))
            {
                for (int i = 0; i < pool.Length; i++)
                {
                    pool[i] = new Young(i);
                }
                for (int k = 0; k < 2000; k++)
                {
                    for (int i = 0; i < array.Length; i++)
                    {
                        array[i] = pool[(i + k) & 15];
                        old.Field = pool[i & 15];
                    }
                }
                for (int i = 0; i < array.Length; i++)
                {
                    Check.That(array[i]!.Intact && array[i]!.Number == ((i + 1999) & 15), "a store in a loop without calls was lost, or its object was");
                }
                Check.That(old.Field!.Intact && old.Field.Number == 15, "a store in a loop without calls was lost, or its object was");
            }
        });
    }

    /// <summary>A list so long that marking it recursively would overflow any stack.</summary>
    private static void LongList(Run run)
    {
        int count = run.Scale(1_500_000);
        Link? first = null;
        for (int i = 0; i < count; i++)
        {
            first = new Link { Next = first, Value = i };
        }
        var last = first;
        for (var link = first; link != null; link = link.Next)
        {
            if (link.Next != null)
            {
                link.Next.Other = link; // and back
            }
            last = link;
        }
        first = null;
        Heap.Full();
        long sum = 0;
        int length = 0;
        for (var link = last; link != null; link = link.Other)
        {
            sum += link.Value;
            length++;
        }
        Check.Equal(count, length, "the length of a list");
        Check.Equal((long)count * (count - 1) / 2, sum, "the sum of a list");
    }

    /// <summary>
    /// A long chain in which each object has many others to remember: a mark stack grows with every step along the chain, whatever
    /// the order, unless the last reference happens to be the chain.
    /// </summary>
    private static void Comb(Run run)
    {
        const int width = 20;
        int length = run.Scale(100_000);
        static int Chain(int i) => (int)(Rng.Mix((ulong)i) % width);
        object[] first = [];
        for (int i = length - 1; i >= 0; i--)
        {
            var node = new object[width];
            for (int j = 0; j < width; j++)
            {
                node[j] = j == Chain(i) ? first : new object[] { new int[] { i, j } };
            }
            first = node;
        }
        for (int round = 0; round < 2; round++)
        {
            Heap.Full();
            Heap.Garbage(run.Rng, 20_000);
            var at = first;
            for (int i = 0; i < length; i++)
            {
                for (int j = 0; j < width; j++)
                {
                    if (j != Chain(i) && (((object[])at[j])[0] is not int[] numbers || numbers[0] != i || numbers[1] != j))
                    {
                        Check.Fail($"tooth {j} of object {i} of a long chain changed");
                    }
                }
                at = (object[])at[Chain(i)];
            }
            Check.Equal(0, at.Length, "the length of the last object of a chain");
        }
    }

    private static void DeepTree(Run run)
    {
        const int depth = 17;
        int built = 0;
        object Build(int level)
        {
            built++;
            return level == 0 ? new object() : level % 2 == 0
                ? new object[] { Build(level - 1), Build(level - 1) }
                : new KeyValuePair<object, object>(Build(level - 1), Build(level - 1));
        }
        int Size(object node) => 1 + node switch
        {
            object[] array => Size(array[0]) + Size(array[1]),
            KeyValuePair<object, object> pair => Size(pair.Key) + Size(pair.Value),
            _ => 0,
        };
        var tree = Build(depth);
        // Arrays in arrays: each object is the only way to the next.
        object nested = "end";
        for (int i = 0; i < 300_000; i++)
        {
            nested = new object[] { nested };
        }
        for (int i = 0; i < run.Scale(3); i++)
        {
            Heap.Garbage(run.Rng, 20_000);
            Heap.Full();
            Check.Equal(built, Size(tree), "the size of a tree");
        }
        int layers = 0;
        for (; nested is object[] inner; layers++)
        {
            nested = inner[0];
        }
        Check.Equal(300_000, layers, "the depth of nested arrays");
        Check.That(nested is "end", "the innermost value of nested arrays changed");
    }

    private static void Wide(Run run)
    {
        var items = new object?[run.Scale(1_000_000)];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = i % 3 == 0 ? new Link { Value = i } : i;
        }
        for (int round = 0; round < 3; round++)
        {
            Heap.Full();
            for (int i = 0; i < items.Length; i++)
            {
                int value = items[i] is Link link ? link.Value : (int)items[i]!;
                if (value != i)
                {
                    Check.Fail($"element {i} of a large array has the value {value}");
                }
            }
            for (int i = round; i < items.Length; i += 2)
            {
                items[i] = i % 3 == 0 ? new Link { Value = i } : i;
            }
        }
    }

    // Pointer maps that random graphs do not have

    private struct Holder<T>
    {
        public T? First;
        public int Number;
        public T? Second;
    }

    [InlineArray(33)]
    private struct Row<T>
    {
        private Holder<T> _first;
    }

    private sealed class Nested
    {
        public Holder<Holder<string>> Deep;
        public (string?, int, (object?, byte, string?)) Tuple;
        public Row<string> Row;
        public Holder<string>? Maybe;
        public Memory<char> Memory;
    }

    private static string Text(int number) => "text " + number;

    private static void Shapes(Run run)
    {
        const int count = 300;
        var nested = new Nested[count];
        var rows = new Row<string>[count];
        var jagged = new string[count][][];
        var cube = new Holder<string>[6, 7, 8];
        var memories = new ReadOnlyMemory<char>[count];
        var maybes = new Holder<string>?[count];
        var tuples = new (int, string, short, object, string)[count];
        var empty = new object[count];
        for (int i = 0; i < count; i++)
        {
            var n = nested[i] = new Nested();
            n.Deep.First.Second = Text(i);
            n.Deep.Second.First = Text(i + 1);
            n.Deep.Number = n.Deep.First.Number = i;
            n.Tuple = (Text(i), i, (Text(i + 1), (byte)i, Text(i + 2)));
            n.Maybe = new Holder<string> { First = Text(i), Number = i, Second = Text(i + 1) };
            n.Memory = Text(i).ToCharArray();
            for (int j = 0; j < 33; j++)
            {
                n.Row[j].Second = rows[i][j].First = Text(i + j);
                n.Row[j].Number = rows[i][j].Number = j;
            }
            jagged[i] = [[Text(i)], [], [Text(i + 1), Text(i + 2)]];
            cube[i % 6, i % 7, i % 8] = new() { First = Text(i % 168), Number = i % 168, Second = Text(i % 168) };
            memories[i] = Text(i).AsMemory(5);
            maybes[i] = i % 2 == 0 ? null : new Holder<string> { First = Text(i), Second = Text(i) };
            tuples[i] = (i, Text(i), (short)i, i, Text(i + 1));
            empty[i] = (i % 4) switch { 0 => new object(), 1 => new object[0, 3], 2 => new string[0][], _ => new byte[i % 7, 1] };
        }
        for (int round = run.Scale(5); round > 0; round--)
        {
            Heap.Some(run.Rng);
            Heap.Garbage(run.Rng, 2000);
            for (int i = 0; i < count; i++)
            {
                var n = nested[i];
                bool ok = n.Deep.First.Second == Text(i) && n.Deep.Second.First == Text(i + 1) && n.Deep.Number == i && n.Deep.First.First == null
                    && n.Tuple.Equals((Text(i), i, (Text(i + 1), (byte)i, Text(i + 2))))
                    && n.Maybe is { } maybe && maybe.First == Text(i) && maybe.Second == Text(i + 1) && maybe.Number == i
                    && n.Memory.Span.SequenceEqual(Text(i));
                Check.That(ok, $"nested structs in object {i} changed");
                for (int j = 0; j < 33; j++)
                {
                    Check.That(n.Row[j].Second == Text(i + j) && rows[i][j].First == Text(i + j) && n.Row[j].Number == j && n.Row[j].First == null,
                        $"element {j} of the inline array in object {i} changed");
                }
                Check.That(jagged[i][0][0] == Text(i) && jagged[i][1].Length == 0 && jagged[i][2][1] == Text(i + 2), $"jagged array {i} changed");
                var cell = cube[i % 6, i % 7, i % 8];
                Check.That(cell.First == Text(cell.Number) && cell.Second == cell.First, $"cell {i} of a three-dimensional array changed");
                Check.That(memories[i].Span.SequenceEqual(i.ToString()), $"memory {i} changed");
                Check.That(maybes[i] is { } value ? i % 2 == 1 && value.First == Text(i) && value.Second == Text(i) : i % 2 == 0, $"nullable {i} changed");
                Check.That(tuples[i] is var (a, b, c, d, e) && a == i && b == Text(i) && c == (short)i && d is int boxed && boxed == i && e == Text(i + 1), $"tuple {i} changed");
                Check.That(empty[i] is Array ? ((Array)empty[i]).Length == (i % 4 == 3 ? i % 7 : 0) : i % 4 == 0, $"empty object {i} changed");
            }
        }
    }

    /// <summary>Overlapping copies, sorts and reversals of arrays of references, while others collect.</summary>
    private static void CopyReferences(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int round = run.Scale(12); round > 0; round--)
            {
                int length = rng.OneIn(3) ? rng.Between(20_000, 60_000) : rng.Between(1, 2000);
                var items = new Link[length];
                var expected = new int[length];
                for (int i = 0; i < length; i++)
                {
                    items[i] = new Link { Value = expected[i] = rng.Next(1 << 30) };
                }
                for (int step = 0; step < 20; step++)
                {
                    int from = rng.Next(length), to = rng.Next(length), count = rng.Next(length - Math.Max(from, to) + 1);
                    switch (rng.Next(5))
                    {
                        case 0:
                            Array.Copy(items, from, items, to, count);
                            Array.Copy(expected, from, expected, to, count);
                            break;
                        case 1:
                            Array.Reverse(items, from, count);
                            Array.Reverse(expected, from, count);
                            break;
                        case 2:
                            items = (Link[])items.Clone();
                            break;
                        case 3:
                            for (int i = from; i < from + count; i++)
                            {
                                items[i] = new Link { Value = expected[i] = i };
                            }
                            break;
                        default:
                            items.AsSpan(from, count).Sort((a, b) => a.Value.CompareTo(b.Value));
                            expected.AsSpan(from, count).Sort();
                            break;
                    }
                    if (rng.OneIn(4))
                    {
                        Heap.Some(rng);
                    }
                }
                for (int i = 0; i < length; i++)
                {
                    if (items[i].Value != expected[i])
                    {
                        Check.Fail($"element {i} of {length} is {items[i].Value} instead of {expected[i]}");
                    }
                }
            }
        });
    }
}
