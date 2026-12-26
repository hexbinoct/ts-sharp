using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace TsSharp.GcStress;

/// <summary>
/// Checks that a garbage collector does what .NET promises. The collector is that of the process: DOTNET_GCPath selects a
/// library. scripts/test_gc.py runs this with several settings; docs/GC-TESTS.md explains it.
/// </summary>
internal static class Program
{
    private const string Usage = """
        usage: gcstress [options]
          --list              print the names of the tests
          --only REGEX        only tests with a matching name
          --skip REGEX        not those
          --seed N            default 1. A failure prints the seed that repeats it
          --threads N         threads in tests that use several (default 4)
          --scale X           multiplies how much each test does (default 1)
          --rounds N          repeat everything with other seeds
          --collector MS      a thread that collects every MS milliseconds during all tests (but those that count collections)
          --region MB         call TryStartNoGCRegion first, as ts-sharp does. A collector may take that as a hint
          --mixed SECONDS     instead: --threads threads, each of which runs random tests, for that long
          --soak SECONDS      instead: random tests, alone or mixed, for that long
          --exit MODE         instead: end the process while others allocate (return, exit)
          --hang SECONDS      end the process when one test takes longer (default 300)
          --memory MB         and when the process gets larger (default 1500)
        """;

    private static readonly Lock s_output = new();
    private static readonly Dictionary<string, long> s_running = [];

    private static readonly Test[] s_tests =
    [
        .. GraphTests.All, .. MemoryTests.All, .. InteriorTests.All, .. HandleTests.All, .. FinalizerTests.All,
        .. RootTests.All, .. ThreadTests.All, .. ApiTests.All, .. WorkloadTests.All,
    ];

    private static ulong s_seed = 1;
    private static int s_threads = 4;
    private static double s_scale = 1;
    private static int s_failures;

    public static void WriteLine(string text)
    {
        lock (s_output)
        {
            Console.WriteLine(text);
            Console.Out.Flush();
        }
    }

    private static int Main(string[] args)
    {
        Regex only = new(""), skip = new("$.");
        int rounds = 1, collector = 0, hang = 300, memory = 1500, region = 0;
        double mixed = 0, soak = 0;
        string? exit = null;
        bool list = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value");
            switch (args[i])
            {
                case "--list": list = true; break;
                case "--only": only = new(Value()); break;
                case "--skip": skip = new(Value()); break;
                case "--seed": s_seed = ulong.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--threads": s_threads = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--scale": s_scale = double.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--rounds": rounds = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--collector": collector = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--region": region = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--mixed": mixed = double.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--soak": soak = double.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--exit": exit = Value(); break;
                case "--hang": hang = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                case "--memory": memory = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                default: Console.Error.WriteLine(Usage); return 2;
            }
        }
        var tests = s_tests.Where(t => only.IsMatch(t.Name) && !skip.IsMatch(t.Name) && !(t.Quiet && collector > 0)).ToArray();
        if (list)
        {
            foreach (var test in tests)
            {
                Console.WriteLine(test.Name + (test.Alone || test.Quiet ? " (alone)" : ""));
            }
            return 0;
        }
        if (tests.Length == 0)
        {
            Console.Error.WriteLine("no such test");
            return 2;
        }
        string? library = Environment.GetEnvironmentVariable("DOTNET_GCPath");
        if (library != null && OperatingSystem.IsLinux() && !System.IO.File.ReadAllText("/proc/self/maps").Contains(System.IO.Path.GetFileName(library)))
        {
            Console.Error.WriteLine($"{library} is not loaded");
            return 2;
        }
        if (region > 0)
        {
            WriteLine($"TryStartNoGCRegion returned {GC.TryStartNoGCRegion((long)region << 20)}");
        }
        Background(() => Watch(hang, memory));
        if (collector > 0)
        {
            Background(() =>
            {
                for (var rng = new Rng(s_seed); ; Thread.Sleep(collector))
                {
                    Heap.Some(rng);
                }
            });
        }
        if (exit != null)
        {
            return ThreadTests.Exit(exit, s_threads, new Rng(s_seed));
        }

