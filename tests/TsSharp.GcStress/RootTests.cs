using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace TsSharp.GcStress;

/// <summary>Where references start: statics, thread statics, stacks, registers; and objects that the compiler made.</summary>
internal static partial class RootTests
{
    public static readonly Test[] All =
    [
        new("root.statics", Statics, Alone: true),
        new("root.thread-statics", ThreadStatics),
        new("root.frozen", Frozen, Alone: true),
        new("root.frozen-as-key", FrozenAsKey, Alone: true),
        new("root.types", Types, Alone: true),
        new("root.collectible-types", CollectibleTypes),
        new("root.recursion", Recursion),
        new("root.registers", Registers),
        new("root.exceptions", Exceptions),
        new("root.exception-filters", ExceptionFilters),
        new("root.callbacks", Callbacks),
        new("root.big-frames", BigFrames),
        new("root.guessed", Guessed, Alone: true),
    ];

    private static object? s_object;
    private static int[]? s_array;
    private static (string?, object?) s_struct;
    private static readonly List<object> s_list = [];
    private static volatile string? s_volatile;

    private static class Generic<T>
    {
        public static T[]? Items;
        public static object? Other;
        [ThreadStatic] public static T[]? OnThread;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetStatics(int i)
    {
        s_object = new int[] { i };
        s_array = [i];
        s_struct = (i.ToString(), new int[] { i });
        s_list.Clear();
        s_list.Add(i.ToString());
        s_volatile = i.ToString();
        Generic<int>.Items = [i];
        Generic<string>.Items = [i.ToString()];
        Generic<string>.Other = i;
        Generic<List<string>>.Items = [[i.ToString()]];
        Generic<List<string>>.Other = i.ToString();
    }

    private static void Statics(Run run)
    {
        for (int i = 1; i <= run.Scale(30); i++)
        {
            SetStatics(i);
            string text = i.ToString();
            Heap.Garbage(run.Rng, 2000);
            Heap.Some(run.Rng);
            GC.Collect();
            Heap.Garbage(run.Rng, 2000);
            Check.That(((int[])s_object!)[0] == i && s_array![0] == i && s_struct.Item1 == text && ((int[])s_struct.Item2!)[0] == i
                && (string)s_list[0] == text && s_volatile == text, "a static field changed");
            Check.That(Generic<int>.Items![0] == i && Generic<string>.Items![0] == text && (int)Generic<string>.Other! == i
                && Generic<List<string>>.Items![0][0] == text && (string)Generic<List<string>>.Other! == text, "a static field of a generic type changed");
        }
    }

    [ThreadStatic] private static object? t_object;
    [ThreadStatic] private static (int, string?) t_struct;
    [ThreadStatic] private static Dictionary<int, string>? t_dictionary;

    private static void ThreadStatics(Run run)
    {
        var local = new ThreadLocal<int[]>(() => [Environment.CurrentManagedThreadId]);
        var async = new AsyncLocal<string>();
        var dead = new List<WeakReference>();
        for (int round = run.Scale(5); round > 0; round--)
        {
            run.Parallel(run.Threads * 2, (index, rng) =>
            {
                Check.That(t_object == null && t_struct.Item2 == null && Generic<string>.OnThread == null, "a new thread has a value of another");
                for (int i = 0; i < 5; i++)
                {
                    int number = index * 100 + i;
                    t_object = new int[] { number };
                    t_struct = (number, number.ToString());
                    (t_dictionary ??= [])[number] = number.ToString();
                    Generic<string>.OnThread = [number.ToString()];
                    Generic<int>.OnThread = [number];
                    async.Value = number.ToString();
                    if (i == 0)
                    {
                        lock (dead) dead.Add(new WeakReference(t_dictionary));
                    }
                    Heap.Garbage(rng, 500);
                    Heap.Some(rng);
                    GC.Collect();
                    Check.That(((int[])t_object)[0] == number && t_struct == (number, number.ToString()) && t_dictionary[index * 100] == (index * 100).ToString()
                        && Generic<string>.OnThread[0] == number.ToString() && Generic<int>.OnThread[0] == number, "a thread static changed");
                    Check.That(local.Value![0] == Environment.CurrentManagedThreadId && async.Value == number.ToString(), "a thread-local value changed");
                }
            });
        }
        Check.That(Heap.Reaches(() => !dead.Exists(d => d.IsAlive)), "thread statics of threads that have ended stay alive");
    }

