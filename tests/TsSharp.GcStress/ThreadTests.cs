using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace TsSharp.GcStress;

/// <summary>Many threads, in every state a collection can find them in.</summary>
internal static partial class ThreadTests
{
    public static readonly Test[] All =
    [
        new("thread.shared-graph", SharedGraph),
        new("thread.exchange", ExchangeTokens),
        new("thread.lock-free-stack", LockFreeStack),
        new("thread.start-and-end", StartAndEnd),
        new("thread.objects-of-the-ended", ObjectsOfTheEnded),
        new("thread.blocked-in-native-code", BlockedInNativeCode),
        new("thread.short-native-calls", ShortNativeCalls),
        new("thread.all-collect", AllCollect),
        new("thread.locks", Locks),
        new("thread.abandoned-locks", AbandonedLocks),
        new("thread.many-locks", ManyLocks),
        new("thread.locks-of-the-dead", LocksOfTheDead),
        new("thread.lock-time-limits", LockTimeLimits),
        new("thread.wait-on-new-objects", WaitOnNewObjects),
        new("thread.locks-of-resurrected", LocksOfResurrected),
        new("thread.locks-waited-for", LocksWaitedFor),
        new("thread.locks-need-no-memory", LocksNeedNoMemory, Alone: true),
        new("thread.hash-codes", HashCodes),
        new("thread.wait-and-pulse", WaitAndPulse),
        new("thread.tasks", Tasks),
        new("thread.concurrent-collections", ConcurrentCollections),
        new("thread.child-processes", ChildProcesses, Alone: true),
        new("thread.more-than-processors", MoreThanProcessors),
    ];

    private sealed class Version(int slot, int number, Version? previous)
    {
        public readonly int Slot = slot;
        public readonly int Number = number;
        public readonly long[] Data = [slot, number, (long)slot * number];
        public Version? Previous = previous;

        public bool Intact => Data[0] == Slot && Data[1] == Number && Data[2] == (long)Slot * Number;
    }

