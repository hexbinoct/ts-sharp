// Ported from TypeScript v7.1.2: tsc/cmd/tsc/lsp.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Lsp;
using TsSharp.Projects.Ata;
using TsSharp.TsPath;
using TsSharp.Vfs.OsVfs;

namespace TsSharp.Cli;

internal static class LspCommand
{
    private const string Usage =
        """
        Usage of lsp:
          -clientProcessId int
            	use the given PID for the parent process watchdog
          -pipe string
            	use named pipe for communication
          -pprofDir string
            	Generate pprof CPU/memory profiles to the given directory.
          -socket string
            	use socket for communication
          -stdio
            	use stdio for communication

        """;

    internal static int Run(Context ctx, ReadOnlySpan<string> args)
    {
        if (ParseFlags(args, out bool stdio, out string pprofDir, out int clientProcessID) is { } flagErr)
        {
            Console.Error.Write((flagErr == "" ? "" : flagErr + "\n") + Usage);
            return 2;
        }
        if (!stdio)
        {
            Console.Error.Write("only stdio is supported\n");
            return 1;
        }
        // DIVERGENCE: Go writes profiles for its own tools.
        if (pprofDir != "") Console.Error.Write("pprofDir is ignored: this server cannot write pprof profiles\n");

        (ctx, Action stop) = Context.WithCancel(ctx);
        var stdinAndStdout = new StreamReadWriteCloser(Console.OpenStandardInput(), Console.OpenStandardOutput());
        Action<int>? watchParent = parentProcessID => WatchParent(parentProcessID, stop);
        if (clientProcessID > 0)
        {
            WatchParent(clientProcessID, stop);
            watchParent = null;
        }
        var server = new Server(new ServerOptions
        {
            In = stdinAndStdout,
            Out = stdinAndStdout,
            Err = Console.Error,
            Cwd = TsPathUtil.RootedDirectoryPathFromAbsolute(Directory.GetCurrentDirectory()),
            FS = BundledUtil.WrapFS(OsVfsUtil.FS()),
            TypingsLocation = OsVfsUtil.GetGlobalTypingsCacheLocation(),
            NpmExecutor = new Npm(),
            Spawner = new SpawnerFunc(OsSys.spawnProcess),
            ProgressDelay = TimeSpan.FromMilliseconds(250),
            SetParentProcessID = watchParent,
            TrimsHeap = true,
        });
        Exception? err = server.Run(ctx);
        stop();
        if (err is null) return 0;
        Console.Error.Write(err.Message + "\n");
        return 1;
    }

    /// <summary>Go: <c>getNpmInstall</c>.</summary>
    private sealed class Npm : NpmExecutor
    {
        public async Task<(string output, Exception? err)> NpmInstall(Context ctx, RootedDirectoryPath cwd, string[] args)
        {
            (string file, Exception? notFound) = ExecutablePath.Find("npm", cwd.AsString());
            if (notFound is not null) return ("", notFound);
            var startInfo = new ProcessStartInfo(file, args)
            {
                WorkingDirectory = cwd.AsString(),
                // Otherwise npm could read the messages of the client.
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            try
            {
                using Process process = Process.Start(startInfo)!;
                process.StandardInput.Close();
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> errors = process.StandardError.ReadToEndAsync();
                try
                {
                    await process.WaitForExitAsync(ctx.CancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(entireProcessTree: true);
                    return ("", ctx.Err());
                }
                await errors.ConfigureAwait(false);
                return (await output.ConfigureAwait(false), process.ExitCode == 0 ? null : GoErrors.New("exit status " + process.ExitCode));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return ("", e);
            }
        }
    }

    /// <summary>Go's <c>flag</c> package. Returns what to say about bad flags ("" for a request for help), or null.</summary>
    internal static string? ParseFlags(ReadOnlySpan<string> args, out bool stdio, out string pprofDir, out int clientProcessID)
    {
        stdio = false;
        pprofDir = "";
        clientProcessID = 0;
        while (args is [['-', _, ..] arg, .. var rest] && arg != "--")
        {
            args = rest;
            string name = arg.StartsWith("--", StringComparison.Ordinal) ? arg[2..] : arg[1..];
            if (name[0] is '-' or '=') return "bad flag syntax: " + arg;
            string? value = null;
            if (name.IndexOf('=') is > 0 and var equals) (name, value) = (name[..equals], name[(equals + 1)..]);
            switch (name)
            {
                case "help" or "h":
                    return "";
                case "stdio":
                    switch (value)
                    {
                        case null or "1" or "t" or "T" or "TRUE" or "true" or "True":
                            stdio = true;
                            break;
                        case "0" or "f" or "F" or "FALSE" or "false" or "False":
                            stdio = false;
                            break;
                        default:
                            return $"invalid boolean value \"{value}\" for -stdio: parse error";
                    }
                    break;
                case "pprofDir" or "pipe" or "socket" or "clientProcessId":
                    if (value is null)
                    {
                        if (args.IsEmpty) return "flag needs an argument: -" + name;
                        value = args[0];
                        args = args[1..];
                    }
                    if (name == "pprofDir") pprofDir = value;
                    else if (name == "clientProcessId" && !int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out clientProcessID))
                    {
                        return $"invalid value \"{value}\" for flag -clientProcessId: parse error";
                    }
                    break;
                default:
                    return "flag provided but not defined: -" + name;
            }
        }
        return null;
    }

    /// <summary>
    /// Go: <c>startParentProcessWatchdog</c>. Ends the server if the parent dies. This prevents orphaned language
    /// server processes when the editor crashes or is killed.
    /// </summary>
    private static void WatchParent(int parentProcessID, Action stop)
    {
        if (parentProcessID <= 0) return;
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            if (IsAlive(parentProcessID)) return;
            timer!.Dispose();
            Console.Error.Write($"Parent process {parentProcessID} has exited, shutting down.\n");
            stop();
        });
        timer.Change(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private static bool IsAlive(int processID)
    {
        try
        {
            using Process process = Process.GetProcessById(processID);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception)
        {
            // It exists, but is not ours.
            return true;
        }
    }
}
