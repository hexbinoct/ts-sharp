// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.Core;

public sealed class ExecutablePathTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tssharp-exec").FullName;
    private readonly string _bin;
    private readonly string _project;

    public ExecutablePathTests()
    {
        _bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        _project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Extension => OperatingSystem.IsWindows() ? ".cmd" : "";

    private static string AddProgram(string directory, string name, bool isExecutable = true)
    {
        string file = Path.Combine(directory, name + Extension);
        File.WriteAllText(file, "");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | (isExecutable ? UnixFileMode.UserExecute : 0));
        return file;
    }

    private (string path, Exception? err) Find(string command, params string[] path) =>
        ExecutablePath.Find(command, _project, name => name == "PATH" ? string.Join(Path.PathSeparator, path) : null);

    /// <summary>A project that somebody opens must not decide which program runs.</summary>
    [Fact]
    public void AProgramOfTheProjectIsNotFoundByItsName()
    {
        AddProgram(_project, "npm");
        string relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), _project);
        // On Windows, there is no relative path to another drive.
        if (Path.IsPathRooted(relative)) relative = "project";
        foreach (string[] path in new string[][] { [], [""], ["."], [relative], ["", _bin] })
        {
            (string found, Exception? err) = Find("npm", path);
            Assert.Equal("", found);
            Assert.Contains("executable file not found", err!.Message);
        }
        string real = AddProgram(_bin, "npm");
        Assert.Equal((real, null), Find("npm", "", ".", relative, _bin), PathComparer);
    }

    [Fact]
    public void TheFirstExecutableFileInPathIsFound()
    {
        string other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        Directory.CreateDirectory(Path.Combine(_root, "directory", "tool" + Extension));
        if (!OperatingSystem.IsWindows()) AddProgram(other, "tool", isExecutable: false);
        string real = AddProgram(_bin, "tool");
        Assert.Equal((real, null), Find("tool", Path.Combine(_root, "missing"), Path.Combine(_root, "directory"), other, _bin), PathComparer);
    }

    [Fact]
    public void ARelativePathBeginsAtTheDirectoryOfTheProcess()
    {
        string tool = AddProgram(_project, "tool");
        Assert.Equal((tool, null), Find("./tool"), PathComparer);
        Assert.Equal((tool, null), Find(tool), PathComparer);
        Assert.Equal((Path.Combine(_project, "missing"), null), Find("./missing"), PathComparer);
    }

    private static bool PathComparer((string path, Exception? err) a, (string path, Exception? err) b) =>
        a.err == b.err && string.Equals(a.path, b.path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
