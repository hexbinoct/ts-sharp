using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using TsSharp.Baselines.Harness;

namespace TsSharp.Fourslash;

/// <summary>Thrown by <see cref="T.Fatal"/> (Go: <c>runtime.Goexit</c>); the failure is already recorded.</summary>
internal sealed class TestAborted : Exception;

/// <summary>
/// The part of Go's <c>*testing.T</c> that the fourslash harness and tests use. Subtests run at once and in order.
/// </summary>
internal sealed class T
{
    private readonly T? _parent;
    private readonly string _name;
    private readonly List<string> _failures = [];
    private string? _skipped;
    private string? _notImplemented;

    /// <summary>The upstream file of the test.</summary>
    internal string File { get; }

    internal T(string name, string file) => (_name, File) = (name, file);

    private T(T parent, string name)
    {
        _parent = parent;
        _name = parent._name + "/" + name.Replace(' ', '_');
        File = parent.File;
    }

    internal string Name() => _name;

    /// <summary>The failures of the test and its subtests.</summary>
    internal IReadOnlyList<string> Failures => _failures;

    internal string? Skipped => _skipped;

    /// <summary>What the test needed and is not ported yet: the first thing that was missing.</summary>
    internal string? NotImplemented => _notImplemented;

    /// <summary>The test ended early, so that comparing its baselines would only repeat the reason.</summary>
    internal bool IsAborted { get; private set; }

    internal void Error(string message)
    {
        _failures.Add(message);
        _parent?.Error($"{_name}: {message}");
    }

    [DoesNotReturn]
    internal void Fatal(string message)
    {
        Error(message);
        IsAborted = true;
        throw new TestAborted();
    }

    [DoesNotReturn]
    internal void Fatalf(string format, params object?[] args) => Fatal(Fmt.Sprintf(format, args));

    [DoesNotReturn]
    internal void Skip(string reason) => throw new HarnessSkip(reason);

    internal void Run(string name, Action<T> test) => new T(this, name).Execute(test);

    internal void Execute(Action<T> test)
    {
        try
        {
            test(this);
        }
        catch (Exception e) when (record(e))
        {
        }
    }

    /// <summary>
    /// Records why the test ends. This is called as an exception filter, so before any Dispose of the test runs:
    /// FourslashTest.Dispose must know that the test was aborted.
    /// </summary>
    private bool record(Exception e)
    {
        IsAborted = true;
        switch (e)
        {
            case TestAborted:
                break;
            case HarnessSkip:
                _skipped = e.Message;
                break;
            case NotImplementedException:
                for (T? t = this; t is not null; t = t._parent) t._notImplemented ??= e.Message;
                break;
            case HarnessFatal:
                Error(e.Message);
                break;
            default:
                Error("crash: " + e);
                break;
        }
        return true;
    }
}
