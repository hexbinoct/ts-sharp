// Hash codes, Monitor and finalizers from several threads: what .NET keeps in object headers.
//     dotnet publish tools/corelib/test -c Release -r linux-x64 -p:TsSharpGc=true -p:TsSharpGcHeaders=false -o out
//     TSGC_FIRST_BUDGET_MB=8 TSGC_MIN_BUDGET_MB=8 out/headers [SECONDS for each test]
// Small budgets, so that collections run all the time, addresses are used again, and entries of dead objects are taken out.
// Without the -p options it runs on .NET's own collector, which must pass, too.
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

double seconds = args.Length > 0 ? double.Parse(args[0]) : 5;
int failures = 0;

Run("hash codes: stable, never 0 but for null", () =>
{
    Check(RuntimeHelpers.GetHashCode(null) == 0, "the hash code of null");
    var objects = Enumerable.Range(0, 1000).Select(_ => new Thing()).ToArray();
    int[] codes = objects.Select(RuntimeHelpers.GetHashCode).ToArray();
    Check(codes.All(c => c != 0), "a hash code is 0");
    Check(codes.Distinct().Count() > 990, "many equal hash codes");
    lock (objects[0]) Check(RuntimeHelpers.GetHashCode(objects[0]) == codes[0], "changed while locked");
    GC.Collect();
    Check(objects.Select(RuntimeHelpers.GetHashCode).SequenceEqual(codes), "changed by a collection");
});

// First, while the table is small: later it has its size already. One thread makes it grow to a million locks of living objects, and the others
// use old ones, which are moved meanwhile.
var old = Enumerable.Range(0, 20000).Select(_ => new object()).ToArray();
foreach (object o in old) lock (o) { }
int adding = 0;
Threads("the table grows while old locks are used", (random, stop) =>
{
    if (Interlocked.Increment(ref adding) == 1)
    {
        var living = new object[1_000_000];
        for (int i = 0; i < living.Length && !stop(); i++) lock (living[i] = new object()) { }
        GC.KeepAlive(living);
        Volatile.Write(ref adding, -100);
        return;
    }
    while (!stop() && Volatile.Read(ref adding) > 0)
    {
        object o = old[random.Next(old.Length)];
        lock (o) Check(Monitor.IsEntered(o), "a locked object is not locked");
    }
});

// Locked, released and forgotten: entries of dead objects are taken out all the time.
Threads("new objects are locked by many threads", (random, stop) =>
{
    var keep = new object[5000];
    for (int i = 0; !stop(); i++)
    {
        object o = random.Next(2) == 0 ? new Thing() : new byte[random.Next(200)];
        keep[random.Next(keep.Length)] = o;
        Check(!Monitor.IsEntered(o), "a new object is locked");
        lock (o)
        {
            Check(Monitor.IsEntered(o), "a locked object is not locked");
            if (i % 4 == 0) lock (o) Check(Monitor.IsEntered(o), "locked twice");
            if (i % 64 == 0) Thread.Yield();
        }
        Check(!Monitor.IsEntered(o), "still locked after it was released");
    }
});

var shared = Enumerable.Range(0, 300).Select(_ => new Thing()).ToArray();
Threads("one thread at a time", (random, stop) =>
{
    while (!stop())
    {
        Thing t = shared[random.Next(shared.Length)];
        lock (t)
        {
            Check(++t.Inside == 1, "two threads in the same lock");
            lock (new Thing()) t.Count++;
            t.Inside--;
        }
        if (random.Next(2000) == 0) shared[random.Next(shared.Length)] = new Thing(); // its address will be used again
    }
});

// Whoever releases a lock that somebody else abandoned with a dead object must not see it on a new one at the same address.
Threads("locks that are never released", (random, stop) =>
{
    while (!stop())
    {
        Monitor.Enter(new Thing());
        var next = new Thing();
        Check(Monitor.TryEnter(next), "a new object is locked by somebody else");
        Monitor.Exit(next);
        bool thrown = false;
        try { Monitor.Exit(next); }
        catch (SynchronizationLockException) { thrown = true; }
        Check(thrown, "Exit without Enter did not throw");
    }
});

Threads("Wait and Pulse", (random, stop) =>
{
    while (!stop())
    {
        var ball = new Thing();
        var other = new Thread(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                lock (ball)
                {
                    while (ball.Count % 2 == 0) if (!Monitor.Wait(ball, 20000)) { Check(false, "nobody pulsed"); return; }
                    ball.Count++;
                    Monitor.Pulse(ball);
                }
            }
        });
        other.Start();
        for (int i = 0; i < 100; i++)
        {
            lock (ball)
            {
                while (ball.Count % 2 == 1) if (!Monitor.Wait(ball, 20000)) { Check(false, "nobody pulsed"); return; }
                ball.Count++;
                Monitor.Pulse(ball);
            }
            lock (new Thing()) { }
        }
        other.Join();
    }
});

// Thread.Interrupt may end a wait for a lock, but not make Exit fail.
Threads("Interrupt", (random, stop) =>
{
    while (!stop())
    {
        bool done = false, released = true;
        var victim = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                var o = new Thing();
                bool taken = false;
                try { Monitor.Enter(o, ref taken); }
                catch (ThreadInterruptedException) { }
                if (!taken) continue;
                try { Monitor.Exit(o); }
                catch (ThreadInterruptedException) { Volatile.Write(ref released, false); }
            }
        });
        victim.Start();
        for (int i = 0; i < 2000; i++) { victim.Interrupt(); lock (new Thing()) { } }
        Volatile.Write(ref done, true);
        victim.Join();
        Check(released, "Exit was interrupted");
    }
});

