// The rules of os/exec (LookPath, Cmd.Dir) of Go, which tsc/cmd/tsc of TypeScript v7.1.2 starts programs with.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;

namespace TsSharp.Core;

/// <summary>
/// Finds the file of a program to start. Never give <c>Process.Start</c> a bare name: it looks into the current directory
/// before PATH (on Windows, the operating system does). For the language server that is the project that the user opened, so
/// that a file named <c>npm</c> in it would run.
/// </summary>
public static class ExecutablePath
{
    /// <param name="command">A name, to be found in PATH, or a path. A relative path begins at <paramref name="dir"/>.</param>
    /// <returns>An absolute path, or an error if PATH does not have the program.</returns>
    public static (string path, Exception? err) Find(string command, string dir) => Find(command, dir, Environment.GetEnvironmentVariable);

    internal static (string path, Exception? err) Find(string command, string dir, Func<string, string?> getEnvironmentVariable)
    {
        string[] extensions = OperatingSystem.IsWindows() ? WindowsExtensions(command, getEnvironmentVariable("PATHEXT")) : [""];
        bool isPath = command.Contains('/') || OperatingSystem.IsWindows() && command.AsSpan().ContainsAny('\\', ':');
        if (isPath)
        {
            string path = Path.GetFullPath(command, Path.GetFullPath(dir));
            // If there is no such file, starting it says so.
            return (FindFile(path, extensions) ?? path, null);
        }
        if (command != "")
        {
            foreach (string entry in (getEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                string directory = OperatingSystem.IsWindows() ? entry.Trim('"') : entry;
                // Go refuses to run what it finds through "", "." and other relative entries (exec.ErrDot).
                if (!Path.IsPathFullyQualified(directory)) continue;
                if (FindFile(Path.Combine(directory, command), extensions) is { } found) return (found, null);
            }
        }
        return ("", GoErrors.New($"exec: \"{command}\": executable file not found in {(OperatingSystem.IsWindows() ? "%PATH%" : "$PATH")}"));
    }

    private static string[] WindowsExtensions(string command, string? pathExt)
    {
        string[] extensions = (string.IsNullOrEmpty(pathExt) ? ".com;.exe;.bat;.cmd" : pathExt).Split(';', StringSplitOptions.RemoveEmptyEntries);
        // A name that has an extension is tried as it is first.
        return Path.HasExtension(command) ? ["", .. extensions] : extensions;
    }

    private static string? FindFile(string path, string[] extensions)
    {
        foreach (string extension in extensions)
        {
            string file = path + extension;
            if (File.Exists(file) && IsExecutable(file)) return file;
        }
        return null;
    }

    private static bool IsExecutable(string file) =>
        OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
}
