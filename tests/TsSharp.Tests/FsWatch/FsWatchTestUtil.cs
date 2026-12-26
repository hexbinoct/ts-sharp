// Ported from TypeScript v7.1.2: tsc/internal/fswatch/testutil_test.go and the helpers of watcher_test.go
// (recordingWatcher, runForEachWatcher, the expect*/assert* helpers).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TsSharp.Core;
using TsSharp.FsWatch;
using Xunit;

namespace TsSharp.Tests.FsWatch;

/// <summary>Go: <c>retryBail</c>, panicked by Fatal/Skip to abort a test body.</summary>
internal sealed class retryBail : Exception;

/// <summary>
/// Go: <c>testingT</c> and <c>retryT</c>. One value runs one attempt of a test body. Cleanup registrations and temp
/// dirs belong to the enclosing (sub)test and run when it ends, after every attempt, as on Go's real *testing.T.
/// </summary>
internal sealed class testingT
{
    private readonly testScope scope;

    /// <summary>attempt is 1-based for a retryT; 0 for a plain *testing.T (timeouts are not scaled).</summary>
    internal readonly int attempt;
    internal bool failed;
    internal bool skipped;
    internal string skipReason;

    internal testingT(testScope scope, int attempt)
    {
        this.scope = scope;
        this.attempt = attempt;
    }

    internal string Name() => scope.name;

    internal void Cleanup(Action fn) => scope.cleanups.Add(fn);

    internal string TempDir()
    {
        string d = Directory.CreateTempSubdirectory("fswatch").FullName;
        Cleanup(() =>
        {
            try
            {
                Directory.Delete(d, true);
            }
            catch (Exception)
            {
            }
        });
        return d;
    }

    internal void Log(string msg) => scope.log(msg);

    internal void Error(string msg)
    {
        failed = true;
        Log(msg);
    }

    internal void Fatal(string msg)
    {
        failed = true;
        Log(msg);
        throw new retryBail();
    }

    internal void Skip(string msg)
    {
        skipped = true;
        skipReason = msg;
        Log(msg);
        throw new retryBail();
    }
}

/// <summary>The real (sub)test: its name, cleanups and log.</summary>
internal sealed class testScope(string name) : IDisposable
{
    internal readonly string name = name;
    internal readonly List<Action> cleanups = [];
    private readonly StringBuilder output = new();

    internal void log(string msg)
    {
        lock (output)
        {
            output.AppendLine(msg);
        }
        try
        {
            TestContext.Current.TestOutputHelper?.WriteLine(msg);
        }
        catch (InvalidOperationException)
        {
            // Logged from a callback after the test ended.
        }
    }

    internal string text()
    {
        lock (output)
        {
            return output.ToString();
        }
    }

    public void Dispose()
    {
        for (int i = cleanups.Count - 1; i >= 0; i--)
        {
            cleanups[i]();
        }
        cleanups.Clear();
    }
}

/// <summary>Go: <c>wantEvent</c>.</summary>
internal readonly record struct wantEvent(EventKind Kind, string Path)
{
    public override string ToString() => "{" + Kind.String() + " " + Path + "}";
}

/// <summary>Go: <c>recordingWatcher</c>.</summary>
internal sealed class recordingWatcher
{
    internal readonly testingT t;
    internal Watcher watcher; // bound at subscribe time so expect* helpers can choose timeouts
    internal readonly object mu = new();
    internal List<Event> buf = [];
    internal List<Exception> errs = [];

    internal recordingWatcher(testingT t)
    {
        this.t = t;
    }

    /// <summary>
    /// deadline returns the per-event timeout appropriate for the recorder's bound watcher backend, or the default if
    /// no watcher was attached. The returned duration scales with the current retry attempt.
    /// </summary>
    internal TimeSpan deadline()
    {
        if (watcher == null)
        {
            return FsWatchTestUtil.scaledDeadline(t, FsWatchTestUtil.defaultEventTimeout());
        }
        return FsWatchTestUtil.watcherEventTimeout(t, watcher);
    }

