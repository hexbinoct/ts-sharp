using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Threading;

namespace TsSharp.GcStress;

internal sealed class CheckFailedException(string message) : Exception(message);

internal static class Check
{
    [DoesNotReturn]
    public static void Fail(string message) => throw new CheckFailedException(message);

    public static void That([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition)
        {
            Fail(message);
        }
    }

    public static void Equal(long expected, long actual, string what)
    {
        if (expected != actual)
        {
            Fail($"{what}: expected {expected}, got {actual}");
        }
    }
}

/// <summary>Random numbers that depend on nothing but the seed (splitmix64).</summary>
internal sealed class Rng(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        return Mix(_state += 0x9E3779B97F4A7C15);
    }

    /// <summary>0 &lt;= result &lt; limit.</summary>
    public int Next(int limit) => (int)((Next() >> 33) % (uint)limit);

    /// <summary>low &lt;= result &lt;= high.</summary>
    public int Between(int low, int high) => low + Next(high - low + 1);

    public bool OneIn(int n) => Next(n) == 0;

    public static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }
}

/// <summary>What a test gets: its own random numbers, and how much it may do.</summary>
internal sealed class Run(string name, ulong seed, int threads, double scale)
{
    public readonly Rng Rng = new(seed);
    public readonly int Threads = threads;

    public int Scale(int count) => Math.Max(1, (int)(count * scale));

    public static void Note(string text) => Program.WriteLine("       " + text);

    /// <summary>Runs body on several threads, each with its own random numbers, and throws the first exception of them.</summary>
    public void Parallel(int count, Action<int, Rng> body, int stackSize = 0)
    {
        Exception? failure = null;
        var threads = new Thread[count];
        for (int i = 0; i < count; i++)
        {
            int index = i;
            ulong own = Rng.Next();
            threads[i] = new Thread(() =>
            {
                try
                {
                    body(index, new Rng(own));
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref failure, e, null);
                }
            }, stackSize) { Name = $"{name}/{index}" };
            threads[i].Start();
        }
        foreach (var thread in threads)
        {
            thread.Join();
        }
        if (failure != null)
        {
            throw new CheckFailedException(failure is CheckFailedException ? failure.Message : failure.ToString());
        }
    }
}

/// <summary>Collections, and what tests need to observe them.</summary>
internal static class Heap
{
    private static object? s_sink;

    /// <summary>A collection that has looked at every object, and the finalizers it found.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Full()
    {
        ClearStack();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>Some kind of collection.</summary>
    public static void Some(Rng rng)
    {
        switch (rng.Next(8))
        {
            case 0: GC.Collect(0); break;
            case 1: GC.Collect(1); break;
            case 2: GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true); break;
            case 3: GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false); break;
            case 4: GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized); break;
            case 5: GC.Collect(); GC.WaitForPendingFinalizers(); break;
            default: Garbage(rng, 200); break;
        }
    }

    /// <summary>
    /// Whether condition becomes true after at most ten full collections. One is enough, unless other tests run at the same
    /// time: then a collection can be under way that has already seen the object in question.
    /// </summary>
    public static bool Reaches(Func<bool> condition)
    {
        for (int i = 0; i < 10; i++)
        {
            Full();
            if (condition())
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Overwrites what earlier calls left on the stack below. Roots are precise, so this should not matter.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ClearStack()
    {
        Span<byte> space = stackalloc byte[4096];
        space.Clear();
        Touch(space);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Touch<T>(Span<T> span)
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Opaque<T>(T value) => value;

    /// <summary>Objects that die at once, full of values that are neither zero nor valid pointers.</summary>
    public static void Garbage(Rng rng, int count)
    {
        for (int i = 0; i < count; i++)
        {
            int size = rng.OneIn(50) ? rng.Next(20000) : rng.Next(200);
            switch (rng.Next(3))
            {
                case 0:
                    var bytes = new byte[size];
                    bytes.AsSpan().Fill(0xDB);
                    s_sink = bytes;
                    break;
                case 1:
                    var longs = new ulong[size / 8 + 1];
                    longs.AsSpan().Fill(0xDBDBDBDBDBDBDBDB);
                    s_sink = longs;
                    break;
                default:
                    s_sink = new object?[size / 8 + 1];
                    break;
            }
        }
        s_sink = null;
    }

#if NO_HEADERS
    public static int HeaderSize => 0;
#else
    public static int HeaderSize => 8;
#endif

    /// <summary>The 4 bytes before an object: its lock, or its hash code. Nothing else may set them. 0 if there are none.</summary>
    public static unsafe uint Header(object o)
    {
        if (HeaderSize == 0)
        {
            return 0;
        }
        fixed (byte* data = &Unsafe.As<RawData>(o).Data)
        {
            return *(uint*)(data - sizeof(nint) - sizeof(uint));
        }
    }

    public static unsafe nint Address(object o)
    {
        fixed (byte* data = &Unsafe.As<RawData>(o).Data)
        {
            return (nint)data - sizeof(nint);
        }
    }

    public static bool IsFrozen(object o) => GC.GetGeneration(o) > GC.MaxGeneration;

    private sealed class RawData
    {
        public byte Data;
    }

    public static bool ServerGC => GCSettings.IsServerGC;
}

/// <param name="Alone">Cannot run next to other tests.</param>
/// <param name="Quiet">Nor next to a thread that collects.</param>
internal sealed record Test(string Name, Action<Run> Body, bool Alone = false, bool Quiet = false);
