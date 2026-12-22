// Ported from TypeScript v7.1.2: tsc/internal/tracing/tracing_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.EventTracing;
using TsSharp.Json;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.EventTracingTests;

public sealed class TracingTests
{
    private static IFS NewFS() => VfsTestUtil.FromMap(new Dictionary<string, object>
    {
        ["/trace"] = new MapFile { Mode = FileMode.ModeDir },
    }, TsPathUtil.CaseSensitive);

    private static Tracing Start(IFS fsys)
    {
        var (tr, err) = Tracing.StartTracing(fsys, TsPathUtil.RootedDirectoryPathFromNormalized("/trace"), "", true /*deterministic*/);
        Assert.Null(err);
        return tr;
    }

    private sealed class eventList : UnmarshalerFrom
    {
        public List<traceEvent> Events = [];

        public void UnmarshalJSONFrom(Decoder dec)
        {
            JsonUtil.ReadArray(dec, "[]tracing.traceEvent", () =>
            {
                var e = new traceEvent();
                e.UnmarshalJSONFrom(dec);
                Events.Add(e);
            });
        }
    }

    private static List<traceEvent> ReadEvents(IFS fsys)
    {
        var (traceText, ok) = fsys.ReadFile(TsPathUtil.RootedFilePathFromNormalized("/trace/trace.json"));
        Assert.True(ok);
        var events = new eventList();
        Assert.Null(JsonUtil.Unmarshal(traceText, events));
        return events.Events;
    }

    private static Dictionary<string, object> Args(params (string key, object value)[] entries)
    {
        var args = new Dictionary<string, object>();
        foreach (var (key, value) in entries)
        {
            args[key] = value;
        }
        return args;
    }

    [Fact]
    public void TestConcurrentDurationEventsUseSeparateThreadIDs()
    {
        IFS fsys = NewFS();
        Tracing tr = Start(fsys);

        Action endA = tr.Push(Phase.Parse, "createSourceFile", Args(("path", "/a.ts")), true);
        Action endB = tr.Push(Phase.Parse, "createSourceFile", Args(("path", "/b.ts")), true);
        endA();
        endB();

        Action endCheck = tr.Push(Phase.Check, "checkSourceFile", Args(("checkerId", 0), ("path", "/a.ts")), true);
        Action endVariance = tr.Push(Phase.CheckTypes, "getVariancesWorker", Args(("checkerId", 0), ("id", 1)), true);
        endVariance();
        endCheck();

        Assert.Null(tr.StopTracing());

        List<traceEvent> events = ReadEvents(fsys);

        traceEvent aBegin = findEvent(events, "B", "createSourceFile", "path", "/a.ts");
        traceEvent aEnd = findEvent(events, "E", "createSourceFile", "path", "/a.ts");
        traceEvent bBegin = findEvent(events, "B", "createSourceFile", "path", "/b.ts");
        traceEvent bEnd = findEvent(events, "E", "createSourceFile", "path", "/b.ts");
        Assert.Equal(aBegin.TID, aEnd.TID);
        Assert.Equal(bBegin.TID, bEnd.TID);
        Assert.NotEqual(aBegin.TID, bBegin.TID);
        assertThreadName(events, aBegin.TID, "file:/a.ts");
        assertThreadName(events, bBegin.TID, "file:/b.ts");

        traceEvent checkBegin = findEvent(events, "B", "checkSourceFile", "path", "/a.ts");
        traceEvent varianceBegin = findEvent(events, "B", "getVariancesWorker", "id", 1.0);
        Assert.Equal(checkBegin.TID, varianceBegin.TID);
        assertThreadName(events, checkBegin.TID, "checker:0");

        assertDurationEventsAreWellNestedByThread(events);
    }