    // ILC runs simple static constructors at compile time and writes the objects they make into the program ("frozen"):
    // outside of the heap, but the collector meets them everywhere.

    private sealed class Counter(int value)
    {
        public int Value = value;
    }

    /// <summary>ILC may freeze it as long as nobody assigns the reference after the constructor.</summary>
    private sealed class Pair(Counter first, string second)
    {
        public readonly Counter First = first;
        public readonly string Second = second;
        public int Number;
    }

    /// <summary>As above, but a method assigns the reference: if this were frozen, the collector would not find the target.</summary>
    private sealed class Cell(object? target)
    {
        public object? Target = target;
    }

    /// <summary>Its reference is always null, as far as ILC can see.</summary>
    private sealed class NeverAssigned(int number)
    {
        public object? Target;
        public int Number = number;
    }

    /// <summary>As above, but reflection assigns it.</summary>
    private sealed class AssignedByReflection(int number)
    {
        public readonly object? Target;
        public int Number = number;
    }

    private static class FrozenNeverAssigned { public static readonly NeverAssigned Value = new(1); }
    private static class FrozenByReflection { public static readonly AssignedByReflection Value = new(2); }
    private static class FrozenCounter { public static readonly Counter Value = new(5); }
    private static class FrozenPair { public static readonly Pair Value = new(new Counter(6), "six"); }
    private static class FrozenCell { public static readonly Cell Value = new(null); }
    private static class FrozenCellWithText { public static readonly Cell Value = new("text"); }
    private static class FrozenArray { public static readonly int[] Value = [1, 2, 3, 4, 5]; }
    private static class FrozenBox { public static readonly object Value = 42; }
    private static class FrozenDelegate { public static readonly Func<int, int> Value = Twice; }
    private static class FrozenObject { public static readonly object Value = new(); }
    private static class ReplacedArray { public static int[] Value = [7, 8, 9]; public static object Other = 43; public static string Text = "before"; }

    private static int Twice(int x) => 2 * x;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssignCells(int i)
    {
        FrozenCell.Value.Target = new int[] { i };
        FrozenCellWithText.Value.Target = i.ToString();
        ReplacedArray.Value = [i, i, i];
        ReplacedArray.Other = i;
        ReplacedArray.Text = i.ToString();
        typeof(AssignedByReflection).GetField(nameof(AssignedByReflection.Target))!.SetValue(FrozenByReflection.Value, new int[] { i });
    }

    private static void Frozen(Run run)
    {
        var places = new List<string>();
        foreach (var (name, value) in new (string, object)[]
        {
            ("object with a number", FrozenCounter.Value), ("object with readonly references", FrozenPair.Value), ("object with a reference that changes", FrozenCell.Value),
            ("the same with a string", FrozenCellWithText.Value), ("array", FrozenArray.Value), ("box", FrozenBox.Value), ("delegate", FrozenDelegate.Value),
            ("empty object", FrozenObject.Value), ("array in a static that changes", ReplacedArray.Value), ("string literal", "a literal"), ("type", typeof(Counter)),
            ("object whose reference is always null", FrozenNeverAssigned.Value), ("the same, but reflection assigns it", FrozenByReflection.Value),
        })
        {
            if (Heap.IsFrozen(value))
            {
                places.Add(name);
            }
        }
        Run.Note($"frozen: {(places.Count == 0 ? "nothing" : string.Join(", ", places))}");

        int before = FrozenCounter.Value.Value;
        int hash = RuntimeHelpers.GetHashCode(FrozenPair.Value);
        for (int i = 1; i <= run.Scale(30); i++)
        {
            FrozenCounter.Value.Value++;
            FrozenPair.Value.First.Value = FrozenPair.Value.Number = i;
            FrozenArray.Value[2] = i;
            AssignCells(i);
            lock (FrozenObject.Value)
            {
                Heap.Garbage(run.Rng, 2000);
                Heap.Some(run.Rng);
                GC.Collect();
                Heap.Garbage(run.Rng, 2000);
                Check.That(Monitor.IsEntered(FrozenObject.Value), "a lock on a frozen object was lost");
            }
            Check.That(FrozenCell.Value.Target is int[] array && array[0] == i, "what a preinitialized object refers to since the program runs changed");
            Check.That(FrozenByReflection.Value.Target is int[] late && late[0] == i, "what a preinitialized object refers to since reflection assigned it changed");
            FrozenNeverAssigned.Value.Number = i;
            Check.That(FrozenNeverAssigned.Value.Target == null && FrozenNeverAssigned.Value.Number == i, "a preinitialized object changed");
            Check.That(FrozenCellWithText.Value.Target is string text && text == i.ToString(), "what a preinitialized object with a string refers to since the program runs changed");
            Check.That(ReplacedArray.Value[1] == i && (int)ReplacedArray.Other == i && ReplacedArray.Text == i.ToString(), "a preinitialized static that was assigned later changed");
            Check.That(FrozenCounter.Value.Value == before + i && FrozenPair.Value.First.Value == i && FrozenPair.Value.Second == "six" && FrozenArray.Value[2] == i
                && FrozenArray.Value[4] == 5 && (int)FrozenBox.Value == 42 && FrozenDelegate.Value(i) == 2 * i, "a frozen object changed");
            Check.Equal(hash, RuntimeHelpers.GetHashCode(FrozenPair.Value), "the hash code of a frozen object");
        }
    }

