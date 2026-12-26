using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace TsSharp.GcStress;

/// <summary>GCHandle of every kind, weak references, and tables whose values live as long as their keys.</summary>
internal static class HandleTests
{
    public static readonly Test[] All =
    [
        new("handle.strong", Strong),
        new("handle.pinned", Pinned),
        new("handle.pinned-many", PinnedMany),
        new("handle.fixed", Fixed),
        new("handle.pinned-heap", PinnedHeap),
        new("handle.churn", Churn),
        new("handle.few-of-many", FewOfMany, Alone: true),
        new("handle.ref-counted", RefCounted, Alone: true),
        new("handle.ref-counted-dead", RefCountedDead, Alone: true),
        new("weak.short", WeakShort),
        new("weak.long", WeakLong),
        new("weak.generic", WeakGeneric),
        new("weak.churn", WeakChurn, Alone: true),
        new("weak.while-collecting", WeakWhileCollecting),
        new("dependent.table", Table),
        new("dependent.cycle", Cycle),
        new("dependent.chain", Chain),
        new("dependent.tables-in-circle", TablesInCircle),
        new("dependent.handle", Dependent),
        new("dependent.resurrected-key", ResurrectedKey),
        new("dependent.while-collecting", DependentWhileCollecting),
    ];

    private sealed class Payload(int number)
    {
        public readonly int Number = number;
        public readonly string Text = number.ToString();
        public object? Next;

        public bool Intact(int expected) => Number == expected && Text == expected.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Make<T>(Func<T> make) => make();