        var clock = Stopwatch.StartNew();
        int count = 0;
        if (mixed > 0)
        {
            count = RunMixed(tests, mixed, new Rng(s_seed));
        }
        else if (soak > 0)
        {
            var rng = new Rng(s_seed);
            while (clock.Elapsed.TotalSeconds < soak && s_failures == 0)
            {
                if (rng.OneIn(3))
                {
                    count += RunMixed(tests, Math.Min(10, soak - clock.Elapsed.TotalSeconds), new Rng(rng.Next()));
                }
                else
                {
                    RunOne(tests[rng.Next(tests.Length)], rng.Next(), rng.Between(1, 2 * s_threads), s_scale * rng.Between(1, 20) / 10);
                    count++;
                }
            }
        }
        else
        {
            for (int round = 0; round < rounds; round++)
            {
                foreach (var test in tests)
                {
                    RunOne(test, s_seed + (ulong)round, s_threads, s_scale);
                    count++;
                }
            }
        }
        WriteLine($"{count} tests, {s_failures} failed, {clock.Elapsed.TotalSeconds:F1} s, {GC.CollectionCount(0)} collections, peak {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB");
        return s_failures == 0 ? 0 : 1;
    }

    private static int RunMixed(Test[] tests, double seconds, Rng rng)
    {
        var together = tests.Where(t => !t.Alone && !t.Quiet).ToArray();
        if (together.Length == 0)
        {
            return 0;
        }
        var clock = Stopwatch.StartNew();
        int count = 0;
        WriteLine($"mixed: {s_threads} threads for {seconds:F0} s");
        var threads = Enumerable.Range(0, s_threads).Select(_ =>
        {
            var own = new Rng(rng.Next());
            return new Thread(() =>
            {
                while (clock.Elapsed.TotalSeconds < seconds && Volatile.Read(ref s_failures) == 0)
                {
                    RunOne(together[own.Next(together.Length)], own.Next(), 2, s_scale / 4, quiet: true);
                    Interlocked.Increment(ref count);
                }
            });
        }).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }
        foreach (var thread in threads)
        {
            thread.Join();
        }
        return count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunOne(Test test, ulong seed, int threads, double scale, bool quiet = false)
    {
        // The same numbers for a test, whether or not others ran before it.
        ulong own = seed;
        foreach (char c in test.Name)
        {
            own = Rng.Mix(own + c);
        }
        string arguments = string.Create(CultureInfo.InvariantCulture, $"--only '^{test.Name}$' --seed {seed} --threads {threads} --scale {scale:R}");
        if (!quiet)
        {
            WriteLine($"start  {test.Name}"); // so that a crash can be blamed on it
        }
        var clock = Stopwatch.StartNew();
        lock (s_running)
        {
            s_running[arguments + "/" + Environment.CurrentManagedThreadId] = Stopwatch.GetTimestamp();
        }
        int collections = GC.CollectionCount(0);
        try
        {
            test.Body(new Run(test.Name, own, threads, scale));
            if (!quiet)
            {
                WriteLine($"ok     {test.Name} ({clock.ElapsedMilliseconds} ms, {GC.CollectionCount(0) - collections} collections)");
            }
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref s_failures);
            WriteLine($"FAIL   {test.Name}: {(e is CheckFailedException ? e.Message : e.ToString())}\n       repeat: {arguments}");
        }
        lock (s_running)
        {
            s_running.Remove(arguments + "/" + Environment.CurrentManagedThreadId);
        }
    }

    private static void Background(ThreadStart body) => new Thread(body) { IsBackground = true }.Start();

    /// <summary>Ends the process, for there is no way to end a test. The last line of output says which it was.</summary>
    private static void Watch(int seconds, int megabytes)
    {
        while (true)
        {
            Thread.Sleep(50);
            long size;
            try
            {
                size = Environment.WorkingSet >> 20;
            }
            catch (Exception e) when (e.GetBaseException() is OutOfMemoryException) // memory.exhausted is running
            {
                continue;
            }
            lock (s_running)
            {
                if (size > megabytes && s_running.Count > 0)
                {
                    // Which of several tests it is, nobody knows.
                    foreach (string arguments in s_running.Keys)
                    {
                        WriteLine($"FAIL   {arguments.Split('^', '$')[1]}: grows without end: the process has {size} MB\n       repeat: {arguments[..arguments.LastIndexOf('/')]}");
                    }
                    Environment.FailFast("too much memory");
                }
                foreach (var (arguments, start) in s_running)
                {
                    if (Stopwatch.GetElapsedTime(start).TotalSeconds > seconds)
                    {
                        WriteLine($"HANG   {arguments[..arguments.LastIndexOf('/')]}");
                        Environment.FailFast("hang");
                    }
                }
            }
        }
    }
}