    /// <summary>A frozen object is always alive: so are weak references to it, and what a table holds for it.</summary>
    private static void FrozenAsKey(Run run)
    {
        var table = new ConditionalWeakTable<object, int[]>();
        object[] keys = [FrozenCounter.Value, FrozenPair.Value, FrozenArray.Value, FrozenBox.Value, FrozenObject.Value, "another literal", typeof(Pair)];
        var weak = new WeakReference[keys.Length * 2];
        var pins = new GCHandle[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            table.Add(keys[i], [i]);
            weak[2 * i] = new WeakReference(keys[i]);
            weak[2 * i + 1] = new WeakReference(keys[i], trackResurrection: true);
            pins[i] = GCHandle.Alloc(keys[i]);
        }
        keys = null!; // now only the program itself refers to them
        for (int round = 0; round < run.Scale(5); round++)
        {
            Heap.Full();
            Heap.Garbage(run.Rng, 3000);
            for (int i = 0; i < pins.Length; i++)
            {
                Check.That(weak[2 * i].IsAlive && weak[2 * i + 1].IsAlive, $"a weak reference to frozen object {i} was cleared");
                Check.That(table.TryGetValue(weak[2 * i].Target!, out var value) && value[0] == i, $"what a table holds for frozen object {i} is gone or changed");
                Check.That(pins[i].Target == weak[2 * i].Target, "a handle to a frozen object changed");
            }
        }
        foreach (var pin in pins)
        {
            pin.Free();
        }
    }

    private sealed class Wrap<T>
    {
        public static readonly object Mark = new();
        public T? Value;
    }

    /// <summary>
    /// NativeAOT makes Type objects when they are first needed, in segments of its own, which it registers with the collector
    /// and lets grow (RegisterFrozenSegment, UpdateFrozenSegment).
    /// </summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The type argument is a reference type, for which there is shared code.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "No annotations on the type parameter.")]
    private static void Types(Run run)
    {
        var types = new List<Type>();
        var values = new ConditionalWeakTable<Type, string>();
        var type = typeof(Wrap<string>);
        for (int i = 0; i < run.Scale(3000); i++)
        {
            if (i % 60 == 0)
            {
                type = i % 120 == 0 ? typeof(Wrap<string>) : typeof(Wrap<object>);
                for (int j = 0; j < i / 120; j++) type = type.MakeArrayType();
            }
            type = typeof(Wrap<>).MakeGenericType(type);
            types.Add(type);
            values.AddOrUpdate(type, type.ToString());
            if (i % 500 == 0)
            {
                Heap.Some(run.Rng);
            }
        }
        for (int round = 0; round < 3; round++)
        {
            Heap.Full();
            Heap.Garbage(run.Rng, 2000);
            foreach (var t in types)
            {
                Check.That(values.TryGetValue(t, out string? name) && name == t.ToString(), "a type or what a table holds for it changed");
            }
        }
    }