Threads("ConditionalWeakTable", (random, stop) =>
{
    var table = new ConditionalWeakTable<object, object>();
    while (!stop())
    {
        var keys = Enumerable.Range(0, 500).Select(_ => new Thing()).ToArray();
        foreach (Thing k in keys) { Check(!table.TryGetValue(k, out _), "a new object is a key already"); table.Add(k, k.Id); }
        foreach (Thing k in keys) Check(table.TryGetValue(k, out object v) && v == k.Id, "a key or its value is lost");
    }
});

Run("a finalizer brings a locked object back", () =>
{
    int[] codes = LockAndLose();
    for (int i = 0; i < 100 && Revenant.Back.Count < 100; i++)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        for (int k = 0; k < 2000; k++) lock (new Thing()) { } // so that the table looks for dead objects
    }
    Check(Revenant.Back.Count == 100, $"{Revenant.Back.Count} of 100 came back");
    foreach (Revenant r in Revenant.Back)
    {
        Check(Monitor.IsEntered(r), "the lock is lost");
        Check(RuntimeHelpers.GetHashCode(r) == codes[r.Number], "the hash code has changed");
        if (Monitor.IsEntered(r)) Monitor.Exit(r);
        Check(!Monitor.IsEntered(r), "still locked");
    }
});

Run("SuppressFinalize and ReRegisterForFinalize", () =>
{
    var o = new Counted();
    Counted.Runs = 0;
    GC.SuppressFinalize(o);
    GC.Collect();
    GC.SuppressFinalize(o); // again, after a collection has seen the first one
    GC.ReRegisterForFinalize(o);
    GC.KeepAlive(o);
    o = null;
    for (int i = 0; i < 20 && Volatile.Read(ref Counted.Runs) == 0; i++) { Lose(); GC.Collect(); GC.WaitForPendingFinalizers(); }
    Check(Counted.Runs > 0, "the finalizer never ran");
});

Run("a store to null is a NullReferenceException", () =>
{
    int thrown = 0;
    for (int i = 0; i < 1000; i++)
    {
        try { StoreId(null, new object()); }
        catch (NullReferenceException) { thrown++; }
    }
    Check(thrown == 1000, $"{thrown} of 1000 were thrown");
});

Run("strings, clones, boxes, frozen objects", () =>
{
    lock ("a literal") Check(Monitor.IsEntered("a literal"), "a literal");
    lock (typeof(Thing)) Check(Monitor.IsEntered(typeof(Thing)), "a type");
    object boxed = 5;
    var t = new Thing { Count = 7 };
    lock (boxed) lock (t)
    {
        Thing copy = t.Copy();
        Check(copy.Count == 7 && !Monitor.IsEntered(copy), "a clone is locked");
        Check(RuntimeHelpers.GetHashCode(copy) != RuntimeHelpers.GetHashCode(t), "a clone has the same hash code");
    }
});

Console.WriteLine(failures == 0 ? $"passed, {GC.CollectionCount(0)} collections" : $"{failures} failures");
return failures == 0 ? 0 : 1;

void Check(bool condition, string what)
{
    if (condition) return;
    if (Interlocked.Increment(ref failures) <= 20) Console.WriteLine($"FAIL: {what}");
}

void Run(string name, Action test)
{
    Console.WriteLine(name);
    try { test(); }
    catch (Exception e) { Check(false, e.ToString()); }
}

void Threads(string name, Action<Random, Func<bool>> test) => Run(name, () =>
{
    var time = Stopwatch.StartNew();
    var threads = Enumerable.Range(0, 6).Select(n => new Thread(() =>
    {
        try { test(new Random(n), () => time.Elapsed.TotalSeconds > seconds || Volatile.Read(ref failures) > 20); }
        catch (Exception e) { Check(false, e.ToString()); }
    }) { IsBackground = true }).ToArray();
    foreach (Thread t in threads) t.Start();
    foreach (Thread t in threads)
    {
        if (!t.Join(TimeSpan.FromSeconds(seconds + 30))) { Check(false, "a thread hangs"); Console.WriteLine($"{failures} failures"); Environment.Exit(1); }
    }
});

[MethodImpl(MethodImplOptions.NoInlining)]
static int[] LockAndLose()
{
    var codes = new int[100];
    for (int i = 0; i < 100; i++)
    {
        var r = new Revenant { Number = i };
        codes[i] = RuntimeHelpers.GetHashCode(r);
        Monitor.Enter(r);
    }
    return codes;
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void Lose() => GC.KeepAlive(new byte[100]);

[MethodImpl(MethodImplOptions.NoInlining)]
static void StoreId(Thing t, object id) => t.Id = id;

internal class Thing
{
    public object Id = new();
    public int Inside, Count;
    public Thing Copy() => (Thing)MemberwiseClone();
}

internal sealed class Revenant
{
    public static readonly System.Collections.Concurrent.ConcurrentBag<Revenant> Back = [];
    public int Number;
    ~Revenant() => Back.Add(this);
}

internal sealed class Counted
{
    public static int Runs;
    ~Counted() => Interlocked.Increment(ref Runs);
}
