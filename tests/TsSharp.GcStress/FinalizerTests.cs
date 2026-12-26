using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ConstrainedExecution;
using System.Threading;

namespace TsSharp.GcStress;

/// <summary>Finalizers: which objects get one, when, how often, and what they see.</summary>
internal static class FinalizerTests
{
    public static readonly Test[] All =
    [
        new("finalizer.once", Once),
        new("finalizer.not-while-reachable", NotWhileReachable),
        new("finalizer.contents", Contents),
        new("finalizer.resurrection", Resurrection),
        new("finalizer.suppress", Suppress),
        new("finalizer.suppress-many", SuppressMany, Alone: true), // it has a time limit, and others collect without pause
        new("finalizer.register-twice", RegisterTwice),
        new("finalizer.critical-last", CriticalLast, Alone: true),
        new("finalizer.large", Large),
        new("finalizer.exception-in-constructor", ExceptionInConstructor),
        new("finalizer.allocates", Allocates),
        new("finalizer.many", Many),
        new("finalizer.waits", Waits, Alone: true),
        new("finalizer.order-of-weak-references", OrderOfWeakReferences),
    ];

    /// <summary>What finalizers did. It outlives the objects.</summary>
    private sealed class Log
    {
        public int Finalized;
        public string? Problem;
        public readonly int[] Counts = new int[100_000];
        public readonly List<string> Order = [];
    }

    private class Plain(Log log, int number)
    {
        public readonly int Number = number;
        public object? Extra;

