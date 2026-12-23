// Ported from TypeScript v7.1.2: tsc/internal/lsp/progress.go (redesigned)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Lsp;

/// <summary>
/// progressReporter abstracts the LSP transport operations needed by
/// projectLoadingProgress so the progress logic can be tested without a
/// full Server instance. No method may wait: they are called under a lock.
/// </summary>
internal interface IProgressReporter
{
    /// <summary>The text "Loading".</summary>
    string Title { get; }

    /// <summary>createWorkDoneProgress asks the client to create a progress token.</summary>
    void CreateWorkDoneProgress(string token);

    /// <summary>sendProgress sends a $/progress notification.</summary>
    void SendProgress(string token, WorkDoneProgressBeginOrReportOrEnd value);
}

/// <summary>
/// projectLoadingProgress manages LSP WorkDoneProgress indicators for
/// long-running operations. It maintains a ref-counted list of active operations,
/// and sends progress messages in order.
///
/// To avoid flickering on fast operations, the indicator is not shown
/// until the delay has elapsed since the first start event. If all
/// operations complete before then, no progress UI is displayed.
/// </summary>
/// <remarks>Go has a goroutine and a channel for this. The state needs no more than a lock and a timer.</remarks>
internal sealed class ProjectLoadingProgress : IDisposable
{
    private readonly IProgressReporter _reporter;
    private readonly TimeSpan _delay;
    private readonly ITimer _timer;
    private readonly Lock _lock = new();

    /// <summary>What is loading, and how often, in the order in which it began.</summary>
    private readonly List<(string text, int count)> _loading = [];

    /// <summary>Null if no progress is active.</summary>
    private string? _token;
    private int _tokenID;

    /// <summary>Whether the delay is over, and the client knows <see cref="_token"/>.</summary>
    private bool _isShown;

    /// <summary>A timer that has fired cannot be stopped any more: it must not end the delay of the next token.</summary>
    private long _dueTimestamp;
    private readonly TimeProvider _time;

    public ProjectLoadingProgress(IProgressReporter reporter, TimeSpan delay, TimeProvider time)
    {
        _reporter = reporter;
        _delay = delay;
        _time = time;
        _timer = time.CreateTimer(static progress => ((ProjectLoadingProgress)progress!).DelayIsOver(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Start(string text)
    {
        lock (_lock)
        {
            int index = _loading.FindIndex(entry => entry.text == text);
            if (index < 0) _loading.Add((text, 1));
            else _loading[index] = (text, _loading[index].count + 1);
            if (_token is null)
            {
                _token = "typescript-loading-" + ++_tokenID;
                _isShown = false;
                if (_delay > TimeSpan.Zero)
                {
                    _dueTimestamp = _time.GetTimestamp() + (long)(_delay.TotalSeconds * _time.TimestampFrequency);
                    _timer.Change(_delay, Timeout.InfiniteTimeSpan);
                    return;
                }
                Show(text);
            }
            else if (_isShown) Report(text);
        }
    }

    public void Finish(string text)
    {
        lock (_lock)
        {
            int index = _loading.FindIndex(entry => entry.text == text);
            if (index >= 0)
            {
                if (_loading[index].count <= 1) _loading.RemoveAt(index);
                else _loading[index] = (text, _loading[index].count - 1);
            }
            if (_token is null) return;
            if (_loading.Count == 0)
            {
                if (_isShown) _reporter.SendProgress(_token, new WorkDoneProgressEnd());
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _token = null;
                _isShown = false;
            }
            else if (_isShown) Report(_loading[0].text);
        }
    }

    private void DelayIsOver()
    {
        lock (_lock)
        {
            if (_token is null || _isShown) return;
            TimeSpan left = _time.GetElapsedTime(_time.GetTimestamp(), _dueTimestamp);
            // A few milliseconds do not matter; timers are not exact.
            if (left > TimeSpan.FromMilliseconds(20)) _timer.Change(left, Timeout.InfiniteTimeSpan);
            else Show(_loading[0].text);
        }
    }

    private void Show(string text)
    {
        _isShown = true;
        _reporter.CreateWorkDoneProgress(_token!);
        _reporter.SendProgress(_token!, new WorkDoneProgressBegin { Title = _reporter.Title, Message = text });
    }

    private void Report(string text) => _reporter.SendProgress(_token!, new WorkDoneProgressReport { Message = text });

    public void Dispose() => _timer.Dispose();
}