    /// <summary>
    /// With a JIT, types can be collected, too: an object keeps its type alive, and the collector has to ask the runtime for
    /// what stands for the type (GetLoaderAllocatorObjectForGC). NativeAOT has no such types.
    /// </summary>
    private static void CollectibleTypes(Run run)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            return;
        }
        var watched = new List<WeakReference>();
        var kept = new List<object>();
        for (int i = 0; i < run.Scale(60); i++)
        {
            object one = MakeOfNewType(i, watched);
            if (i % 3 == 0)
            {
                kept.Add(one);
            }
            if (i % 10 == 0)
            {
                Heap.Some(run.Rng);
            }
        }
        for (int round = 0; round < 3; round++)
        {
            Heap.Full();
            Heap.Garbage(run.Rng, 3000);
            for (int i = 0; i < kept.Count; i++)
            {
                // Its virtual method is code that would be gone with the type.
                Check.That(kept[i].ToString() == "made " + 3 * i && kept[i].GetType().Name == "Made" + 3 * i, "an object of a type made at run time changed");
            }
        }
        Check.That(Heap.Reaches(() => watched.TrueForAll(w => !w.IsAlive || kept.Exists(k => ReferenceEquals(k.GetType(), w.Target)))), "types that nobody uses stay alive");
        GC.KeepAlive(kept);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Makes types.")]
    private static object MakeOfNewType(int number, List<WeakReference> watched)
    {
        var assembly = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new("made" + number), System.Reflection.Emit.AssemblyBuilderAccess.RunAndCollect);
        var builder = assembly.DefineDynamicModule("made").DefineType("Made" + number, System.Reflection.TypeAttributes.Public);
        builder.DefineField("Reference", typeof(object), System.Reflection.FieldAttributes.Public);
        var method = builder.DefineMethod(nameof(ToString), System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.Virtual, typeof(string), []);
        var code = method.GetILGenerator();
        code.Emit(System.Reflection.Emit.OpCodes.Ldstr, "made " + number);
        code.Emit(System.Reflection.Emit.OpCodes.Ret);
        var type = builder.CreateType();
        watched.Add(new WeakReference(type));
        return Activator.CreateInstance(type)!;
    }

    private static void Recursion(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(2); i > 0; i--)
            {
                int depth = rng.Between(5000, 40_000);
                Check.Equal((long)depth * (depth + 1) / 2, Sum(depth, rng, null), "the sum over all frames");
            }
        }, stackSize: 64 << 20);
    }

    private sealed class Frame(Frame? parent, int number)
    {
        public readonly Frame? Parent = parent;
        public readonly int[] Number = [number];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Sum(int depth, Rng rng, Frame? parent)
    {
        if (depth == 0)
        {
            Heap.Garbage(rng, 1000);
            GC.Collect();
            Heap.Garbage(rng, 1000);
            return 0;
        }
        object only = new int[] { depth }; // no one else knows it
        var frame = new Frame(depth % 100 == 0 ? null : parent, depth);
        if (rng.OneIn(10_000))
        {
            GC.Collect(0);
        }
        long below = Sum(depth - 1, rng, frame);
        if (parent != null && depth % 100 != 0 && frame.Parent!.Number[0] != depth + 1)
        {
            Check.Fail($"an object of frame {depth} changed");
        }
        return below + ((int[])only)[0];
    }

    /// <summary>
    /// More live references than registers, in loops without calls: the collector stops the thread anywhere, and has to know
    /// which register holds what.
    /// </summary>
    private static void Registers(Run run)
    {
        bool stop = false;
        var collector = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                GC.Collect(0);
                GC.Collect();
                Heap.Garbage(new Rng(1), 200);
            }
        });
        collector.Start();
        try
        {
            run.Parallel(run.Threads, (_, rng) =>
            {
                for (int i = run.Scale(3000); i > 0; i--)
                {
                    Check.Equal(16L * i + 120, Spin(i, rng.Between(100, 3000)), "the sum of 16 objects in local variables");
                }
            });
        }
        finally
        {
            Volatile.Write(ref stop, true);
            collector.Join();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Spin(int start, int turns)
    {
        int[] a = [start], b = [start + 1], c = [start + 2], d = [start + 3], e = [start + 4], f = [start + 5], g = [start + 6], h = [start + 7];
        int[] i = [start + 8], j = [start + 9], k = [start + 10], l = [start + 11], m = [start + 12], n = [start + 13], o = [start + 14], p = [start + 15];
        ref int inside = ref p[0];
        for (int turn = 0; turn < turns; turn++)
        {
            // Every object moves to another variable.
            var first = a;
            a = b; b = c; c = d; d = e; e = f; f = g; g = h; h = i; i = j; j = k; k = l; l = m; m = n; n = o; o = p; p = first;
            inside = ref p[0];
        }
        if (inside != p[0])
        {
            Check.Fail("a ref in a register changed");
        }
        return (long)a[0] + b[0] + c[0] + d[0] + e[0] + f[0] + g[0] + h[0] + i[0] + j[0] + k[0] + l[0] + m[0] + n[0] + o[0] + p[0];
    }

    private sealed class Trouble(int number) : Exception("trouble " + number)
    {
        public readonly int[] Number = [number];
    }

    /// <summary>Exceptions that pass many frames, in whose finally blocks objects are used and collections happen.</summary>
    private static void Exceptions(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(60); i > 0; i--)
            {
                int cleaned = 0, depth = rng.Between(1, 60);
                object outside = new int[] { i };
                try
                {
                    Throw(rng, depth, i, ref cleaned);
                    Check.Fail("no exception");
                }
                catch (Trouble e) when (e.Number[0] == i)
                {
                    GC.Collect();
                    Heap.Garbage(rng, 200);
                    Check.That(e.Message == "trouble " + i && e.StackTrace!.Contains(nameof(Throw)), "an exception changed");
                    Check.That(e.Data["inner"] is int[] data && data[0] == i, "the data of an exception changed");
                }
                Check.Equal(depth, cleaned, "the number of finally blocks that ran");
                Check.That(((int[])outside)[0] == i, "an object that lives across an exception changed");
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Throw(Rng rng, int depth, int number, ref int cleaned)
    {
        object mine = new int[] { depth };
        if (depth == 0)
        {
            Heap.Garbage(rng, 20);
            throw new Trouble(number) { Data = { ["inner"] = new int[] { number } } };
        }
        try
        {
            Throw(rng, depth - 1, number, ref cleaned);
        }
        catch (Trouble) when (depth % 7 == 0)
        {
            Heap.Garbage(rng, 50);
            if (rng.OneIn(5)) GC.Collect(0);
            throw;
        }
        catch (Trouble e) when (depth % 11 == 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e);
        }
        finally
        {
            if (rng.OneIn(10)) Heap.Some(rng);
            if (((int[])mine)[0] == depth) cleaned++;
        }
    }

    /// <summary>Filters run before the frames below are gone: both have live references, and the filter collects.</summary>
    private static void ExceptionFilters(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(40); i > 0; i--)
            {
                object outer = new int[] { i };
                bool caught = false;
                try
                {
                    Filtered(rng, i, 10);
                }
                catch (Trouble e) when (Filter(rng, e, i, (int[])outer))
                {
                    caught = true;
                }
                Check.That(caught && ((int[])outer)[0] == i, "an object that a filter used changed");
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Filter(Rng rng, Trouble e, int number, int[] outer)
    {
        Heap.Garbage(rng, 50);
        GC.Collect(rng.Next(3));
        Heap.Garbage(rng, 50);
        try
        {
            throw new Trouble(-number); // an exception while another is on its way
        }
        catch (Trouble inner) when (inner.Number[0] == -number)
        {
            GC.Collect(0);
        }
        return e.Number[0] == number && outer[0] == number;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Filtered(Rng rng, int number, int depth)
    {
        object mine = new int[] { depth };
        try
        {
            if (depth == 0)
            {
                throw new Trouble(number);
            }
            Filtered(rng, number, depth - 1);
        }
        catch (Trouble e) when (Filter(rng, e, number, [number]) && false)
        {
        }
        finally
        {
            Check.That(((int[])mine)[0] == depth, "an object of a frame below a filter changed");
        }
    }

    [LibraryImport("libc", EntryPoint = "qsort")]
    private static unsafe partial void NativeSort(void* items, nuint count, nuint size, delegate* unmanaged<int*, int*, int> compare);

    [ThreadStatic] private static Rng? t_rng;
    [ThreadStatic] private static int t_calls;

    [UnmanagedCallersOnly]
    private static unsafe int Compare(int* a, int* b)
    {
        object[] objects = [*a, *b];
        if (++t_calls % 100 == 0)
        {
            Heap.Garbage(t_rng!, 50);
            GC.Collect(t_calls % 300 == 0 ? 2 : 0);
        }
        return ((int)objects[0]).CompareTo((int)objects[1]);
    }

    /// <summary>Managed code that calls native code that calls managed code that collects.</summary>
    private static unsafe void Callbacks(Run run)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        run.Parallel(run.Threads, (_, rng) =>
        {
            t_rng = rng;
            for (int i = run.Scale(10); i > 0; i--)
            {
                var numbers = new int[500];
                for (int j = 0; j < numbers.Length; j++) numbers[j] = rng.Next(1 << 30);
                object above = new int[] { i };
                var expected = (int[])numbers.Clone();
                expected.AsSpan().Sort();
                fixed (int* pinned = numbers)
                {
                    NativeSort(pinned, (nuint)numbers.Length, sizeof(int), &Compare);
                }
                Check.That(numbers.AsSpan().SequenceEqual(expected) && ((int[])above)[0] == i, "an object in a frame above native code changed");
            }
        });
    }

    [InlineArray(300)]
    private struct ManyReferences
    {
        private object? _first;
    }

    /// <summary>Hundreds of references in one frame, some of them never assigned.</summary>
    private static void BigFrames(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(50); i > 0; i--)
            {
                BigFrame(rng, i, 3);
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BigFrame(Rng rng, int number, int depth)
    {
        ManyReferences many = default;
        for (int i = 0; i < 300; i += depth)
        {
            many[i] = new int[] { number + i };
        }
        if (depth > 1)
        {
            BigFrame(rng, number, depth - 1);
        }
        Heap.Garbage(rng, 100);
        Heap.Some(rng);
        for (int i = 0; i < 300; i++)
        {
            Check.That(i % depth == 0 ? many[i] is int[] array && array[0] == number + i : many[i] == null, "one of many references in a frame changed");
        }
    }

    private interface IEcho
    {
        object A(object only, string text);
        object B(string text, object only);
        object C(object only, int number, object other);
        object D(int a, int b, int c, object only);
        object E<T>(object only, T value);
    }

    private sealed class Echo<T> : IEcho
    {
        public object A(object only, string text) => only;
        public object B(string text, object only) => only;
        public object C(object only, int number, object other) => only;
        public object D(int a, int b, int c, object only) => only;
        public object E<TValue>(object only, TValue value) => only;
    }

    /// <summary>
    /// References that the runtime finds by guessing. When an interface method is called on a type for the first time at a call
    /// site, a helper looks for the method; the arguments are only in the registers that it has saved, and the runtime does not
    /// know which of them are references. It gives the collector each word that is between the lowest and the highest address
    /// that the collector has announced (StompWriteBarrier), as a pointer to somewhere in an object.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The type argument is a reference type, for which there is shared code.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "No annotations on the type parameter.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2062", Justification = "Echo is used below, so its constructor is there.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Echo is used below, so its constructor is there.")]
    private static void Guessed(Run run)
    {
        GC.KeepAlive(new Echo<string>().E("", 0));
        // Each thread nests its own types, so that none is known yet.
        Type[] seeds = [typeof(string), typeof(object), typeof(int[]), typeof(Frame), typeof(Trouble), typeof(Counter), typeof(Pair), typeof(Cell)];
        var receivers = new IEcho[run.Threads][];
        for (int i = 0; i < receivers.Length; i++)
        {
            var type = seeds[i % seeds.Length];
            for (int j = i / seeds.Length; j > 0; j--) type = type.MakeArrayType();
            receivers[i] = new IEcho[run.Scale(400)];
            for (int j = 0; j < receivers[i].Length; j++)
            {
                if (j % 50 == 0) type = seeds[i % seeds.Length].MakeArrayType(1 + (j / 50 + i / seeds.Length * 10) % 30);
                type = typeof(Echo<>).MakeGenericType(type);
                receivers[i][j] = (IEcho)Activator.CreateInstance(type)!;
            }
        }
        bool stop = false;
        var collectors = new Thread[2];
        for (int i = 0; i < collectors.Length; i++)
        {
            collectors[i] = new Thread(() =>
            {
                var own = new Rng(3);
                while (!Volatile.Read(ref stop))
                {
                    GC.Collect(0);
                    Heap.Garbage(own, 100); // takes the memory of what was freed too early
                }
            });
            collectors[i].Start();
        }
        try
        {
            run.Parallel(run.Threads, (index, rng) =>
            {
                for (int i = 0; i < receivers[index].Length; i++)
                {
                    var receiver = receivers[index][i];
                    Same(i, receiver.A(new int[] { i, ~i }, "text"));
                    Same(i, receiver.B("text", new int[] { i, ~i }));
                    Same(i, receiver.C(new int[] { i, ~i }, i, "text"));
                    Same(i, receiver.D(1, 2, 3, new int[] { i, ~i }));
                    Same(i, receiver.E(new int[] { i, ~i }, i));
                    Same(i, receiver.E(new int[] { i, ~i }, "text"));
                }
            });
        }
        finally
        {
            Volatile.Write(ref stop, true);
            foreach (var collector in collectors) collector.Join();
        }

        static void Same(int number, object result)
        {
            if (result is not int[] array || array.Length != 2 || array[0] != number || array[1] != ~number)
            {
                Check.Fail("an argument of the first call of an interface method changed on its way");
            }
        }
    }
}