        ~Plain()
        {
            Interlocked.Increment(ref log.Counts[Number]);
            Interlocked.Increment(ref log.Finalized);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Make(Action make) => make();

    private static void CheckCounts(Log log, int count, Func<int, int> expected)
    {
        for (int i = 0; i < count; i++)
        {
            Check.Equal(expected(i), log.Counts[i], $"how often the finalizer of object {i} ran");
        }
    }

    private static void Once(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var log = new Log();
            int count = run.Scale(5000);
            Make(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    GC.KeepAlive(new Plain(log, i));
                }
            });
            Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) >= count), $"only {log.Finalized} of {count} finalizers ran");
            Heap.Garbage(rng, 1000);
            Heap.Full();
            CheckCounts(log, count, _ => 1);
        });
    }

    private static void NotWhileReachable(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var log = new Log();
            int count = run.Scale(3000);
            // Held in different ways, so that each is the only one.
            var array = new Plain?[count];
            var table = new ConditionalWeakTable<object, Plain>();
            var keys = new object?[count];
            var handles = new System.Runtime.InteropServices.GCHandle[count];
            Make(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    var plain = new Plain(log, i);
                    switch (i % 4)
                    {
                        case 0: array[i] = plain; break;
                        case 1: table.Add(keys[i] = new object(), plain); break;
                        case 2: handles[i] = System.Runtime.InteropServices.GCHandle.Alloc(plain); break;
                        default: break; // not held
                    }
                }
            });
            Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) >= count / 4), "finalizers of unreachable objects do not run");
            for (int i = 0; i < 3; i++)
            {
                Heap.Some(rng);
                Heap.Full();
            }
            CheckCounts(log, count, i => i % 4 == 3 ? 1 : 0);
            GC.KeepAlive(array);
            GC.KeepAlive(table);
            GC.KeepAlive(keys);
            foreach (var handle in handles)
            {
                if (handle.IsAllocated) handle.Free();
            }
            (array, table, keys) = (null!, null!, null!);
            Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) >= count), $"only {log.Finalized} of {count} finalizers ran after the objects were released");
            CheckCounts(log, count, _ => 1);
        });
    }

    private sealed class WithContents
    {
        private readonly Log _log;
        private readonly GraphTests.Node[] _nodes = new GraphTests.Node[8];
        private readonly WithContents? _next;
        private readonly string _text;
        private readonly int _number;

        public WithContents(Log log, Rng rng, int number, WithContents? next)
        {
            (_log, _number, _next, _text) = (log, number, next, number.ToString());
            for (int i = 0; i < _nodes.Length; i++)
            {
                _nodes[i] = GraphTests.Create(number + i, rng);
            }
        }

        private bool Intact()
        {
            for (int i = 0; i < _nodes.Length; i++)
            {
                if (_nodes[i].Id != _number + i || !_nodes[i].Intact()) return false;
            }
            return _text == _number.ToString();
        }

        ~WithContents()
        {
            // The next object is finalizable, too, and perhaps already finalized, but not freed.
            if (!Intact() || _next is { } next && !next.Intact())
            {
                _log.Problem ??= $"object {_number} or what it refers to changed before its finalizer ran";
            }
            Interlocked.Increment(ref _log.Finalized);
        }
    }

    private static void Contents(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var log = new Log();
            int count = run.Scale(500);
            Make(() =>
            {
                WithContents? last = null;
                for (int i = 0; i < count; i++)
                {
                    last = new WithContents(log, rng, i, i % 10 == 0 ? null : last);
                }
            });
            for (int i = 0; i < 5; i++)
            {
                GC.Collect(rng.Next(3), GCCollectionMode.Forced, blocking: true);
                Heap.Garbage(rng, 5000); // reuses what was freed too early
            }
            Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) == count), $"{log.Finalized} finalizers ran instead of {count}");
            Check.That(log.Problem == null, log.Problem!);
        });
    }

    private sealed class Returning(List<Returning> alive, int number)
    {
        public readonly GraphTests.Node Node = GraphTests.Create(number, new Rng((ulong)number));
        public readonly int Number = number;
        public int Lives;

        ~Returning()
        {
            Lives++;
            if (Lives < 4)
            {
                lock (alive) alive.Add(this);
            }
        }
    }

    private static void Resurrection(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            int count = run.Scale(200);
            var alive = new List<Returning>();
            Make(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    GC.KeepAlive(new Returning(alive, i));
                }
            });
            for (int life = 1; life < 4; life++)
            {
                Check.That(Heap.Reaches(() => { lock (alive) return alive.Count == count; }), $"{alive.Count} of {count} objects came back from life {life}");
                Heap.Garbage(rng, 5000);
                Heap.Full();
                lock (alive)
                {
                    Check.Equal(count, alive.Count, "the number of objects that came back"); // no second call without registration
                    foreach (var one in alive)
                    {
                        Check.That(one.Lives == life && one.Node.Id == one.Number && one.Node.Intact(), "an object that came back changed");
                        GC.ReRegisterForFinalize(one);
                    }
                    alive.Clear();
                    alive.Capacity = 0;
                }
            }
        });
    }

    private static void Suppress(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var log = new Log();
            int count = run.Scale(4000);
            Make(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    var plain = new Plain(log, i);
                    if (i % 2 == 0)
                    {
                        GC.SuppressFinalize(plain);
                        GC.SuppressFinalize(plain);
                    }
                    if (i % 4 == 0)
                    {
                        GC.ReRegisterForFinalize(plain);
                    }
                }
            });
            Heap.Some(rng);
            Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) >= count * 3 / 4), $"only {log.Finalized} finalizers ran");
            Heap.Full();
            CheckCounts(log, count, i => i % 4 == 2 ? 0 : 1);
        });
    }

    /// <summary>Dispose for each of very many objects, oldest first. The time must not grow with the square of their number.</summary>
    private static void SuppressMany(Run run)
    {
        var log = new Log();
        var objects = new Plain[300_000];
        for (int i = 0; i < objects.Length; i++)
        {
            objects[i] = new Plain(log, i % 100_000);
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var plain in objects)
        {
            GC.SuppressFinalize(plain);
            Check.That(clock.Elapsed.TotalSeconds < 10, "GC.SuppressFinalize takes more than 10 s for 300,000 objects");
        }
        objects = null;
        Heap.Full();
        Check.Equal(0, log.Finalized, "how many suppressed finalizers ran");
    }

    private static void RegisterTwice(Run run)
    {
        var log = new Log();
        int count = run.Scale(500);
        Make(() =>
        {
            for (int i = 0; i < count; i++)
            {
                var plain = new Plain(log, i);
                GC.ReRegisterForFinalize(plain); // now registered twice
                GC.ReRegisterForFinalize(new object()); // no finalizer: nothing happens
            }
        });
        Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) >= 2 * count), $"{log.Finalized} finalizers ran, of {count} objects that were registered twice");
        Heap.Full();
        CheckCounts(log, count, _ => 2);
    }

    private sealed class Critical(Log log) : CriticalFinalizerObject
    {
        ~Critical()
        {
            lock (log.Order) log.Order.Add("critical");
        }
    }

    private sealed class Ordinary(Log log, Critical critical)
    {
        public readonly Critical Resource = critical;

        ~Ordinary()
        {
            lock (log.Order) log.Order.Add("ordinary");
        }
    }

    /// <summary>
    /// "All ordinary finalizers of objects that became unreachable at the same time run first": FileStream relies on it to
    /// flush before the SafeFileHandle closes.
    /// </summary>
    private static void CriticalLast(Run run)
    {
        for (int round = run.Scale(3); round > 0; round--)
        {
            var log = new Log();
            const int count = 300;
            var held = new List<object>();
            Make(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    var critical = new Critical(log);
                    held.Add(critical);
                    held.Add(new Ordinary(log, critical));
                }
            });
            GC.Collect();
            GC.KeepAlive(held);
            held = null; // all at once
            Check.That(Heap.Reaches(() => { lock (log.Order) return log.Order.Count == 2 * count; }), "not all finalizers ran");
            int first = log.Order.IndexOf("critical");
            Check.That(first == count && log.Order.LastIndexOf("ordinary") == count - 1, $"the first critical finalizer ran after {first} of {count} ordinary ones");
        }
    }

    [InlineArray(25_000)]
    private struct ManyLongs
    {
        private long _first;
    }

    private sealed class Huge(Log log)
    {
        public ManyLongs Numbers;
        public object? Last;

        ~Huge()
        {
            if (Numbers[0] != 1 || Numbers[24_999] != 2 || (Last as int[])?[0] != 3)
            {
                log.Problem = "a large object changed before its finalizer ran";
            }
            Interlocked.Increment(ref log.Finalized);
        }
    }

    /// <summary>Objects of 200 KB, which are not arrays, with finalizers.</summary>
    private static void Large(Run run)
    {
        var log = new Log();
        int count = run.Scale(200);
        Make(() =>
        {
            for (int i = 0; i < count; i++)
            {
                var huge = new Huge(log);
                huge.Numbers[0] = 1;
                huge.Numbers[24_999] = 2;
                huge.Last = new int[] { 3 };
            }
        });
        Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) == count), $"{log.Finalized} finalizers of {count} large objects ran");
        Check.That(log.Problem == null, log.Problem!);
    }

    private sealed class Unfinished
    {
        private readonly Log? _log;
        private readonly object? _never;

        public Unfinished(Log log, bool fail)
        {
            _log = log;
            if (fail)
            {
                throw new InvalidOperationException();
            }
            _never = new object();
        }

        ~Unfinished()
        {
            if (_log is { } log)
            {
                Interlocked.Increment(ref log.Finalized);
                if (_never != null) log.Problem = "a field has a value that was never assigned";
            }
        }
    }

    private static void ExceptionInConstructor(Run run)
    {
        var log = new Log();
        int count = run.Scale(300);
        Make(() =>
        {
            for (int i = 0; i < count; i++)
            {
                try
                {
                    GC.KeepAlive(new Unfinished(log, fail: true));
                }
                catch (InvalidOperationException)
                {
                }
            }
        });
        Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) == count), $"{log.Finalized} finalizers of {count} objects with a failed constructor ran");
        Check.That(log.Problem == null, log.Problem!);
    }

    private sealed class Busy(Log log, int depth)
    {
        ~Busy()
        {
            // New finalizable objects, garbage, and a collection on the finalizer thread.
            if (depth > 0)
            {
                GC.KeepAlive(new Busy(log, depth - 1));
            }
            var data = new List<string>();
            for (int i = 0; i < 100; i++)
            {
                data.Add(i.ToString());
            }
            if (depth == 2)
            {
                GC.Collect();
            }
            if (data[57] == "57")
            {
                Interlocked.Increment(ref log.Finalized);
            }
        }
    }

    private static void Allocates(Run run)
    {
        var log = new Log();
        int count = run.Scale(40);
        Make(() =>
        {
            for (int i = 0; i < count; i++)
            {
                GC.KeepAlive(new Busy(log, 3));
            }
        });
        Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) == 4 * count), $"{log.Finalized} finalizers ran instead of {4 * count}");
    }

    /// <summary>More than a collector's first queue holds, dying at different times.</summary>
    private static void Many(Run run)
    {
        run.Parallel(run.Threads, (_, rng) =>
        {
            var log = new Log();
            int count = run.Scale(80_000);
            var keep = new Plain?[1000];
            Make(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    keep[rng.Next(keep.Length)] = new Plain(log, i) { Extra = new byte[rng.Next(100)] };
                }
            });
            foreach (var plain in keep)
            {
                Check.That(plain == null || log.Counts[plain.Number] == 0, "the finalizer of an object that is alive ran");
            }
            Array.Clear(keep);
            Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) >= count), $"only {log.Finalized} of {count} finalizers ran");
            CheckCounts(log, count, _ => 1);
        });
    }

    private sealed class Slow(Log log)
    {
        ~Slow()
        {
            Thread.Sleep(20);
            Interlocked.Increment(ref log.Finalized);
        }
    }

    private static void Waits(Run run)
    {
        var log = new Log();
        Make(() =>
        {
            for (int i = 0; i < 10; i++)
            {
                GC.KeepAlive(new Slow(log));
            }
        });
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Check.Equal(10, log.Finalized, "how many finalizers ran before WaitForPendingFinalizers returned");
    }

    private sealed class Watcher(Log log)
    {
        public WeakReference<object>? ToSelf;
        public System.Runtime.InteropServices.GCHandle LongToSelf;

        ~Watcher()
        {
            if (ToSelf!.TryGetTarget(out _)) log.Problem = "a short weak reference has its object while the finalizer runs";
            if (LongToSelf.Target != this) log.Problem = "a long weak handle has lost its object before the finalizer runs";
            LongToSelf.Free();
            Interlocked.Increment(ref log.Finalized);
        }
    }

    private static void OrderOfWeakReferences(Run run)
    {
        var log = new Log();
        int count = run.Scale(300);
        var shorts = new List<WeakReference<object>>();
        Make(() =>
        {
            for (int i = 0; i < count; i++)
            {
                var watcher = new Watcher(log);
                shorts.Add(watcher.ToSelf = new WeakReference<object>(watcher)); // held from outside: it must not die with it
                watcher.LongToSelf = System.Runtime.InteropServices.GCHandle.Alloc(watcher, System.Runtime.InteropServices.GCHandleType.WeakTrackResurrection);
            }
        });
        Check.That(Heap.Reaches(() => Volatile.Read(ref log.Finalized) == count), "not all finalizers ran");
        Check.That(log.Problem == null, log.Problem!);
        GC.KeepAlive(shorts);
    }
}
