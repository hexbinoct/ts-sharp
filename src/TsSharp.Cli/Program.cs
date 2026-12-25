// Ported from TypeScript v7.1.2: tsc/cmd/tsc/main.go, platform.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using TsSharp.Core;
using TsSharp.Execute;

namespace TsSharp.Cli;

public static partial class Program
{
    /// <summary>
    /// Go grows goroutine stacks on demand (up to 1 GB); the checker and emitter recurse deeply on large inputs, so the
    /// command runs on a thread with a large fixed stack (as the baseline runner's workers do).
    /// </summary>
    private const int MainThreadStackSize = 256 * 1024 * 1024;

    public static int Main(string[] args) => runMain(args);

    private static int runMain(string[] args)
    {
        CoreUtil.ApplyDebugStackLimit();
        // For a process that ends before it would have to collect.
        if (args is not ["--lsp" or "--api", ..]) BatchHeap.Enable();
        GcExperiment.Start();
        try
        {
            return runWithSignals(ctx => run(ctx, args));
        }
        finally
        {
            GcExperiment.Finish();
        }
    }

    /// <summary>
    /// The first signal requests cancellation and waits for the command's cleanup.
    /// A second signal terminates without waiting.
    /// </summary>
    private static int runWithSignals(Func<Context, int> run)
    {
        using var cts = new CancellationTokenSource();
        var ctx = Context.WithCancellation(Context.Background, cts.Token);
        int interrupted = 0;
        void onSignal(PosixSignalContext signalContext)
        {
            signalContext.Cancel = true;
            if (Interlocked.Exchange(ref interrupted, signalNumber(signalContext.Signal)) != 0)
            {
                exitWithSignal(signalContext.Signal);
            }
            cts.Cancel();
        }
        // Go: signal.Notify re-enables SIGINT when the process was started with it ignored (a background job of a
        // non-interactive shell); .NET keeps an inherited SIG_IGN, so restore the default disposition first.
        if (!OperatingSystem.IsWindows())
        {
            resetSignalToDefault(signalNumber(PosixSignal.SIGINT));
        }
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, onSignal);
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, onSignal);

        int status = 0;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                status = run(ctx);
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, MainThreadStackSize);
        thread.Start();
        thread.Join();
        if (failure is NotImplementedException notImplemented)
        {
            // A code path another lane has not ported yet (--build, --watch, content mappers, tracing, ...).
            Console.Error.Write("error: not implemented: " + notImplemented.Message + "\n");
            return (int)TsSharp.Execute.Tsc.ExitStatus.NotImplemented;
        }
        if (failure != null)
        {
            // Go: an unrecovered panic prints the value and stack and exits with status 2.
            Console.Error.Write("panic: " + failure + "\n");
            return 2;
        }
        int signal = Volatile.Read(ref interrupted);
        if (signal != 0)
        {
            // Go: osutil.ExitWithSignal — the conventional exit status of a process killed by a signal.
            return 128 + signal;
        }
        return status;
    }

    private static int signalNumber(PosixSignal signal) => signal switch
    {
        PosixSignal.SIGINT => 2,
        PosixSignal.SIGTERM => 15,
        _ => 1,
    };

    private static void exitWithSignal(PosixSignal signal) => Environment.Exit(128 + signalNumber(signal));

    [LibraryImport("libc", EntryPoint = "signal")]
    private static partial nint posixSignal(int signum, nint handler);

    private static void resetSignalToDefault(int signum) => posixSignal(signum, 0 /* SIG_DFL */);

    private static int run(Context ctx, string[] args)
    {
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "--lsp":
                    return LspCommand.Run(ctx, args.AsSpan(1));
                case "--api":
                    return ApiCommand.Run(ctx, args.AsSpan(1));
            }
        }
        var sys = OsSys.NewSystem();
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, args, null);
            return (int)result.Status;
        }
        finally
        {
            sys.Flush();
        }
    }
}
