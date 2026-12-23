// Ported from TypeScript v7.1.2: tsc/internal/lsp/progress_test.go (without the two tests of its goroutine's end)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.DiagnosticMessages;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using Xunit;

namespace TsSharp.Tests.Lsp;

public sealed class ProgressTests
{
    private readonly record struct ProgressCall(string Method, string Token, string Title = "", string Message = "");

    private sealed class FakeProgressReporter : IProgressReporter
    {
        internal readonly List<ProgressCall> Calls = [];

        public string Title => Diagnostics.Loading.Localize(default);

        public void CreateWorkDoneProgress(string token) => Calls.Add(new("create", token));

        public void SendProgress(string token, WorkDoneProgressBeginOrReportOrEnd value) => Calls.Add(value switch
        {
            { Begin: { } begin } => new("begin", token, begin.Title, begin.Message ?? ""),
            { Report: { } report } => new("report", token, Message: report.Message ?? ""),
            _ => new("end", token),
        });
    }

    private readonly FakeProgressReporter _reporter = new();
    private readonly ManualTime _time = new();

    private ProjectLoadingProgress NewProgress(int milliseconds) => new(_reporter, TimeSpan.FromMilliseconds(milliseconds), _time);

    private void Sleep(int milliseconds) => _time.Advance(TimeSpan.FromMilliseconds(milliseconds));

    private string Methods => string.Join(' ', _reporter.Calls.ConvertAll(static call => call.Method));

    [Fact]
    public void StartFinishBeforeDelay()
    {
        ProjectLoadingProgress p = NewProgress(500);
        p.Start("myProject");
        // Finish before the delay fires — no UI should appear.
        p.Finish("myProject");
        // Advance time past the delay to ensure no progress is sent.
        Sleep(600);
        Assert.Empty(_reporter.Calls);
    }

    [Fact]
    public void ShowsAfterDelay()
    {
        ProjectLoadingProgress p = NewProgress(500);
        p.Start("myProject");
        Sleep(499);
        Assert.Empty(_reporter.Calls);
        Sleep(1);
        Assert.Equal("create begin", Methods);
        Assert.Equal("Loading", _reporter.Calls[1].Title);
        p.Finish("myProject");
        Assert.Equal("create begin end", Methods);
    }

    [Fact]
    public void ReportsMultipleOperations()
    {
        ProjectLoadingProgress p = NewProgress(100);
        p.Start("projA");
        p.Start("projB");
        Sleep(100);
        Assert.Equal("create begin", Methods);
        Assert.Equal("projA", _reporter.Calls[1].Message);
        // Finish one — should send a report with the remaining operation.
        p.Finish("projA");
        Assert.Equal("create begin report", Methods);
        Assert.Equal("projB", _reporter.Calls[2].Message);
        p.Finish("projB");
        Assert.Equal("create begin report end", Methods);
    }

    [Fact]
    public void RefCounting()
    {
        ProjectLoadingProgress p = NewProgress(100);
        // Start the same operation twice (ref count = 2).
        p.Start("proj");
        p.Start("proj");
        Sleep(100);
        p.Finish("proj");
        Assert.DoesNotContain("end", Methods);
        p.Finish("proj");
        Assert.EndsWith("end", Methods);
    }

    [Fact]
    public void NewTokenAfterEnd()
    {
        ProjectLoadingProgress p = NewProgress(100);
        p.Start("proj");
        Sleep(100);
        p.Finish("proj");
        p.Start("proj2");
        Sleep(100);
        p.Finish("proj2");
        Assert.Equal("create begin end create begin end", Methods);
        Assert.NotEqual(_reporter.Calls[0].Token, _reporter.Calls[3].Token);
    }

    [Fact]
    public void StartBeforeDelayThenMoreAfterDelay()
    {
        ProjectLoadingProgress p = NewProgress(200);
        p.Start("projA");
        Sleep(200);
        // Start another operation after delay — should send a report immediately.
        p.Start("projB");
        Assert.Equal("create begin report", Methods);
    }

    [Fact]
    public void FinishWithNoActiveToken()
    {
        NewProgress(100).Finish("proj");
        Assert.Empty(_reporter.Calls);
    }

    [Fact]
    public void ZeroDelay()
    {
        ProjectLoadingProgress p = NewProgress(0);
        // With zero delay, progress should begin immediately.
        p.Start(Diagnostics.Project_0.Localize(default, "proj"));
        Assert.Equal("create begin", Methods);
        Assert.Equal("Project 'proj'", _reporter.Calls[1].Message);
        p.Finish("Project 'proj'");
        Assert.Equal("create begin end", Methods);
    }

    /// <summary>The time of the first load must not count for the second.</summary>
    [Fact]
    public void TheDelayBeginsAgain()
    {
        ProjectLoadingProgress p = NewProgress(100);
        p.Start("a");
        Sleep(90);
        p.Finish("a");
        p.Start("b");
        Sleep(90);
        Assert.Empty(_reporter.Calls);
        Sleep(10);
        Assert.Equal("create begin", Methods);
    }
}
