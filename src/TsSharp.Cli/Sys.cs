// Ported from TypeScript v7.1.2: tsc/cmd/tsc/sys.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Execute.Tsc;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.OsVfs;

namespace TsSharp.Cli;

/// <summary>Go: <c>main.osSys</c>.</summary>
internal sealed class OsSys : ISystem
{
    private readonly TextWriter writer;
    private readonly IFS fs;
    private readonly RootedDirectoryPath defaultLibraryPath;
    private readonly RootedDirectoryPath cwd;
    private readonly long start;

    private OsSys(TextWriter writer, IFS fs, RootedDirectoryPath defaultLibraryPath, RootedDirectoryPath cwd)
    {
        this.writer = writer;
        this.fs = fs;
        this.defaultLibraryPath = defaultLibraryPath;
        this.cwd = cwd;
        start = Stopwatch.GetTimestamp();
    }

    public TimeSpan SinceStart() => Stopwatch.GetElapsedTime(start);

    public DateTime Now() => DateTime.UtcNow;

    public IFS FS() => fs;

    public RootedDirectoryPath DefaultLibraryPath() => defaultLibraryPath;

    public RootedDirectoryPath GetCurrentDirectory() => cwd;

    public TextWriter Writer() => writer;

    public TextWriter ErrorWriter() => Console.Error;

    public bool WriteOutputIsTTY() => !Console.IsOutputRedirected;

    public int GetWidthOfTerminal()
    {
        // Go: term.GetSize(stdout) — 0 when stdout is not a terminal.
        if (Console.IsOutputRedirected)
        {
            return 0;
        }
        try
        {
            return Console.WindowWidth;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (PlatformNotSupportedException)
        {
            return 0;
        }
    }

    public (string value, bool ok) GetEnvironmentVariable(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return value is null ? ("", false) : (value, true);
    }

    public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) => spawnProcess(command, dir, stderr);

    /// <summary>
    /// spawnProcess launches a process and adapts its stdio to an io.ReadWriteCloser (Read is its stdout, Write is its
    /// stdin).
    /// </summary>
    internal static (IGoReadWriteCloser rwc, Exception err) spawnProcess(string[] command, string dir, IGoWriter stderr)
    {
        (string file, Exception? notFound) = ExecutablePath.Find(command[0], dir);
        if (notFound is not null) return (null!, notFound);
        var startInfo = new ProcessStartInfo(file)
        {
            WorkingDirectory = dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        for (int i = 1; i < command.Length; i++)
        {
            startInfo.ArgumentList.Add(command[i]);
        }
        Process process;
        try
        {
            process = Process.Start(startInfo)!;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (null!, e);
        }
        // Go: cmd.Stderr = stderr (copied by a goroutine).
        var stderrCopy = new Thread(() =>
        {
            var buffer = new byte[4096];
            var source = process.StandardError.BaseStream;
            try
            {
                int n;
                while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    stderr?.Write(buffer.AsSpan(0, n));
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
            }
        })
        { IsBackground = true };
        stderrCopy.Start();
        return (new childProcess(process), null!);
    }

    internal void Flush() => writer.Flush();

    internal static OsSys NewSystem()
    {
        string cwdText;
        try
        {
            cwdText = Directory.GetCurrentDirectory();
        }
        catch (Exception e)
        {
            Console.Error.Write("Error getting current directory: " + e.Message + "\n");
            Environment.Exit((int)ExitStatus.InvalidProject_OutputsSkipped);
            throw;
        }

        // Go writes straight to os.Stdout (UTF-8, no translation); buffer it and flush on exit (and, in watch mode,
        // whenever the watch loop waits for changes). Synchronized: --watch writes from the file watcher's threads too.
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 1 << 16) { AutoFlush = false, NewLine = "\n" };
        return new OsSys(
            TextWriter.Synchronized(stdout),
            BundledUtil.WrapFS(OsVfsUtil.FS()),
            BundledUtil.LibDirectoryPath(),
            TsPathUtil.RootedDirectoryPathFromAbsolute(cwdText));
    }
}

/// <summary>
/// Go: <c>main.childProcess</c> — adapts a spawned process's stdout (read) and stdin (write) into one
/// io.ReadWriteCloser. Close kills and reaps the process.
/// </summary>
internal sealed class childProcess(Process process) : IGoReadWriteCloser, processExitState
{
    private readonly StreamReadWriteCloser stdio = new(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);

    public (int n, Exception? err) Read(Span<byte> b) => stdio.Read(b);

    public (int n, Exception? err) Write(ReadOnlySpan<byte> b) => stdio.Write(b);

    public (int code, bool exited) ExitCode()
    {
        try
        {
            return process.HasExited ? (process.ExitCode, true) : (0, false);
        }
        catch (InvalidOperationException)
        {
            return (0, false);
        }
    }

    public Exception? Close()
    {
        _ = stdio.Close();
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
            // Go: cmd.WaitDelay = time.Second; an exit error or the wait delay is not an error.
            process.WaitForExit(1000);
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
        return null!;
    }
}