    /// <summary>All threads read and replace the same objects, without locks, while collections happen.</summary>
    private static void SharedGraph(Run run)
    {
        var slots = new Version[2000];
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i] = new Version(i, 0, null);
        }
        run.Parallel(run.Threads, (index, rng) =>
        {
            for (int i = run.Scale(150_000); i > 0; i--)
            {
                int slot = rng.Next(slots.Length);
                var current = Volatile.Read(ref slots[slot]);
                int length = 0;
                for (var at = current; at != null; at = at.Previous)
                {
                    if (!at.Intact || at.Slot != slot || at.Number > current.Number)
                    {
                        Check.Fail($"version {at.Number} of slot {slot} changed");
                    }
                    if (++length == 6)
                    {
                        at.Previous = null; // others may read it now
                    }
                }
                if (rng.OneIn(2))
                {
                    Interlocked.CompareExchange(ref slots[slot], new Version(slot, current.Number + 1, current), current);
                }
                if (rng.OneIn(5000))
                {
                    Heap.Some(rng);
                }
            }
        });
        for (int i = 0; i < slots.Length; i++)
        {
            Check.That(slots[i].Intact && slots[i].Slot == i, "a slot changed");
        }
    }

    /// <summary>Objects change places with atomic exchanges. At the end each must exist exactly once.</summary>
    private static void ExchangeTokens(Run run)
    {
        const int count = 3000;
        var places = new object?[count];
        for (int i = 0; i < count; i++)
        {
            places[i] = new int[] { i };
        }
        run.Parallel(run.Threads, (_, rng) =>
        {
            object? hand = null;
            for (int i = run.Scale(400_000); i > 0; i--)
            {
                hand = Interlocked.Exchange(ref places[rng.Next(count)], hand);
                if (hand is int[] token && (uint)token[0] >= count)
                {
                    Check.Fail($"a token has the value {token[0]}");
                }
                if (rng.OneIn(20_000))
                {
                    Heap.Some(rng);
                }
                else if (rng.OneIn(50))
                {
                    Heap.Garbage(rng, 5);
                }
            }
            for (int i = 0; hand != null; i = (i + 1) % count)
            {
                if (Interlocked.CompareExchange(ref places[i], hand, null) == null)
                {
                    hand = null;
                }
            }
        });
        var seen = new HashSet<int>();
        foreach (object? place in places)
        {
            Check.That(place != null && seen.Add(((int[])place)[0]), "a token is missing or there twice");
        }
    }

    private sealed class Cell(int value, Cell? next)
    {
        public readonly int Value = value;
        public readonly Cell? Next = next;
    }

    /// <summary>
    /// A stack that is only correct because a collector does not use the memory of an object again while someone still has a
    /// reference to it: otherwise a compare-exchange can succeed on another object at the same address.
    /// </summary>
    private static void LockFreeStack(Run run)
    {
        Cell? top = null;
        long pushed = 0, popped = 0;
        run.Parallel(run.Threads, (_, rng) =>
        {
            long mine = 0, taken = 0;
            for (int i = run.Scale(200_000); i > 0; i--)
            {
                if (rng.OneIn(2))
                {
                    int value = rng.Next(1000);
                    mine += value;
                    Cell? old;
                    do old = Volatile.Read(ref top);
                    while (Interlocked.CompareExchange(ref top, new Cell(value, old), old) != old);
                }
                else
                {
                    Cell? old;
                    do old = Volatile.Read(ref top);
                    while (old != null && Interlocked.CompareExchange(ref top, old.Next, old) != old);
                    taken += old?.Value ?? 0;
                }
                if (rng.OneIn(10_000))
                {
                    Heap.Some(rng);
                }
            }
            Interlocked.Add(ref pushed, mine);
            Interlocked.Add(ref popped, taken);
        });
        for (var cell = top; cell != null; cell = cell.Next)
        {
            popped += cell.Value;
        }
        Check.Equal(pushed, popped, "the sum of what was taken from a stack");
    }

    private sealed class Item(Item? next, int number)
    {
        public readonly Item? Next = next;
        public readonly int Number = number;
    }

    /// <summary>A thread makes a list and ends. The next collection, which may look only at new objects, must know that all of its objects are new.</summary>
    private static void ObjectsOfTheEnded(Run run)
    {
        const int Length = 20_000;
        var lists = new Item?[8];
        Heap.Full(); // lists is old
        for (int round = run.Scale(40); round > 0; round--)
        {
            int place = run.Rng.Next(lists.Length);
            var thread = new Thread(() =>
            {
                Item? last = null;
                for (int i = 0; i < Length; i++)
                {
                    last = new Item(last, i);
                }
                lists[place] = last;
            });
            thread.Start();
            thread.Join();
            GC.Collect(0);
            Heap.Garbage(run.Rng, 5000);
            foreach (var list in lists)
            {
                int left = list == null ? 0 : Length;
                for (var item = list; item != null; item = item.Next)
                {
                    Check.Equal(--left, item.Number, "an object in a list of a thread that has ended");
                }
                Check.Equal(0, left, "what is missing in a list of a thread that has ended");
            }
        }
    }

    /// <summary>Threads that allocate a little and end. What they made must survive them, and what they used must be freed.</summary>
    private static void StartAndEnd(Run run)
    {
        var results = new ConcurrentQueue<(int Number, object[] Objects)>();
        run.Parallel(run.Threads, (index, rng) =>
        {
            for (int i = run.Scale(150); i > 0; i--)
            {
                int number = index * 1_000_000 + i;
                ulong seed = rng.Next();
                var thread = new Thread(() =>
                {
                    var own = new Rng(seed);
                    var objects = new object[own.Between(1, 100)];
                    for (int j = 0; j < objects.Length; j++)
                    {
                        objects[j] = new int[] { number, j };
                        Heap.Garbage(own, 3);
                    }
                    results.Enqueue((number, objects));
                }, own_stack(rng));
                thread.Start();
                if (rng.OneIn(20))
                {
                    Heap.Some(rng); // while it starts, runs or ends
                }
                if (rng.OneIn(2))
                {
                    thread.Join();
                }
            }
        });
        Heap.Full();
        foreach (var (number, objects) in results)
        {
            for (int j = 0; j < objects.Length; j++)
            {
                Check.That(objects[j] is int[] array && array[0] == number && array[1] == j, "an object of a thread that has ended changed");
            }
        }

        static int own_stack(Rng rng) => rng.Next(3) switch { 0 => 0, 1 => 256 << 10, _ => 16 << 20 };
    }

    [LibraryImport("libc", EntryPoint = "usleep")]
    private static partial int Sleep(uint microseconds);

    [LibraryImport("libc", EntryPoint = "pipe")]
    private static unsafe partial int Pipe(int* ends);

    [LibraryImport("libc", EntryPoint = "read")]
    private static unsafe partial nint Read(int file, byte* data, nint count);

    [LibraryImport("libc", EntryPoint = "write")]
    private static unsafe partial nint Write(int file, byte* data, nint count);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int file);

    /// <summary>Threads that wait in a system call for the whole collection, with a buffer that must not move or go.</summary>
    private static unsafe void BlockedInNativeCode(Run run)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        int count = run.Threads;
        int* pipes = stackalloc int[2 * count];
        for (int round = run.Scale(5); round > 0; round--)
        {
            int waiting = 0;
            for (int i = 0; i < count; i++)
            {
                Check.Equal(0, Pipe(pipes + 2 * i), "the result of pipe");
            }
            nint ends = (nint)pipes;
            run.Parallel(count + 1, (index, rng) =>
            {
                int* files = (int*)ends;
                if (index == count)
                {
                    while (Volatile.Read(ref waiting) < count)
                    {
                        Thread.Yield();
                    }
                    for (int i = 0; i < 5; i++)
                    {
                        Heap.Garbage(rng, 5000);
                        Heap.Some(rng);
                        GC.Collect(); // must not wait for the others
                    }
                    byte* message = stackalloc byte[8];
                    for (int i = 0; i < count; i++)
                    {
                        new Span<byte>(message, 8).Fill((byte)(i + 1));
                        Check.Equal(8, Write(files[2 * i + 1], message, 8), "the number of bytes written");
                    }
                    return;
                }
                object kept = new int[] { index };
                var buffer = new byte[rng.Between(8, 200_000)];
                nint got;
                fixed (byte* data = buffer)
                {
                    Interlocked.Increment(ref waiting);
                    got = Read(files[2 * index], data, 8);
                }
                Check.That(got == 8 && buffer.AsSpan(0, 8).IndexOfAnyExcept((byte)(index + 1)) < 0 && ((int[])kept)[0] == index, "a buffer that native code wrote to changed or moved");
            });
            for (int i = 0; i < 2 * count; i++)
            {
                Close(pipes[i]);
            }
        }
    }

    /// <summary>Threads that go to native code and back all the time: they return in the middle of a collection.</summary>
    private static void ShortNativeCalls(Run run)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        run.Parallel(run.Threads, (index, rng) =>
        {
            object kept = new int[] { index };
            for (int i = run.Scale(3000); i > 0; i--)
            {
                object recent = new int[] { i };
                Sleep((uint)rng.Next(30));
                if (((int[])recent)[0] != i || ((int[])kept)[0] != index)
                {
                    Check.Fail("an object changed during a native call");
                }
                if (rng.OneIn(300))
                {
                    Heap.Some(rng);
                }
            }
        });
    }

    private static void AllCollect(Run run)
    {
        run.Parallel(run.Threads * 2, (index, rng) =>
        {
            var model = new GraphTests.Model(rng);
            for (int i = run.Scale(30); i > 0; i--)
            {
                model.Change(20);
                GC.Collect(rng.Next(3), rng.OneIn(3) ? GCCollectionMode.Optimized : GCCollectionMode.Forced, blocking: rng.OneIn(2));
                model.Verify();
                if (rng.OneIn(5))
                {
                    GC.WaitForPendingFinalizers();
                }
            }
        });
    }

    /// <summary>
    /// The header of an object holds its lock or its hash code, or the index of an entry that has both. Collections must not
    /// lose it.
    /// </summary>
    private static void Locks(Run run)
    {
        var locks = new object[50];
        var counts = new int[locks.Length];
        var hashes = new int[locks.Length];
        for (int i = 0; i < locks.Length; i++)
        {
            locks[i] = new object();
            hashes[i] = i % 2 == 0 ? RuntimeHelpers.GetHashCode(locks[i]) : 0;
        }
        int steps = run.Scale(30_000);
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int i = 0; i < steps; i++)
            {
                int at = i % locks.Length;
                lock (locks[at])
                {
                    int before = counts[at];
                    if (rng.OneIn(3000))
                    {
                        Heap.Some(rng);
                    }
                    if (rng.OneIn(100))
                    {
                        Thread.Yield();
                    }
                    lock (locks[at])
                    {
                        counts[at] = before + 1;
                    }
                }
                if (hashes[at] != 0 && RuntimeHelpers.GetHashCode(locks[at]) != hashes[at])
                {
                    Check.Fail("the hash code of an object changed");
                }
                var fresh = new object();
                Check.That(!Monitor.IsEntered(fresh), "a new object is locked");
            }
        });
        Check.Equal((long)steps * run.Threads, counts.Sum(c => (long)c), "how often locks were taken");
        foreach (object one in locks)
        {
            Check.That(Monitor.TryEnter(one), "a lock is still taken");
            Monitor.Exit(one);
        }
    }

    private static void HashCodes(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var objects = new object[run.Scale(30_000)];
            var hashes = new int[objects.Length];
            var set = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < objects.Length; i++)
            {
                objects[i] = i % 5 == 0 ? new int[i % 100] : new object();
                hashes[i] = RuntimeHelpers.GetHashCode(objects[i]);
                set.Add(objects[i], i);
                if (i % 7 == 0)
                {
                    lock (objects[i])
                    {
                        Heap.Garbage(rng, 1);
                    }
                }
            }
            for (int round = 0; round < 3; round++)
            {
                Heap.Some(rng);
                GC.Collect();
                Heap.Garbage(rng, 5000);
                for (int i = 0; i < objects.Length; i++)
                {
                    if (RuntimeHelpers.GetHashCode(objects[i]) != hashes[i] || !set.TryGetValue(objects[i], out int found) || found != i)
                    {
                        Check.Fail("the hash code of an object changed");
                    }
                }
            }
            Check.That(hashes.Distinct().Count() > objects.Length / 2, "many objects have the same hash code");
        });
    }

    /// <summary>
    /// Objects that die while they are locked. New objects at the same addresses must not be locked. This matters where locks
    /// are not in the object, but in a table by address.
    /// </summary>
    private static void AbandonedLocks(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int round = run.Scale(10); round > 0; round--)
            {
                LockAndForget(2000);
                GC.Collect();
                var fresh = new object[4000];
                for (int i = 0; i < fresh.Length; i++)
                {
                    fresh[i] = new object();
                    Check.That(!Monitor.IsEntered(fresh[i]), "a new object is locked");
                }
                // Another thread, for a lock can be taken twice by the same one.
                int taken = 0;
                var other = new Thread(() =>
                {
                    foreach (object one in fresh)
                    {
                        if (Monitor.TryEnter(one))
                        {
                            taken++;
                            Monitor.Exit(one);
                        }
                    }
                });
                other.Start();
                other.Join();
                Check.Equal(fresh.Length, taken, "how many new objects could be locked");
            }
        });
    }

    /// <summary>
    /// More and more objects that were locked once, while all threads lock and unlock. Where locks are in a table, it has to grow
    /// while others search it, and entries of objects that are gone are used again.
    /// </summary>
    private static void ManyLocks(Run run)
    {
        var shared = new object[64];
        var counts = new long[shared.Length];
        for (int i = 0; i < shared.Length; i++)
        {
            shared[i] = new object();
        }
        var dictionary = new ConcurrentDictionary<object, int>(ReferenceEqualityComparer.Instance);
        int perThread = run.Scale(40_000), rounds = 3, working = run.Threads;
        run.Parallel(run.Threads + 2, (index, rng) =>
        {
            if (index >= run.Threads)
            {
                // These never lock anything new, so they do not wait for whoever makes the table larger, but search it meanwhile.
                var known = new object[3000];
                for (int i = 0; i < known.Length; i++)
                {
                    lock (known[i] = new object()) { }
                }
                for (int i = 0; Volatile.Read(ref working) > 0; i++)
                {
                    lock (known[i % known.Length]) { }
                }
                return;
            }
            try
            {
                Work(rng);
            }
            finally
            {
                Interlocked.Decrement(ref working);
            }
        });

        void Work(Rng rng)
        {
            var held = new object[20];
            for (int round = 0; round < rounds; round++)
            {
                var keep = new object[perThread];
                for (int i = 0; i < perThread; i++)
                {
                    object one = keep[i] = new object();
                    lock (one)
                    {
                        int at = rng.Next(shared.Length);
                        lock (shared[at])
                        {
                            counts[at]++;
                        }
                        if (!Monitor.IsEntered(one))
                        {
                            Check.Fail("a lock was lost while the thread had it");
                        }
                    }
                    if (i % 100 == 0)
                    {
                        // Several at once, released in another order.
                        for (int j = 0; j < held.Length; j++) Monitor.Enter(held[j] = new object());
                        for (int j = 0; j < held.Length; j++) Monitor.Exit(held[(j * 7 + 3) % held.Length]);
                    }
                    if (i % 10 == 0)
                    {
                        dictionary[one] = i;
                    }
                }
                foreach (object one in keep)
                {
                    dictionary.TryRemove(one, out _);
                }
                Array.Clear(keep); // and the next objects come to the same addresses
                GC.Collect();
            }
        }
        Check.Equal((long)run.Threads * rounds * perThread, counts.Sum(), "how often shared locks were taken");
        Check.That(dictionary.IsEmpty, "something is left in a dictionary");
    }

    /// <summary>
    /// Few objects are alive, but new ones are always at addresses where others were locked before. A table of locks removes the
    /// entries of the dead again and again, while other threads find them.
    /// </summary>
    private static void LocksOfTheDead(Run run)
    {
        // Entries of the dead stay in the table for a while, and each collection has to look at them. On a busy machine that takes minutes, which is slow, but no
        // error. A thread that waits for ever never looks at the clock.
        var clock = Stopwatch.StartNew();
        run.Parallel(run.Threads, (index, rng) =>
        {
            for (int round = run.Scale(4000); round > 0 && clock.ElapsedMilliseconds < 10_000; round--)
            {
                for (int i = 0; i < 300; i++)
                {
                    object one = new();
                    lock (one)
                    {
                        if (!Monitor.IsEntered(one))
                        {
                            Check.Fail("a lock was lost while the thread had it");
                        }
                    }
                }
                if (index == 0)
                {
                    GC.Collect(round % 50 == 0 ? 2 : 0);
                }
            }
        });
    }

    /// <summary>TryEnter with and without a limit, on new objects that another thread has locked or not.</summary>
    private static void LockTimeLimits(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            for (int round = run.Scale(40); round > 0; round--)
            {
                object one = new(), free = new();
                bool isHeld = false, release = false;
                var holder = new Thread(() =>
                {
                    lock (one)
                    {
                        Volatile.Write(ref isHeld, true);
                        while (!Volatile.Read(ref release)) Thread.Yield();
                        Thread.Sleep(2);
                    }
                });
                holder.Start();
                while (!Volatile.Read(ref isHeld)) Thread.Yield();
                if (rng.OneIn(3))
                {
                    Heap.Some(rng);
                }
                Check.That(!Monitor.TryEnter(one) && !Monitor.TryEnter(one, 1) && !Monitor.IsEntered(one), "a lock was taken that another thread has");
                Check.That(Monitor.TryEnter(free, 1) && Monitor.TryEnter(free), "a free lock could not be taken twice");
                Monitor.Exit(free);
                Check.That(Monitor.IsEntered(free), "a lock that was taken twice is free after one exit");
                Monitor.Exit(free);
                Volatile.Write(ref release, true);
                Check.That(Monitor.TryEnter(one, 60_000), "a lock did not become free");
                Monitor.Exit(one);
                holder.Join();
                try
                {
                    Monitor.Exit(one);
                    Check.Fail("a lock that nobody has could be released");
                }
                catch (SynchronizationLockException)
                {
                }
            }
        });
    }

    private sealed class Gate(int number)
    {
        public readonly int Number = number;
        public bool IsOpen;
    }

    /// <summary>Two threads wait for each other, each time on another object, while the old ones are collected.</summary>
    private static void WaitOnNewObjects(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            int rounds = run.Scale(2000);
            var current = new Gate(0);
            void Turns(bool isFirst, Rng own)
            {
                for (int i = isFirst ? 0 : 1; i < rounds; i += 2)
                {
                    // Waits for gate i, then opens the next one.
                    Gate gate;
                    while ((gate = Volatile.Read(ref current)).Number < i) Thread.Yield();
                    lock (gate)
                    {
                        while (!gate.IsOpen && i > 0)
                        {
                            Check.That(Monitor.Wait(gate, 60_000), "a pulse was lost");
                        }
                    }
                    var next = new Gate(i + 1);
                    Volatile.Write(ref current, next);
                    if (own.OneIn(4)) Thread.Yield();
                    lock (next)
                    {
                        next.IsOpen = true;
                        Monitor.PulseAll(next);
                    }
                    if (own.OneIn(200)) Heap.Some(own);
                }
            }
            Exception? failure = null;
            ulong seed = rng.Next();
            var other = new Thread(() =>
            {
                try { Turns(false, new Rng(seed)); } catch (Exception e) { failure = e; }
            });
            other.Start();
            Turns(true, rng);
            other.Join();
            Check.That(failure == null, failure?.ToString() ?? "");
            object alone = new();
            lock (alone)
            {
                Check.That(!Monitor.Wait(alone, 1), "a wait ended without a pulse");
                Check.That(Monitor.IsEntered(alone), "a lock was not taken again after a wait");
            }
        });
    }

    private sealed class LockedAgain(List<LockedAgain> alive)
    {
        public readonly int[] Data = [1, 2, 3];
        public int Hash;
        public bool Problem;

        ~LockedAgain()
        {
            Problem = RuntimeHelpers.GetHashCode(this) != Hash || Monitor.IsEntered(this) || !Monitor.TryEnter(this);
            lock (alive) alive.Add(this);
            if (!Problem) Monitor.Exit(this);
        }
    }

    /// <summary>Objects that had a lock and a hash code, and that their finalizers bring back.</summary>
    private static void LocksOfResurrected(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            int count = run.Scale(500);
            var alive = new List<LockedAgain>();
            MakeLocked(alive, count);
            Check.That(Heap.Reaches(() => { lock (alive) return alive.Count == count; }), "not all finalizers ran");
            Heap.Garbage(rng, 5000);
            GC.Collect();
            var table = new ConditionalWeakTable<object, object>();
            foreach (var one in alive)
            {
                Check.That(!one.Problem, "the lock or the hash code of an object changed before its finalizer ran");
                lock (one)
                {
                    Check.That(Monitor.IsEntered(one) && RuntimeHelpers.GetHashCode(one) == one.Hash && one.Data[2] == 3, "an object that its finalizer had brought back changed");
                    table.Add(one, one);
                }
            }
            GC.Collect();
            foreach (var one in alive)
            {
                Check.That(table.TryGetValue(one, out object? value) && value == one, "a table lost an object that its finalizer had brought back");
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void MakeLocked(List<LockedAgain> alive, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var one = new LockedAgain(alive);
            one.Hash = RuntimeHelpers.GetHashCode(one);
            lock (one) one.Data[0]++;
        }
    }

    /// <summary>A lock for which a thread has waited has something from the system, with a finalizer. That must stay until the object is gone.</summary>
    private static void LocksWaitedFor(Run run)
    {
        var locks = new object[20];
        for (int i = 0; i < locks.Length; i++) locks[i] = new object();
        int rounds = Math.Max(3, run.Scale(5)), entered = 0, threads = Math.Max(run.Threads, 4);
        using var barrier = new Barrier(threads);
        run.Parallel(threads, (index, rng) =>
        {
            for (int round = 0; round < rounds; round++)
            {
                for (int i = 0; i < locks.Length; i++)
                {
                    barrier.SignalAndWait();
                    lock (locks[i])
                    {
                        entered++;
                        Thread.Sleep(1); // the others wait
                    }
                }
                Heap.Some(rng);
                barrier.SignalAndWait();
                if (index == 0)
                {
                    GC.Collect(round % 2 * 2);
                    GC.WaitForPendingFinalizers();
                }
            }
        });
        Check.Equal(threads * rounds * locks.Length, entered, "how often locks were taken");
    }

    /// <summary>Millions of objects that are locked once and die. What the runtime remembers about them has to go, too.</summary>
    private static void LocksNeedNoMemory(Run run)
    {
        long before = Environment.WorkingSet;
        run.Parallel(run.Threads, (_, rng) =>
        {
            var some = new object?[500];
            for (int i = run.Scale(2_500_000); i > 0; i--)
            {
                object one = i % 3 == 0 ? new object() : new byte[rng.Next(100)]; // so that addresses differ
                lock (one)
                {
                    some[i % some.Length] = one;
                }
            }
        });
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        long growth = Environment.WorkingSet - before;
        // Up to 250 MB can be free memory that a collector keeps.
        Check.That(growth < 400L << 20, $"locks of objects that are gone made the process {growth >> 20} MB larger");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LockAndForget(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Monitor.Enter(new object());
        }
    }

    private static void WaitAndPulse(Run run)
    {
        var queue = new Queue<int[]>();
        int total = run.Scale(3000);
        long received = 0;
        run.Parallel(run.Threads * 2, (index, rng) =>
        {
            for (int i = 0; i < total; i++)
            {
                if (index % 2 == 0)
                {
                    lock (queue)
                    {
                        queue.Enqueue([i]);
                        Monitor.Pulse(queue);
                    }
                    if (rng.OneIn(1000)) Heap.Some(rng);
                }
                else
                {
                    lock (queue)
                    {
                        while (queue.Count == 0)
                        {
                            Monitor.Wait(queue);
                        }
                        Interlocked.Add(ref received, queue.Dequeue()[0]);
                    }
                }
            }
        });
        Check.Equal((long)run.Threads * total * (total - 1) / 2, received, "the sum of what was received");
    }

    private static void Tasks(Run run)
    {
        ulong seed = run.Rng.Next();
        async Task<int> Work(int number, int depth)
        {
            var rng = new Rng(seed + (ulong)number);
            object mine = new int[] { number };
            string text = number.ToString();
            await Task.Yield();
            if (rng.OneIn(20))
            {
                Heap.Some(rng);
            }
            int below = depth == 0 ? 0 : (await Task.WhenAll(Work(number * 2, depth - 1), Work(number * 2 + 1, depth - 1))).Sum();
            if (rng.OneIn(10))
            {
                await Task.Delay(1);
            }
            Check.That(((int[])mine)[0] == number && text == number.ToString(), "a local variable of an async method changed");
            return below + 1;
        }
        async Task<long> Through(Channel<object[]> channel, int count)
        {
            var writer = Task.Run(async () =>
            {
                for (int i = 0; i < count; i++)
                {
                    await channel.Writer.WriteAsync([i, i.ToString()]);
                }
                channel.Writer.Complete();
            });
            long sum = 0;
            await foreach (var item in channel.Reader.ReadAllAsync())
            {
                Check.That(((int)item[0]).ToString() == (string)item[1], "an object that went through a channel changed");
                sum += (int)item[0];
                if (sum % 5000 == 0)
                {
                    GC.Collect(0);
                }
            }
            await writer;
            return sum;
        }
        for (int i = run.Scale(3); i > 0; i--)
        {
            var tree = Work(1, 9);
            int items = run.Scale(3000);
            var channel = Through(Channel.CreateBounded<object[]>(10), items);
            using var cancel = new CancellationTokenSource();
            var cancelled = Task.Delay(Timeout.Infinite, cancel.Token);
            Heap.Some(run.Rng);
            Check.Equal(1023, tree.GetAwaiter().GetResult(), "the number of tasks that ran");
            Check.Equal((long)items * (items - 1) / 2, channel.GetAwaiter().GetResult(), "the sum of what went through a channel");
            cancel.Cancel();
            Check.That(cancelled.IsCanceled || !cancelled.IsCompletedSuccessfully, "a cancelled task ended normally");
        }
    }

    private static void ConcurrentCollections(Run run)
    {
        var dictionary = new ConcurrentDictionary<string, int[]>();
        var bag = new ConcurrentBag<string>();
        run.Parallel(run.Threads, (index, rng) =>
        {
            for (int i = run.Scale(60_000); i > 0; i--)
            {
                int number = rng.Next(5000);
                string key = number.ToString();
                int[] value = dictionary.GetOrAdd(key, static (_, n) => [n], number);
                if (value[0] != number)
                {
                    Check.Fail($"the value of the key {key} is {value[0]}");
                }
                if (rng.OneIn(3))
                {
                    dictionary.TryRemove(key, out _);
                }
                if (rng.OneIn(2)) bag.Add(key);
                else if (bag.TryTake(out string? taken) && int.Parse(taken) >= 5000) Check.Fail("a string from a bag changed");
                if (rng.OneIn(10_000))
                {
                    Heap.Some(rng);
                }
            }
        });
    }

    /// <summary>fork and exec while other threads allocate and collect.</summary>
    private static void ChildProcesses(Run run)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        bool stop = false;
        run.Parallel(run.Threads, (index, rng) =>
        {
            if (index > 0)
            {
                while (!Volatile.Read(ref stop))
                {
                    Heap.Garbage(rng, 1000);
                    Heap.Some(rng);
                }
                return;
            }
            try
            {
                for (int i = run.Scale(20); i > 0; i--)
                {
                    using var process = Process.Start(new ProcessStartInfo("/bin/echo", [i.ToString()]) { RedirectStandardOutput = true })!;
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    Check.That(output.Trim() == i.ToString() && process.ExitCode == 0, $"a child process wrote '{output}'");
                }
            }
            finally
            {
                Volatile.Write(ref stop, true);
            }
        });
    }

    private static void MoreThanProcessors(Run run)
    {
        run.Parallel(Environment.ProcessorCount * 8, (index, rng) =>
        {
            var model = new GraphTests.Model(rng);
            for (int i = run.Scale(4); i > 0; i--)
            {
                model.Change(300);
                Heap.Garbage(rng, 1000);
                model.Verify();
            }
        });
    }

    /// <summary>
    /// The end of the process while threads allocate and collections run, which is no test within the program: the caller has
    /// to look at the exit code (7) and that there is one.
    /// </summary>
    public static int Exit(string mode, int threads, Rng rng)
    {
        for (int i = 0; i < threads; i++)
        {
            var own = new Rng(rng.Next());
            new Thread(() =>
            {
                while (true)
                {
                    Heap.Garbage(own, 100);
                    if (own.OneIn(20)) Heap.Some(own);
                }
            }) { IsBackground = true }.Start();
        }
        Thread.Sleep(rng.Between(50, 300));
        if (mode == "exit")
        {
            Environment.Exit(7);
        }
        return 7;
    }
}