    internal void callback(List<Event> events, Exception err)
    {
        lock (mu)
        {
            if (err != null)
            {
                errs.Add(err);
            }
            if (events != null)
            {
                buf.AddRange(events);
            }
            Monitor.PulseAll(mu);
        }
    }

    /// <summary>next blocks for up to d for at least one event, then drains and returns everything that has accumulated.</summary>
    internal List<Event> next(TimeSpan d)
    {
        var deadline = DateTime.UtcNow + d;
        lock (mu)
        {
            while (buf.Count == 0)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    return null;
                }
                Monitor.Wait(mu, remaining);
            }
            var output = buf;
            buf = [];
            return output;
        }
    }

    /// <summary>drainQuiet drains any buffered events, then waits at most d to make sure no further events arrive. Returns whatever shows up.</summary>
    internal List<Event> drainQuiet(TimeSpan d)
    {
        lock (mu)
        {
            buf = [];
        }
        Thread.Sleep(d);
        lock (mu)
        {
            var output = buf;
            buf = [];
            return output;
        }
    }

    /// <summary>
    /// gatherUntilQuiet collects events until either the initial wait expires without seeing one, or the recorder has
    /// gone quiet for <paramref name="quiet"/>.
    /// </summary>
    internal List<Event> gatherUntilQuiet(TimeSpan initialWait, TimeSpan quiet)
    {
        var first = next(initialWait);
        if (first == null || first.Count == 0)
        {
            return null;
        }
        var all = first;
        while (true)
        {
            var more = next(quiet);
            if (more == null || more.Count == 0)
            {
                return all;
            }
            all.AddRange(more);
        }
    }

    /// <summary>
    /// waitForEvent blocks until an event matching pred is observed in the recorder's accumulating buffer, or until the
    /// deadline elapses. Returns all events collected up to the success / timeout (and drains them from the buffer).
    /// </summary>
    internal List<Event> waitForEvent(TimeSpan d, Func<Event, bool> pred)
    {
        var deadline = DateTime.UtcNow + d;
        lock (mu)
        {
            while (true)
            {
                if (buf.Any(pred))
                {
                    var output = buf;
                    buf = [];
                    return output;
                }
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    var output = buf;
                    buf = [];
                    return output;
                }
                Monitor.Wait(mu, remaining);
            }
        }
    }

    /// <summary>
    /// waitForAll polls the recorder's buffer until every event in want is observed (paths matched, kind matched) or d
    /// elapses. Returns the full accumulated set drained from the buffer either way.
    /// </summary>
    internal List<Event> waitForAll(TimeSpan d, List<wantEvent> want)
    {
        if (want.Count == 0)
        {
            return null;
        }
        var deadline = DateTime.UtcNow + d;
        var collected = new List<Event>();
        lock (mu)
        {
            while (true)
            {
                collected.AddRange(buf);
                buf = [];
                if (FsWatchTestUtil.haveAll(collected, want))
                {
                    return collected;
                }
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    return collected;
                }
                Monitor.Wait(mu, remaining);
            }
        }
    }

    internal List<Exception> takeErrs()
    {
        lock (mu)
        {
            var e = errs;
            errs = [];
            return e;
        }
    }

    internal int errCount()
    {
        lock (mu)
        {
            return errs.Count;
        }
    }
}

/// <summary>The helpers of watcher_test.go and testutil_test.go.</summary>
internal static class FsWatchTestUtil
{
    /// <summary>retryAttempts is the number of attempts runWithRetry will make to run the test body.</summary>
    internal const int retryAttempts = 3;

    /// <summary>retryTimeoutScale returns the multiplier applied to per-event timeouts on the given (1-based) attempt.</summary>
    internal static int retryTimeoutScale(int attempt) => attempt switch
    {
        1 => 1,
        2 => 5,
        _ => 15,
    };

    /// <summary>defaultEventTimeout is the per-`next` wait for the fast/responsive backends (inotify, fanotify, Windows).</summary>
    internal static TimeSpan defaultEventTimeout() => TimeSpan.FromSeconds(1);

