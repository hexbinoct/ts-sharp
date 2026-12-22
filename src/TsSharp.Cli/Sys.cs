// Ported from TypeScript v7.1.2: tsc/cmd/tsc/sys.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TsSharp.Bundled;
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

    public DateTime Now() => DateTime.Now;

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

    public (Stream stream, Exception err) Spawn(string[] command, string dir, TextWriter stderr) => spawnProcess(command, dir, stderr);

    /// <summary>
    /// spawnProcess launches a process and adapts its stdio to a duplex stream (Read is its stdout, Write is its stdin).
    /// </summary>
    private static (Stream stream, Exception err) spawnProcess(string[] command, string dir, TextWriter stderr)
    {
        var startInfo = new ProcessStartInfo(command[0])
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
        try
        {
            var process = Process.Start(startInfo)!;
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    lock (stderr)
                    {
                        stderr.Write(e.Data + "\n");
                    }
                }
            };
            process.BeginErrorReadLine();
            return (new ChildProcessStream(process), null!);
        }
        catch (Exception e)
        {
            return (null!, e);
        }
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

        // Go writes straight to os.Stdout (UTF-8, no translation); buffer it and flush on exit.
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 1 << 16) { AutoFlush = false, NewLine = "\n" };
        return new OsSys(
            stdout,
            BundledUtil.WrapFS(OsVfsUtil.FS()),
            BundledUtil.LibDirectoryPath(),
            TsPathUtil.RootedDirectoryPathFromAbsolute(cwdText));
    }
}

/// <summary>Go: <c>main.childProcess</c> — a spawned process's stdout (read) and stdin (write) as one stream.</summary>
internal sealed class ChildProcessStream(Process process) : Stream
{
    private readonly Stream stdout = process.StandardOutput.BaseStream;
    private readonly Stream stdin = process.StandardInput.BaseStream;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => stdout.Read(buffer, offset, count);

    public override void Write(byte[] buffer, int offset, int count)
    {
        stdin.Write(buffer, offset, count);
        stdin.Flush();
    }

    public override void Flush() => stdin.Flush();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                stdin.Dispose();
                if (!process.HasExited)
                {
                    process.Kill();
                }
                process.WaitForExit(1000);
            }
            catch (InvalidOperationException)
            {
            }
            process.Dispose();
        }
        base.Dispose(disposing);
    }
}
