// Go's errors package and the error-wrapping behaviour of fmt.Errorf("%w"), as the ported ipc / jsonrpc /
// contentmapper packages use them. Go errors are C# Exception values (returned, not thrown).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;

namespace TsSharp.Core;

/// <summary>Go: <c>errors.errorString</c> (<c>errors.New</c>).</summary>
public sealed class GoErrorString(string message) : Exception(message);

/// <summary>Go: <c>fmt.wrapError</c> / <c>fmt.wrapErrors</c> — an error message that wraps one or more errors.</summary>
public sealed class WrappedError : Exception
{
    private readonly Exception?[] _wrapped;

    public WrappedError(string message, params ReadOnlySpan<Exception?> wrapped)
        : base(message, wrapped.Length == 1 ? wrapped[0] : null)
    {
        _wrapped = wrapped.ToArray();
    }

    /// <summary>Go: <c>Unwrap() []error</c>.</summary>
    public ReadOnlySpan<Exception?> Unwrap() => _wrapped;
}

/// <summary>Go: <c>errors.joinError</c>.</summary>
public sealed class JoinError : Exception
{
    private readonly Exception[] _errs;

    internal JoinError(Exception[] errs) : base(JoinMessages(errs))
    {
        _errs = errs;
    }

    private static string JoinMessages(Exception[] errs)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < errs.Length; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }
            sb.Append(errs[i].Message);
        }
        return sb.ToString();
    }

    /// <summary>Go: <c>Unwrap() []error</c>.</summary>
    public ReadOnlySpan<Exception> Unwrap() => _errs;
}

/// <summary>Package-level functions of Go's errors package.</summary>
public static class GoErrors
{
    /// <summary>Go: <c>errors.New</c>.</summary>
    public static Exception New(string message) => new GoErrorString(message);

    /// <summary>
    /// Go: <c>fmt.Errorf</c> with <c>%w</c> verbs: <paramref name="message"/> is the formatted text and
    /// <paramref name="wrapped"/> the <c>%w</c> operands, in order.
    /// </summary>
    public static Exception Errorf(string message, params ReadOnlySpan<Exception?> wrapped) =>
        wrapped.Length == 0 ? new GoErrorString(message) : new WrappedError(message, wrapped);

    /// <summary>Go: <c>errors.Join</c> — null if every error is null.</summary>
    public static Exception? Join(params ReadOnlySpan<Exception?> errs)
    {
        int n = 0;
        foreach (Exception? err in errs)
        {
            if (err is not null)
            {
                n++;
            }
        }
        if (n == 0)
        {
            return null;
        }
        var list = new Exception[n];
        int i = 0;
        foreach (Exception? err in errs)
        {
            if (err is not null)
            {
                list[i++] = err;
            }
        }
        return new JoinError(list);
    }

    /// <summary>Go: <c>errors.Is</c> (identity of sentinel errors through the wrap tree).</summary>
    public static bool Is(Exception? err, Exception target)
    {
        if (err is null)
        {
            return false;
        }
        if (ReferenceEquals(err, target))
        {
            return true;
        }
        switch (err)
        {
            case JoinError join:
                foreach (Exception e in join.Unwrap())
                {
                    if (Is(e, target))
                    {
                        return true;
                    }
                }
                return false;
            case WrappedError wrap:
                foreach (Exception? e in wrap.Unwrap())
                {
                    if (Is(e, target))
                    {
                        return true;
                    }
                }
                return false;
            case AggregateException aggregate:
                foreach (Exception e in aggregate.InnerExceptions)
                {
                    if (Is(e, target))
                    {
                        return true;
                    }
                }
                return false;
            default:
                return Is(err.InnerException, target);
        }
    }

    /// <summary>Go: <c>errors.AsType[T]</c> — the first error in the wrap tree of type <typeparamref name="T"/>.</summary>
    public static (T? value, bool ok) AsType<T>(Exception? err) where T : Exception
    {
        if (err is null)
        {
            return (null, false);
        }
        if (err is T t)
        {
            return (t, true);
        }
        switch (err)
        {
            case JoinError join:
                foreach (Exception e in join.Unwrap())
                {
                    var (value, ok) = AsType<T>(e);
                    if (ok)
                    {
                        return (value, true);
                    }
                }
                return (null, false);
            case WrappedError wrap:
                foreach (Exception? e in wrap.Unwrap())
                {
                    var (value, ok) = AsType<T>(e);
                    if (ok)
                    {
                        return (value, true);
                    }
                }
                return (null, false);
            default:
                return AsType<T>(err.InnerException);
        }
    }

    /// <summary>Go: <c>err.Error()</c>, or Go's <c>%v</c> of a nil error.</summary>
    public static string Error(Exception? err) => err is null ? "<nil>" : err.Message;
}