    /// <summary>kqueueFSEventsTimeout is the per-event deadline for the kqueue and fsevents backends.</summary>
    internal static TimeSpan kqueueFSEventsTimeout() => TimeSpan.FromSeconds(2);

    internal static TimeSpan maxWaitTime => debounceState.maxWaitTime;

    internal static bool isSlowBackend(Watcher w) => ReferenceEquals(w, FsWatchUtil.FSEvents()) || ReferenceEquals(w, FsWatchUtil.Kqueue());

    /// <summary>watcherEventTimeout returns the per-event deadline for the backend under test, scaled by the retry attempt.</summary>
    internal static TimeSpan watcherEventTimeout(testingT t, Watcher w)
    {
        var b = defaultEventTimeout();
        if (isSlowBackend(w))
        {
            b = kqueueFSEventsTimeout();
        }
        return scaledDeadline(t, b);
    }

    /// <summary>scaledDeadline multiplies base by the retry scale for t (if t is a retryT).</summary>
    internal static TimeSpan scaledDeadline(testingT t, TimeSpan b) =>
        t.attempt > 0 ? b * retryTimeoutScale(t.attempt) : b;

    /// <summary>
    /// additionalTestWatchers registers test-only watcher variants (fanotify_linux_test.go: the fanotify-no-rename
    /// backend that exercises the FAN_MOVED_FROM/_TO fallback path).
    /// </summary>
    internal static readonly fsWatcher fanotifyNoRenameWatcher = makeFanotifyNoRenameWatcher();

    private static fsWatcher makeFanotifyNoRenameWatcher()
    {
        var w = new fsWatcher("fanotify-no-rename");
        if (OperatingSystem.IsLinux() && fanotifyBackend.fanotifyAvailable())
        {
            w.factory = static () => fanotifyBackend.newFanotifyBackend(true);
        }
        return w;
    }

    /// <summary>availableWatchers is every backend available on the current platform, plus the test-only variants.</summary>
    internal static readonly List<Watcher> availableWatchers = computeAvailableWatchers();

    private static List<Watcher> computeAvailableWatchers()
    {
        var list = new List<Watcher>();
        foreach (var b in FsWatchUtil.AllWatchers())
        {
            if (b.Available())
            {
                list.Add(b);
            }
        }
        if (fanotifyNoRenameWatcher.Available())
        {
            list.Add(fanotifyNoRenameWatcher);
        }
        return list;
    }

    /// <summary>The names runForEachWatcher runs a test under (the Go subtest names), as theory data.</summary>
    public static TheoryData<string> WatcherNames()
    {
        var data = new TheoryData<string>();
        foreach (var w in availableWatchers)
        {
            data.Add(w.Name());
        }
        if (availableWatchers.Count == 0)
        {
            data.Add("none");
        }
        return data;
    }

    /// <summary>
    /// runForEachWatcher runs fn for one available watcher (one Go subtest), retrying environmental flakes as Go's
    /// runWithRetry does.
    /// </summary>
    internal static void runForEachWatcher(string watcherName, Action<testingT, Watcher> fn)
    {
        var w = availableWatchers.Find(b => b.Name() == watcherName);
        Assert.SkipWhen(w == null, "no fswatch backend is available on this platform");
        runWithRetry(watcherName, rt => fn(rt, w));
    }

    /// <summary>
    /// runWithRetry runs body up to retryAttempts times. Each attempt uses a fresh retryT whose attempt counter scales
    /// the per-event timeouts in the test helpers. Returns on the first attempt that does not fail (Skip and success
    /// both terminate the loop).
    /// </summary>
    internal static void runWithRetry(string name, Action<testingT> body)
    {
        using var scope = new testScope(name);
        for (int attempt = 1; attempt <= retryAttempts; attempt++)
        {
            var r = new testingT(scope, attempt);
            try
            {
                body(r);
            }
            catch (retryBail)
            {
            }
            catch (Exception e) when (e is not Xunit.Sdk.IAssertionException)
            {
                // Go: an unexpected error is t.Fatal(err).
                r.failed = true;
                r.Log(e.ToString());
            }

            if (r.skipped)
            {
                Assert.Skip(r.skipReason);
            }
            if (!r.failed)
            {
                if (attempt > 1)
                {
                    scope.log("retry: succeeded on attempt " + attempt + "/" + retryAttempts);
                }
                return;
            }
            if (attempt < retryAttempts)
            {
                scope.log("retry: attempt " + attempt + "/" + retryAttempts + " failed, retrying with " + retryTimeoutScale(attempt + 1) + "× timeout scale");
            }
        }
        Assert.Fail("retry: gave up after " + retryAttempts + " attempts\n" + scope.text());
    }