    [Fact]
    public void TestThreadIDsAreStableAcrossFirstSeenOrder()
    {
        Dictionary<string, int> first = traceThreadIDsForPaths(["/a.ts", "/b.ts"]);
        Dictionary<string, int> second = traceThreadIDsForPaths(["/b.ts", "/a.ts"]);

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("emitJsFileOrBundle", "jsFilePath", ".js")]
    [InlineData("emitDeclarationFileOrBundle", "declarationFilePath", ".d.ts")]
    public void TestTypedEmitPathsUseFileThreads(string name, string key, string ext)
    {
        IFS fsys = NewFS();
        Tracing tr = Start(fsys);

        string a = "/a" + ext;
        string b = "/b" + ext;
        RootedFilePath aPath = TsPathUtil.RootedFilePathFromAbsolute(a);
        RootedFilePath bPath = TsPathUtil.RootedFilePathFromAbsolute(b);
        Action endA = tr.Push(Phase.Emit, name, Args((key, aPath)), true);
        Action endB = tr.Push(Phase.Emit, name, Args((key, bPath)), true);
        endA();
        endB();
        tr.Instant(Phase.Emit, "stringPath", Args(("path", a)));
        tr.Instant(Phase.Emit, "emptyPath", Args(("path", default(RootedFilePath)), (key, aPath)));
        tr.Instant(Phase.Emit, "noPath", null);
        Assert.Null(tr.StopTracing());

        List<traceEvent> events = ReadEvents(fsys);

        traceEvent aBegin = findEvent(events, "B", name, key, a);
        traceEvent aEnd = findEvent(events, "E", name, key, a);
        traceEvent bBegin = findEvent(events, "B", name, key, b);
        traceEvent bEnd = findEvent(events, "E", name, key, b);
        Assert.Equal(aBegin.TID, aEnd.TID);
        Assert.Equal(bBegin.TID, bEnd.TID);
        Assert.NotEqual(aBegin.TID, bBegin.TID);
        assertThreadName(events, aBegin.TID, "file:" + a);
        assertThreadName(events, bBegin.TID, "file:" + b);
        Assert.Equal(aBegin.TID, findEvent(events, "I", "stringPath", "path", a).TID);
        Assert.Equal(aBegin.TID, findEvent(events, "I", "emptyPath", "path", "").TID);
        traceEvent noPath = findEvent(events, "I", "noPath", "", null);
        Assert.NotEqual(aBegin.TID, noPath.TID);
        assertThreadName(events, noPath.TID, "Main");
        assertDurationEventsAreWellNestedByThread(events);
    }

    private static Dictionary<string, int> traceThreadIDsForPaths(string[] paths)
    {
        IFS fsys = NewFS();
        Tracing tr = Start(fsys);

        foreach (string path in paths)
        {
            Action end = tr.Push(Phase.Parse, "createSourceFile", Args(("path", path)), true);
            end();
        }

        Assert.Null(tr.StopTracing());

        List<traceEvent> events = ReadEvents(fsys);

        var threadIDs = new Dictionary<string, int>();
        foreach (string path in paths)
        {
            threadIDs[path] = findEvent(events, "B", "createSourceFile", "path", path).TID;
        }
        return threadIDs;
    }

    // Go compares event.Args[argName] == argValue (interface equality; a missing key is nil).
    private static traceEvent findEvent(List<traceEvent> events, string phase, string name, string argName, object argValue)
    {
        foreach (traceEvent @event in events)
        {
            object value = null;
            @event.Args?.TryGetValue(argName, out value);
            if (@event.PH == phase && @event.Name == name && Equals(value, argValue))
            {
                return @event;
            }
        }
        Assert.Fail("failed to find " + phase + " event \"" + name + "\" with " + argName + "=" + argValue);
        return default;
    }

    private static void assertThreadName(List<traceEvent> events, int tid, string name)
    {
        foreach (traceEvent @event in events)
        {
            object value = null;
            @event.Args?.TryGetValue("name", out value);
            if (@event.PH == "M" && @event.Name == "thread_name" && @event.TID == tid && Equals(value, name))
            {
                return;
            }
        }
        Assert.Fail("failed to find thread_name metadata for thread " + tid + " named \"" + name + "\"");
    }

    private static void assertDurationEventsAreWellNestedByThread(List<traceEvent> events)
    {
        var stacks = new Dictionary<int, List<traceEvent>>();
        foreach (traceEvent @event in events)
        {
            switch (@event.PH)
            {
                case "B":
                    if (!stacks.TryGetValue(@event.TID, out var list))
                    {
                        stacks[@event.TID] = list = [];
                    }
                    list.Add(@event);
                    break;
                case "E":
                    stacks.TryGetValue(@event.TID, out var stack);
                    Assert.True(stack is { Count: > 0 }, "unmatched end event \"" + @event.Name + "\" on thread " + @event.TID);
                    traceEvent begin = stack[^1];
                    Assert.Equal(begin.Cat, @event.Cat);
                    Assert.Equal(begin.Name, @event.Name);
                    stack.RemoveAt(stack.Count - 1);
                    break;
            }
        }

        foreach (var (tid, stack) in stacks)
        {
            Assert.True(stack.Count == 0, "thread " + tid + " has " + stack.Count + " unterminated events");
        }
    }
}