    private static void Strong(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var handles = new GCHandle[run.Scale(3000)];
            var typed = new GCHandle<Payload>[100];
            var watched = new WeakReference(null);
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i] = Make(() => GCHandle.Alloc(new Payload(i)));
            }
            for (int i = 0; i < typed.Length; i++)
            {
                typed[i] = Make(() => new GCHandle<Payload>(new Payload(~i)));
            }
            Make<object?>(() => { watched.Target = handles[0].Target; return null; });
            for (int round = 0; round < 3; round++)
            {
                Heap.Some(rng);
                GC.Collect();
                Heap.Garbage(rng, 1000);
                for (int i = 0; i < handles.Length; i++)
                {
                    var target = (Payload?)GCHandle.FromIntPtr(GCHandle.ToIntPtr(handles[i])).Target;
                    Check.That(target != null && target.Intact(i + round), $"the target of strong handle {i} changed");
                    handles[i].Target = new Payload(i + round + 1);
                }
                for (int i = 0; i < typed.Length; i++)
                {
                    Check.That(typed[i].Target.Intact(~i), $"the target of a GCHandle<T> changed");
                }
            }
            foreach (var handle in handles)
            {
                handle.Free();
            }
            foreach (var handle in typed)
            {
                handle.Dispose();
            }
            Check.That(Heap.Reaches(() => !watched.IsAlive), "an object is alive after its strong handle got another target");
        });
    }

    /// <summary>Pinned objects stay where they are and as they are, whatever is freed around them.</summary>
    private static unsafe void Pinned(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var pins = new List<(GCHandle Handle, nint Address, int Length, byte Value)>();
            var watched = new List<WeakReference>();
            for (int i = run.Scale(2000); i > 0; i--)
            {
                byte value = (byte)rng.Next();
                int length = rng.OneIn(40) ? rng.Next(200_000) : rng.Next(500);
                var handle = Make(() =>
                {
                    var array = new byte[length];
                    array.AsSpan().Fill(value);
                    if (rng.OneIn(20)) watched.Add(new WeakReference(array));
                    return GCHandle.Alloc(array, GCHandleType.Pinned);
                });
                pins.Add((handle, handle.AddrOfPinnedObject(), length, value));
                Heap.Garbage(rng, 20);
                if (rng.OneIn(100))
                {
                    Heap.Some(rng);
                }
                if (pins.Count > 200)
                {
                    int at = rng.Next(pins.Count);
                    var pin = pins[at];
                    pins.RemoveAt(at);
                    Verify(pin);
                    pin.Handle.Free();
                }
            }
            foreach (var pin in pins)
            {
                Verify(pin);
                pin.Handle.Free();
            }
            Check.That(Heap.Reaches(() => !watched.Exists(w => w.IsAlive)), "arrays stay alive after their pinned handles were freed");
        });

        static void Verify((GCHandle Handle, nint Address, int Length, byte Value) pin)
        {
            Check.That(pin.Handle.AddrOfPinnedObject() == pin.Address, "a pinned array moved");
            Check.That(!new ReadOnlySpan<byte>((void*)pin.Address, pin.Length).ContainsAnyExcept(pin.Value), "a pinned array changed, seen through its address");
            Check.That(((byte[])pin.Handle.Target!).Length == pin.Length, "the length of a pinned array changed");
        }
    }

    /// <summary>Every other object is pinned: nothing can move, and much is free in between.</summary>
    private static unsafe void PinnedMany(Run run)
    {
        int count = run.Scale(40_000);
        var handles = new GCHandle[count];
        var addresses = new nint[count];
        for (int i = 0; i < count; i++)
        {
            handles[i] = GCHandle.Alloc(new long[] { i, ~i }, GCHandleType.Pinned);
            addresses[i] = handles[i].AddrOfPinnedObject();
            Heap.Garbage(run.Rng, 1);
        }
        for (int round = 0; round < 4; round++)
        {
            Heap.Some(run.Rng);
            Heap.Garbage(run.Rng, 10_000);
            for (int i = 0; i < count; i++)
            {
                long* data = (long*)addresses[i];
                if (data[0] != i || data[1] != ~i || handles[i].AddrOfPinnedObject() != addresses[i])
                {
                    Check.Fail($"pinned array {i} moved or changed");
                }
            }
        }
        foreach (var handle in handles)
        {
            handle.Free();
        }
    }

    private static unsafe void Fixed(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(150); i > 0; i--)
            {
                int length = rng.Between(1, rng.OneIn(5) ? 100_000 : 100);
                string text = new('x', length);
                var array = new int[length];
                fixed (char* characters = text)
                fixed (int* numbers = &array[length / 2])
                fixed (byte* inner = new byte[length])
                {
                    inner[length - 1] = 9;
                    numbers[0] = i;
                    nint before = (nint)numbers;
                    Heap.Garbage(rng, 100);
                    if (rng.OneIn(2)) Heap.Some(rng); else GC.Collect();
                    Heap.Garbage(rng, 100);
                    Check.That((nint)Unsafe.AsPointer(ref array[length / 2]) == before, "an array moved inside of a fixed statement");
                    Check.That((nint)Unsafe.AsPointer(ref Unsafe.AsRef(in text.GetPinnableReference())) == (nint)characters, "a string moved inside of a fixed statement");
                    Check.That(array[length / 2] == i && inner[length - 1] == 9 && characters[length - 1] == 'x', "a pinned object changed");
                }
            }
        });
    }

    private static unsafe void PinnedHeap(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var arrays = new List<(long[] Array, nint Address)>();
            for (int i = run.Scale(600); i > 0; i--)
            {
                int length = rng.OneIn(20) ? rng.Next(100_000) : rng.Next(100);
                var array = GC.AllocateArray<long>(length, pinned: true);
                Check.That(!array.AsSpan().ContainsAnyExcept(0), "a new pinned array is not zeroed");
                array.AsSpan().Fill(length);
                arrays.Add((array, (nint)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(array))));
                if (rng.OneIn(3) && arrays.Count > 50)
                {
                    arrays.RemoveAt(rng.Next(arrays.Count));
                }
                Heap.Garbage(rng, 10);
                if (rng.OneIn(60))
                {
                    Heap.Some(rng);
                    foreach (var (a, address) in arrays)
                    {
                        Check.That((nint)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(a)) == address, "an array of the pinned heap moved");
                        Check.That(!new ReadOnlySpan<long>((void*)address, a.Length).ContainsAnyExcept(a.Length), "an array of the pinned heap changed");
                    }
                }
            }
        });
    }

    /// <summary>
    /// Very many handles, of which a few stay, scattered over the memory of all. A collector can give the rest back, but the few have to keep their
    /// targets, and new handles must not get their places.
    /// </summary>
    private static void FewOfMany(Run run)
    {
        int count = Math.Max(400_000, run.Scale(600_000));
        var handles = new GCHandle[count];
        var target = new object();
        long before = 0;
        for (int round = 0; round < 8; round++)
        {
            for (int i = 0; i < count; i++)
            {
                if (!handles[i].IsAllocated)
                {
                    handles[i] = i % 5000 == 0 ? GCHandle.Alloc(new Payload(i)) : GCHandle.Alloc(target, i % 3 == 0 ? GCHandleType.Weak : GCHandleType.Normal);
                }
            }
            GC.Collect();
            for (int i = 0; i < count; i++)
            {
                if (i % 5000 != 0)
                {
                    Check.That(handles[i].Target == target, "a handle has another target");
                    handles[i].Free();
                    handles[i] = default;
                }
            }
            GC.Collect(round % 3);
            GC.Collect();
            for (int i = 0; i < count; i += 5000)
            {
                Check.That(handles[i].Target is Payload payload && payload.Intact(i), "a handle that stayed has another target");
            }
            long now = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
            if (round == 1)
            {
                before = now;
            }
            else if (round > 1)
            {
                Check.That(now - before < 24L << 20, $"handles that were freed made the process {now - before >> 20} MB larger");
            }
        }
        foreach (GCHandle handle in handles)
        {
            if (handle.IsAllocated) handle.Free();
        }
        GC.KeepAlive(target);
    }

    private static void Churn(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var handles = new (GCHandle Handle, GCHandleType Type, int Number)[2000];
            var keep = new Payload?[2000]; // for the weak ones
            for (int i = run.Scale(60_000); i > 0; i--)
            {
                int slot = rng.Next(handles.Length);
                ref var entry = ref handles[slot];
                if (entry.Handle.IsAllocated)
                {
                    object? target = entry.Handle.Target;
                    int number = target is int[] array ? array[0] : ((Payload)target!).Number;
                    Check.Equal(entry.Number, number, $"the target of a handle of the type {entry.Type}");
                    entry.Handle.Free();
                    entry.Handle = default;
                    keep[slot] = null;
                }
                else
                {
                    entry.Type = (GCHandleType)rng.Next(4);
                    entry.Number = i;
                    object target = entry.Type == GCHandleType.Pinned ? new int[] { i } : new Payload(i);
                    keep[slot] = entry.Type <= GCHandleType.WeakTrackResurrection ? (Payload)target : null;
                    entry.Handle = GCHandle.Alloc(target, entry.Type);
                }
                if (rng.OneIn(5000))
                {
                    Heap.Some(rng);
                }
            }
            foreach (var entry in handles)
            {
                if (entry.Handle.IsAllocated)
                {
                    entry.Handle.Free();
                }
            }
        });
    }

    // COM interfaces work on every platform. The handle to their object is strong only while someone counts a reference.

    private sealed unsafe class Wrappers : ComWrappers
    {
        private static readonly ComInterfaceEntry* s_entries = CreateEntries();

        private static ComInterfaceEntry* CreateEntries()
        {
            GetIUnknownImpl(out nint query, out nint addRef, out nint release);
            nint* table = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Wrappers), 3 * sizeof(nint));
            (table[0], table[1], table[2]) = (query, addRef, release);
            var entries = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Wrappers), sizeof(ComInterfaceEntry));
            entries[0].IID = new Guid("7D39F8D3-3A0C-4B9B-9F5E-2F6E6A3B6B11");
            entries[0].Vtable = (nint)table;
            return entries;
        }

        protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
        {
            count = 1;
            return s_entries;
        }

        protected override object? CreateObject(nint externalComObject, CreateObjectFlags flags) => null;
        protected override void ReleaseObjects(IEnumerable objects) { }
    }

    private static void RefCounted(Run run)
    {
        var wrappers = new Wrappers();
        var watched = new WeakReference[run.Scale(300)];
        var pointers = new nint[watched.Length];
        Make<object?>(() =>
        {
            for (int i = 0; i < watched.Length; i++)
            {
                var payload = new Payload(i);
                watched[i] = new WeakReference(payload);
                pointers[i] = wrappers.GetOrCreateComInterfaceForObject(payload, CreateComInterfaceFlags.None);
            }
            return null;
        });
        for (int round = 0; round < 3; round++)
        {
            Heap.Full();
            Heap.Garbage(run.Rng, 2000);
            for (int i = 0; i < watched.Length; i++)
            {
                Check.That(watched[i].Target is Payload payload && payload.Intact(i), $"object {i} was freed while a COM reference is counted");
            }
        }
        foreach (nint pointer in pointers)
        {
            Marshal.Release(pointer);
        }
        Check.That(Heap.Reaches(() => !Array.Exists(watched, w => w.IsAlive)), "objects stay alive after their last COM reference is gone");
    }

    private sealed class Obstacle(ManualResetEventSlim go, ManualResetEventSlim waits)
    {
        ~Obstacle()
        {
            waits.Set();
            go.Wait(20_000);
        }
    }

    /// <summary>
    /// Objects without COM references die, while the finalizer thread is busy and cannot free their handles. The collector asks the runtime about
    /// each such handle at every collection, so it must have cleared those of the dead.
    /// </summary>
    private static void RefCountedDead(Run run)
    {
        using ManualResetEventSlim go = new(), waits = new();
        Make<object?>(() => { GC.KeepAlive(new Obstacle(go, waits)); return null; });
        for (int i = 0; i < 50 && !waits.IsSet; i++)
        {
            GC.Collect();
            waits.Wait(20);
        }
        Check.That(waits.IsSet, "a finalizer did not run");
        try
        {
            var wrappers = new Wrappers();
            for (int round = run.Scale(10); round > 0; round--)
            {
                Make<object?>(() =>
                {
                    for (int i = 0; i < 200; i++)
                    {
                        Marshal.Release(wrappers.GetOrCreateComInterfaceForObject(new Payload(i), CreateComInterfaceFlags.None));
                    }
                    return null;
                });
                GC.Collect();
                Heap.Garbage(run.Rng, 5000); // over the dead
                GC.Collect();
            }
        }
        finally
        {
            go.Set();
        }
        Heap.Full();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WatchPayloads(List<WeakReference> watched, List<object> keep, int count, bool trackResurrection)
    {
        for (int i = 0; i < count; i++)
        {
            var payload = new Payload(i);
            watched.Add(new WeakReference(payload, trackResurrection));
            if (i % 3 == 0)
            {
                keep.Add(payload);
            }
        }
    }

    private static void WeakShort(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            foreach (bool track in new[] { false, true })
            {
                var watched = new List<WeakReference>();
                var keep = new List<object>();
                WatchPayloads(watched, keep, run.Scale(3000), track);
                for (int round = 0; round < 3; round++)
                {
                    Check.That(Heap.Reaches(() => AllCleared(watched)), "weak references to unreachable objects are not cleared");
                    Heap.Garbage(rng, 3000);
                    for (int i = 0; i < watched.Count; i += 3)
                    {
                        Check.That(watched[i].Target is Payload payload && payload.Intact(i), $"weak reference {i} lost its object, which is alive, or the object changed");
                    }
                }
                // The other way round: a new target.
                watched[1].Target = keep[0];
                GC.Collect();
                Check.That(ReferenceEquals(watched[1].Target, keep[0]), "a weak reference lost its new target");
                GC.KeepAlive(keep);
            }
        });

        static bool AllCleared(List<WeakReference> watched)
        {
            for (int i = 0; i < watched.Count; i++)
            {
                if (i % 3 != 0 && watched[i].IsAlive)
                {
                    return false;
                }
            }
            return true;
        }
    }

    private sealed class Phoenix(List<Phoenix> nest, int number)
    {
        public readonly int Number = number;
        public readonly int[] Data = [number, ~number];

        ~Phoenix()
        {
            lock (nest)
            {
                nest.Add(this);
            }
        }
    }

    /// <summary>
    /// After an object became unreachable: a short weak reference is cleared before the finalizer runs. A long one keeps its
    /// object until the memory is freed, so it sees the object that its finalizer has brought back.
    /// </summary>
    private static void WeakLong(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            const int count = 50;
            var nest = new List<Phoenix>();
            var shorts = new WeakReference[count];
            var longs = new WeakReference[count];
            Make<object?>(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    var phoenix = new Phoenix(nest, i);
                    shorts[i] = new WeakReference(phoenix, trackResurrection: false);
                    longs[i] = new WeakReference(phoenix, trackResurrection: true);
                }
                return null;
            });
            Check.That(Heap.Reaches(() => { lock (nest) return nest.Count == count; }), "not all finalizers ran");
            Heap.Garbage(rng, 3000);
            Heap.Full();
            for (int i = 0; i < count; i++)
            {
                Check.That(!shorts[i].IsAlive, "a short weak reference still has its object after the finalizer");
                Check.That(longs[i].Target is Phoenix phoenix && phoenix.Number == i && phoenix.Data[1] == ~i, "a long weak reference lost an object that its finalizer had brought back");
            }
            lock (nest)
            {
                nest.Clear();
                nest.Capacity = 0;
            }
            Check.That(Heap.Reaches(() => !Array.Exists(longs, w => w.IsAlive)), "a long weak reference still has an object that was freed");
        });
    }

    private static void WeakGeneric(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var weak = new WeakReference<Payload>[1000];
            var handles = new WeakGCHandle<Payload>[1000];
            var keep = new Payload?[1000];
            for (int round = run.Scale(4); round > 0; round--)
            {
                Make<object?>(() =>
                {
                    for (int i = 0; i < weak.Length; i++)
                    {
                        var payload = new Payload(i);
                        (weak[i] ??= new(payload)).SetTarget(payload);
                        if (handles[i].IsAllocated) handles[i].SetTarget(payload); else handles[i] = new(payload);
                        keep[i] = rng.OneIn(2) ? payload : null;
                    }
                    return null;
                });
                Heap.Some(rng);
                for (int i = 0; i < weak.Length; i++)
                {
                    if (weak[i].TryGetTarget(out var target))
                    {
                        Check.That(target.Intact(i), "the target of a WeakReference<T> changed");
                    }
                    else
                    {
                        Check.That(keep[i] == null, "a WeakReference<T> lost an object that is alive");
                    }
                    if (handles[i].TryGetTarget(out target))
                    {
                        Check.That(target.Intact(i), "the target of a WeakGCHandle<T> changed");
                    }
                    else
                    {
                        Check.That(keep[i] == null, "a WeakGCHandle<T> lost an object that is alive");
                    }
                }
            }
            foreach (var handle in handles)
            {
                handle.Dispose();
            }
        });
    }

    /// <summary>
    /// Weak references that die themselves. Their handles are freed by a short cut: the collector asks the runtime
    /// (EagerFinalized) instead of running a finalizer.
    /// </summary>
    private static void WeakChurn(Run run)
    {
        long before = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
        run.Parallel(run.Threads, (_, rng) =>
        {
            var keep = new WeakReference[100];
            var target = new object();
            for (int i = run.Scale(400_000); i > 0; i--)
            {
                keep[i % keep.Length] = new WeakReference(rng.OneIn(2) ? target : new object());
            }
            Check.That(Array.Exists(keep, w => w.Target == target), "all weak references to a live object were cleared");
            GC.KeepAlive(target);
        });
        Heap.Full();
        long growth = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 - before;
        Check.That(growth < 700L << 20, $"short-lived weak references made the process {growth >> 20} MB larger");

        // Handles that are never freed would be 8 bytes each, or more. What a collector keeps for later does not get larger each time.
        int million = 1;
        foreach (int millions in run.Scale(100) >= 200 ? (int[])[1, 5, 10, 20, 20] : [1, 5, 10])
        {
            for (int i = 0; i < millions * 1_000_000; i++)
            {
                Heap.Opaque(new WeakReference(run));
            }
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            growth = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 - before;
            before += growth;
            million = millions;
            if (run.Scale(100) >= 200)
            {
                Run.Note($"{millions} million weak references: {growth / 1024.0 / 1024:F1} MB");
            }
        }
        Check.That(growth < million * 5_000_000L, $"{million} million short-lived weak references made the process {growth >> 20} MB larger, after a collection");
    }

    /// <summary>What a weak reference returns is alive and whole, even if a collection is about to clear it.</summary>
    private static void WeakWhileCollecting(Run run)
    {
        var weak = new WeakReference<Payload>[500];
        for (int i = 0; i < weak.Length; i++)
        {
            weak[i] = new(new Payload(i));
        }
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = run.Scale(150_000); i > 0; i--)
            {
                int slot = rng.Next(weak.Length);
                if (weak[slot].TryGetTarget(out var payload))
                {
                    if (!payload.Intact(slot))
                    {
                        Check.Fail("a weak reference returned a broken object");
                    }
                }
                else
                {
                    weak[slot].SetTarget(new Payload(slot));
                }
                if (rng.OneIn(3000))
                {
                    Heap.Some(rng);
                }
            }
        });
    }

    private static void Table(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var table = new ConditionalWeakTable<object, Payload>();
            var keys = new List<object>();
            var watched = new List<WeakReference>();
            Make<object?>(() =>
            {
                for (int i = 0; i < run.Scale(3000); i++)
                {
                    var key = new object();
                    var value = new Payload(i);
                    table.Add(key, value);
                    if (i % 2 == 0)
                    {
                        keys.Add(key);
                    }
                    else
                    {
                        watched.Add(new WeakReference(value));
                    }
                }
                return null;
            });
            for (int round = 0; round < 3; round++)
            {
                Heap.Garbage(rng, 3000);
                Heap.Some(rng);
                GC.Collect();
                for (int i = 0; i < keys.Count; i++)
                {
                    Check.That(table.TryGetValue(keys[i], out var value) && value.Intact(i * 2), $"the value of key {i}, which is alive, is gone or changed");
                }
            }
            Check.That(Heap.Reaches(() => !watched.Exists(w => w.IsAlive)), "a table keeps values whose keys are gone");
            Check.That(Heap.Reaches(() => Count(table) == keys.Count), "a table still lists keys that are gone");
            GC.KeepAlive(table);
        });

        static int Count(ConditionalWeakTable<object, Payload> table)
        {
            int count = 0;
            foreach (var _ in table)
            {
                count++;
            }
            return count;
        }
    }

    /// <summary>Values that refer to their own keys, and keys and values that refer to each other across entries.</summary>
    private static void Cycle(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var table = new ConditionalWeakTable<object, object>();
            var watched = new List<WeakReference>();
            object kept = Make(() =>
            {
                for (int i = 0; i < 500; i++)
                {
                    Payload a = new(i), b = new(i);
                    table.Add(a, b);
                    table.Add(b, a);
                    b.Next = a;
                    watched.Add(new WeakReference(a));
                    watched.Add(new WeakReference(b, trackResurrection: true));
                }
                Payload key = new(1), value = new(2);
                value.Next = key;
                table.Add(key, value);
                return key;
            });
            Check.That(Heap.Reaches(() => !watched.Exists(w => w.IsAlive)), "a table keeps keys that only its own values refer to");
            Check.That(table.TryGetValue(kept, out object? found) && ((Payload)found).Next == kept, "a live entry is gone");
        });
    }

    /// <summary>
    /// The value of each key is the next key. Only the first is reachable by itself, so a collector has to look at the table
    /// again and again until nothing new turns up.
    /// </summary>
    private static void Chain(Run run)
    {
        var rng = run.Rng;
        foreach (int order in new[] { 0, 1, 2 }) // front to back, back to front, mixed
        {
            int count = run.Scale(1200);
            var table = new ConditionalWeakTable<Payload, Payload>();
            var watched = new List<WeakReference>();
            var first = Make(() =>
            {
                var links = new Payload[count];
                var positions = new int[count - 1];
                for (int i = 0; i < count; i++)
                {
                    links[i] = new Payload(i);
                    watched.Add(new WeakReference(links[i]));
                }
                for (int i = 0; i < positions.Length; i++)
                {
                    positions[i] = order == 1 ? positions.Length - 1 - i : i;
                }
                if (order == 2)
                {
                    for (int i = positions.Length - 1; i > 0; i--)
                    {
                        int j = rng.Next(i + 1);
                        (positions[i], positions[j]) = (positions[j], positions[i]);
                    }
                }
                foreach (int position in positions)
                {
                    table.Add(links[position], links[position + 1]);
                }
                return links[0];
            });
            for (int round = 0; round < 2; round++)
            {
                GC.Collect();
                Heap.Garbage(rng, 3000);
                var at = first;
                for (int i = 0; i < count; i++)
                {
                    Check.That(at.Intact(i), $"link {i} of a chain through a table changed");
                    Check.That(table.TryGetValue(at, out var next) == i < count - 1, $"link {i} of {count} of a chain through a table is gone");
                    at = next!;
                }
            }
            GC.KeepAlive(first);
            first = null;
            Check.That(Heap.Reaches(() => !watched.Exists(w => w.IsAlive)), "a chain through a table stays alive without its first link");
        }
    }

    /// <summary>Tables that are only reachable as values of other tables, in a circle.</summary>
    private static void TablesInCircle(Run run)
    {
        var watched = new List<WeakReference>();
        // Not as the result of Make: on Windows two references are returned in memory, which stays a root until this method ends.
        object? start = null, startKey = null;
        Make<object?>(() =>
        {
            var tables = new ConditionalWeakTable<object, object>[50];
            var keys = new object[50];
            for (int i = 0; i < tables.Length; i++)
            {
                tables[i] = new();
                keys[i] = new Payload(i);
                watched.Add(new WeakReference(tables[i]));
                watched.Add(new WeakReference(keys[i]));
            }
            for (int i = 0; i < tables.Length; i++)
            {
                // Table i has key i, whose value is the next table with its key.
                int next = (i + 1) % tables.Length;
                tables[i].Add(keys[i], new object[] { tables[next], keys[next] });
            }
            (start, startKey) = (tables[0], keys[0]);
            return null;
        });
        for (int round = 0; round < 3; round++)
        {
            GC.Collect();
            Heap.Garbage(run.Rng, 3000);
            Make<object?>(() =>
            {
                object table = start!, key = startKey!;
                for (int i = 0; i < 100; i++)
                {
                    Check.That(((Payload)key).Intact(i % 50), "a key in a circle of tables changed");
                    Check.That(((ConditionalWeakTable<object, object>)table).TryGetValue(key, out object? value), "an entry in a circle of tables is gone");
                    (table, key) = (((object[])value!)[0], ((object[])value)[1]);
                }
                return null;
            });
        }
        (start, startKey) = (null, null);
        Check.That(Heap.Reaches(() => !watched.Exists(w => w.IsAlive)), "a circle of tables stays alive");
    }

    private static void Dependent(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var handles = new DependentHandle[500];
            var keep = new Payload?[handles.Length];
            for (int i = 0; i < handles.Length; i++)
            {
                keep[i] = new Payload(i);
                handles[i] = new DependentHandle(keep[i], new Payload(i));
            }
            for (int round = run.Scale(4); round > 0; round--)
            {
                Heap.Some(rng);
                Heap.Garbage(rng, 1000);
                for (int i = 0; i < handles.Length; i++)
                {
                    if (keep[i] is not { } target)
                    {
                        continue;
                    }
                    var (first, second) = handles[i].TargetAndDependent;
                    Check.That(first == target && second is Payload dependent && dependent.Intact(i), "what a dependent handle holds changed");
                    if (rng.OneIn(3))
                    {
                        handles[i].Dependent = new Payload(i);
                    }
                    else if (rng.OneIn(6))
                    {
                        keep[i] = null;
                    }
                }
            }
            Check.That(Heap.Reaches(() =>
            {
                for (int i = 0; i < handles.Length; i++)
                {
                    if (keep[i] == null && (handles[i].Target != null || handles[i].Dependent != null))
                    {
                        return false;
                    }
                }
                return true;
            }), "a dependent handle keeps something after its target is gone");
            foreach (var handle in handles)
            {
                handle.Dispose();
            }
            GC.KeepAlive(keep);
        });
    }

    /// <summary>A key that only its finalizer still sees has its value until then, and longer when it is brought back.</summary>
    private static void ResurrectedKey(Run run)
    {
        const int count = 100;
        var table = new ConditionalWeakTable<Phoenix, Payload>();
        var nest = new List<Phoenix>();
        Make<object?>(() =>
        {
            for (int i = 0; i < count; i++)
            {
                table.Add(new Phoenix(nest, i), new Payload(i));
            }
            return null;
        });
        Check.That(Heap.Reaches(() => { lock (nest) return nest.Count == count; }), "not all finalizers ran");
        Heap.Garbage(run.Rng, 5000);
        Heap.Full();
        foreach (var phoenix in nest)
        {
            Check.That(table.TryGetValue(phoenix, out var value) && value.Intact(phoenix.Number), "the value of a key that its finalizer had brought back is gone or changed");
        }
    }

    private static void DependentWhileCollecting(Run run)
    {
        var table = new ConditionalWeakTable<object, Payload>();
        run.Parallel(run.Threads, (_, rng) =>
        {
            var keys = new object?[300];
            var numbers = new int[keys.Length];
            for (int i = run.Scale(40_000); i > 0; i--)
            {
                int slot = rng.Next(keys.Length);
                if (keys[slot] is not { } key)
                {
                    keys[slot] = key = new object();
                    numbers[slot] = i;
                    table.Add(key, new Payload(i));
                }
                else
                {
                    if (!table.TryGetValue(key, out var value) || !value.Intact(numbers[slot]))
                    {
                        Check.Fail("the value of a key that is alive is gone or changed");
                    }
                    if (rng.OneIn(4))
                    {
                        keys[slot] = null;
                    }
                    else if (rng.OneIn(10))
                    {
                        table.Remove(key);
                        keys[slot] = null;
                    }
                }
                if (rng.OneIn(4000))
                {
                    Heap.Some(rng);
                }
            }
        });
    }
}