    /// <summary>Runs a plain (non-retried) Go test body with a *testing.T.</summary>
    internal static void run(Action<testingT> body)
    {
        using var scope = new testScope("test");
        var t = new testingT(scope, 0);
        try
        {
            body(t);
        }
        catch (retryBail)
        {
        }
        if (t.skipped)
        {
            Assert.Skip(t.skipReason);
        }
        if (t.failed)
        {
            Assert.Fail(scope.text());
        }
    }

    /// <summary>newTmpDir creates a fresh temp dir, resolves any symlinks in the path so it matches what backends report, and registers cleanup.</summary>
    internal static string newTmpDir(testingT t) => evalSymlinks(t.TempDir());

    /// <summary>Go: <c>filepath.EvalSymlinks</c> of an existing directory.</summary>
    internal static string evalSymlinks(string d)
    {
        var info = new DirectoryInfo(d);
        var parts = new List<string>();
        while (info != null)
        {
            // The root is no link, and on Windows asking it is an error.
            var target = info.Parent == null ? null : info.ResolveLinkTarget(true);
            if (target != null)
            {
                string resolved = evalSymlinks(target.FullName);
                parts.Reverse();
                return parts.Count == 0 ? resolved : Path.Combine([resolved, .. parts]);
            }
            if (info.Parent == null)
            {
                break;
            }
            parts.Add(info.Name);
            info = info.Parent;
        }
        return d;
    }

    internal static void makeDirSymlink(testingT t, string target, string link)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception e)
        {
            t.Skip("directory symlink support is not available: " + e.Message);
        }
    }

    private static long nameCounter;

    /// <summary>uniqueName generates unique file names per test to avoid collisions.</summary>
    internal static string uniqueName(string dir)
    {
        long n = Interlocked.Increment(ref nameCounter);
        return Path.Combine(dir, "test" + n + Random.Shared.NextInt64(long.MaxValue));
    }

    /// <summary>subPath produces a unique name in dir.</summary>
    internal static string subPath(string dir) => uniqueName(dir);

    /// <summary>
    /// newDirectWatcher creates a bare dirWatch for unit-testing tree/debounce helpers without going through the full
    /// backend subscribe path. Each test gets its own debouncer so tests don't share goroutine state.
    /// </summary>
    internal static dirWatch newDirectWatcher(testingT t, string dir)
    {
        var w = dirWatch.newDirWatch(dir, dir, debounceState.newDebounce());
        w.recursive = true;
        t.Cleanup(w.destroyDebounce);
        return w;
    }

    /// <summary>settleSleep is the post-subscribe settle wait.</summary>
    internal static TimeSpan settleSleep(Watcher w) => isSlowBackend(w) ? TimeSpan.FromMilliseconds(300) : TimeSpan.FromMilliseconds(60);

    /// <summary>preSubscribeSleep gives the macOS fsevents stream timestamp enough distance from any tmp-dir creation just before subscribe.</summary>
    internal static TimeSpan preSubscribeSleep(Watcher w) => isSlowBackend(w) ? TimeSpan.FromMilliseconds(50) : TimeSpan.Zero;

    /// <summary>subscribeFor sets up a recorder + WatchDirectory and registers cleanup.</summary>
    internal static (recordingWatcher r, Watch sub) subscribeFor(testingT t, string dir, Watcher w) =>
        subscribeForOpts(t, dir, w, FsWatchUtil.WithRecursive());

    /// <summary>subscribeFileFor sets up a recorder + WatchFile and registers cleanup.</summary>
    internal static (recordingWatcher r, Watch sub) subscribeFileFor(testingT t, string path, Watcher w)
    {
        var d = preSubscribeSleep(w);
        if (d > TimeSpan.Zero)
        {
            Thread.Sleep(d);
        }
        var r = new recordingWatcher(t) { watcher = w };
        var (sub, err) = w.WatchFile(path, r.callback);
        if (err != null)
        {
            t.Fatal("subscribeFile: " + err.Message);
        }
        t.Cleanup(() => sub.Close());
        Thread.Sleep(settleSleep(w));
        return (r, sub);
    }

    /// <summary>subscribeForOpts sets up a recorder + WatchDirectory with options and registers cleanup.</summary>
    internal static (recordingWatcher r, Watch sub) subscribeForOpts(testingT t, string dir, Watcher w, params WatchOption[] opts)
    {
        var d = preSubscribeSleep(w);
        if (d > TimeSpan.Zero)
        {
            Thread.Sleep(d);
        }
        var r = new recordingWatcher(t) { watcher = w };
        var (sub, err) = w.WatchDirectory(dir, r.callback, opts);
        if (err != null)
        {
            t.Fatal("subscribe: " + err.Message);
        }
        t.Cleanup(() => sub.Close());
        Thread.Sleep(settleSleep(w));
        return (r, sub);
    }

    /// <summary>haveAll reports whether every event in want is matched at least once in got. Extra got events are ignored.</summary>
    internal static bool haveAll(List<Event> got, List<wantEvent> want)
    {
        foreach (var w in want)
        {
            if (!containsEvent(got, w.Kind, w.Path))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>expectEventSet polls until every wanted event has arrived (or the scaled deadline elapses) and then asserts the matching set (ignoring order).</summary>
    internal static List<Event> expectEventSet(testingT t, recordingWatcher r, List<wantEvent> want)
    {
        var got = r.waitForAll(r.deadline(), want);
        assertEventSet(t, got, want);
        return got;
    }

    /// <summary>expectEventSequence polls until every wanted event has arrived, then asserts they appear in the exact specified order (filtered to wanted paths).</summary>
    internal static List<Event> expectEventSequence(testingT t, recordingWatcher r, List<wantEvent> want)
    {
        var got = r.waitForAll(r.deadline(), want);
        assertEventSequence(t, got, want);
        return got;
    }

    /// <summary>expectContains polls until any event matching kind+path arrives, then returns the accumulated event slice.</summary>
    internal static List<Event> expectContains(testingT t, recordingWatcher r, EventKind kind, string path)
    {
        var d = r.deadline();
        var got = r.waitForEvent(d, e => e.Kind == kind && e.Path == path);
        if (!containsEvent(got, kind, path))
        {
            t.Fatal("expected event " + kind.String() + " " + path + " within " + d + ", got " + fmt(toWantEvents(got)));
        }
        return got;
    }

    internal static void expectNoBufferedEvents(testingT t, recordingWatcher r, string msg)
    {
        List<Event> got;
        lock (r.mu)
        {
            got = r.buf;
            r.buf = [];
        }
        if (got.Count > 0)
        {
            t.Fatal(msg + ", got " + fmt(toWantEvents(got)));
        }
    }

    internal static void assertNoEventsForPath(testingT t, List<Event> got, string path, string msg)
    {
        got = filterEventsForPaths(got, path);
        if (got.Count > 0)
        {
            t.Fatal(msg + " " + path + ", got " + fmt(toWantEvents(got)));
        }
    }

    internal static List<wantEvent> toWantEvents(List<Event> events) =>
        events == null ? [] : events.ConvertAll(e => new wantEvent(e.Kind, e.Path));

    internal static string fmt(IEnumerable<wantEvent> events) => "[" + string.Join(" ", events) + "]";

    private static int cmpEvents(wantEvent a, wantEvent b)
    {
        if (a.Kind != b.Kind)
        {
            return a.Kind.CompareTo(b.Kind);
        }
        return string.CompareOrdinal(a.Path, b.Path);
    }

    /// <summary>assertEventSet compares two event sets ignoring order. Events for paths not in want are ignored (e.g. parent-dir update noise).</summary>
    internal static void assertEventSet(testingT t, List<Event> got, List<wantEvent> want)
    {
        got = filterToWantedPaths(got, want);
        var gotW = toWantEvents(got);
        gotW.Sort(cmpEvents);
        var sortedWant = new List<wantEvent>(want);
        sortedWant.Sort(cmpEvents);
        if (!gotW.SequenceEqual(sortedWant))
        {
            t.Fatal("event mismatch\nwant: " + fmt(sortedWant) + "\n got: " + fmt(gotW));
        }
    }

    /// <summary>assertEventSequence is like assertEventSet but order-sensitive.</summary>
    internal static void assertEventSequence(testingT t, List<Event> got, List<wantEvent> want)
    {
        got = filterToWantedPaths(got, want);
        var gotW = toWantEvents(got);
        if (!gotW.SequenceEqual(want))
        {
            t.Fatal("event sequence mismatch\nwant: " + fmt(want) + "\n got: " + fmt(gotW));
        }
    }

    /// <summary>filterToWantedPaths returns only events whose path appears in want.</summary>
    internal static List<Event> filterToWantedPaths(List<Event> got, List<wantEvent> want)
    {
        var paths = new HashSet<string>(want.Select(w => w.Path), StringComparer.Ordinal);
        return got == null ? [] : got.FindAll(e => paths.Contains(e.Path));
    }

    /// <summary>containsEvent reports whether got contains an event with the given type+path.</summary>
    internal static bool containsEvent(List<Event> got, EventKind typ, string path) =>
        got != null && got.Exists(e => e.Kind == typ && e.Path == path);

    /// <summary>
    /// filterEventsForPaths returns only the events whose Path is in the allowed set. Used to discard incidental
    /// dir-update events that some backends emit for the parent dir of a touched file.
    /// </summary>
    internal static List<Event> filterEventsForPaths(List<Event> events, params string[] paths)
    {
        var allow = new HashSet<string>(paths, StringComparer.Ordinal);
        return events == null ? [] : events.FindAll(e => allow.Contains(e.Path));
    }

    /// <summary>
    /// replayEventList re-applies a sequence of events through a fresh eventList and returns the coalesced result. This
    /// is what the directory watch would have produced if every event had landed in the same debounce batch.
    /// </summary>
    internal static List<Event> replayEventList(List<Event> events)
    {
        var el = new eventList();
        foreach (var e in events ?? [])
        {
            switch (e.Kind)
            {
                case EventKind.EventUpdate:
                    el.update(e.Path);
                    break;
                case EventKind.EventDelete:
                    el.remove(e.Path);
                    break;
            }
        }
        return el.getEvents();
    }

    internal static List<wantEvent> want(params (EventKind kind, string path)[] events) =>
        [.. events.Select(e => new wantEvent(e.kind, e.path))];

    // ----- os helpers (Go's os package, with the syscalls it makes) -----

    /// <summary>Go: <c>os.WriteFile(path, data, 0o644)</c>.</summary>
    internal static void writeFile(string path, string data) => File.WriteAllText(path, data);

    /// <summary>Go: <c>os.Rename</c> (rename(2), replacing an existing destination).</summary>
    internal static void rename(string from, string to)
    {
        var info = new FileInfo(from);
        if (info.LinkTarget == null && Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to, true);
        }
    }

    /// <summary>Go: <c>os.Remove</c>.</summary>
    internal static void remove(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget == null && Directory.Exists(path))
        {
            Directory.Delete(path);
        }
        else
        {
            File.Delete(path);
        }
    }

    /// <summary>Go: <c>os.RemoveAll</c>.</summary>
    internal static void removeAll(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget == null && Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
        else if (info.Exists || info.LinkTarget != null)
        {
            File.Delete(path);
        }
    }

    /// <summary>Go: <c>os.Chmod(path, 0)</c> / <c>os.Chmod(path, 0o700)</c>.</summary>
    internal static void chmod(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }
}
