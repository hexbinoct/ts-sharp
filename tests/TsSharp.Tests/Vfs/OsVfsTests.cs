// Ported from TypeScript v7.1.2: tsc/internal/vfs/osvfs/{os_test.go, realpath_test.go, helpers_test.go},
// tsc/internal/bundled/bundled_test.go (TestEmbeddedLibs), plus decoding tests for vfs/internal.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TsSharp.Bundled;
using TsSharp.Core;
using TsSharp.NativePath;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.Internal;
using TsSharp.Vfs.OsVfs;
using Xunit;

namespace TsSharp.Tests.Vfs;

public sealed class OsVfsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "tssharp-osvfs-" + Guid.NewGuid().ToString("N"));

    public OsVfsTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void TestGetGlobalTypingsCacheLocation()
    {
        // The Go test mutates environment variables; here we only check the shape of the result for this process.
        RootedDirectoryPath location = OsVfsUtil.GetGlobalTypingsCacheLocation();
        string subdir = OperatingSystem.IsWindows() ? "Microsoft/TypeScript" : "typescript";
        Assert.EndsWith("/" + subdir + "/" + CoreUtil.VersionMajorMinor(), location.AsString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TestOSReadFile()
    {
        string file = Path.Combine(_tmp, "go.mod");
        File.WriteAllText(file, "module example\n\ngo 1.27\n");
        string expected = Encoding.UTF8.GetString(File.ReadAllBytes(file));

        (string contents, bool ok) = OsVfsUtil.FS().ReadFile(TsPathUtil.RootedFilePathFromAbsolute(file));
        Assert.True(ok);
        Assert.Equal(expected, contents);
    }

    [Fact]
    public void TestOSReadFileLarge()
    {
        // Exercises the pooled-buffer read path with files larger than any initial rental, and memory of its own over 1 MB.
        var sb = new StringBuilder();
        for (int i = 0; i < 100000; i++) sb.Append("line ").Append(i).Append(" é\n");
        string file = Path.Combine(_tmp, "large.ts");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        (string contents, bool ok) = OsVfsUtil.FS().ReadFile(TsPathUtil.RootedFilePathFromAbsolute(file));
        Assert.True(ok);
        Assert.Equal(sb.ToString(), contents); // the UTF-8 BOM is stripped
    }

    [Fact]
    public void TestOSRealpath()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) Assert.Skip("no home directory");
        RootedDirectoryPath homePath = TsPathUtil.RootedDirectoryPathFromAbsolute(home);

        string expected = homePath.AsString();
        if (OperatingSystem.IsWindows())
        {
            // Windows drive letters can be lowercase, but realpath will always return uppercase.
            expected = char.ToUpperInvariant(expected[0]) + expected[1..];
        }
        Assert.Equal(expected, OsVfsUtil.FS().Realpath(homePath.AsPath()).AsString());
    }

    [Fact]
    public void TestOSNetworkPaths()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("requires POSIX paths where a leading // resolves locally");

        IFS fs = OsVfsUtil.FS();
        File.WriteAllText(Path.Combine(_tmp, "a.txt"), "a");

        RootedDirectoryPath networkDir = TsPathUtil.RootedDirectoryPathFromAbsolute("/" + _tmp);
        RootedFilePath networkFile = TsPathUtil.RootedFilePathFromAbsolute("/" + _tmp + "/a.txt");
        RootedFilePath newNetworkFile = TsPathUtil.RootedFilePathFromAbsolute("/" + _tmp + "/b.txt");
        Assert.True(NativePathUtil.IsNetworkPath(networkFile.AsString()));

        Assert.False(fs.DirectoryExists(networkDir));
        Assert.False(fs.FileExists(networkFile));
        Assert.False(fs.ReadFile(networkFile).ok);
        Assert.Null(fs.Stat(networkFile.AsPath()));
        Entries entries = fs.GetAccessibleEntries(networkDir);
        Assert.Empty(entries.Files);
        Assert.Empty(entries.Directories);
        Assert.Equal(networkFile.AsPath(), fs.Realpath(networkFile.AsPath()));

        Assert.NotNull(fs.WriteFile(newNetworkFile, "b"));
        Assert.NotNull(fs.AppendFile(newNetworkFile, "b"));
        Assert.NotNull(fs.Chtimes(networkFile.AsPath(), DateTime.UtcNow, DateTime.UtcNow));
        Assert.NotNull(fs.Remove(networkFile.AsPath()));

        Assert.True(File.Exists(Path.Combine(_tmp, "a.txt")));
        Assert.False(File.Exists(Path.Combine(_tmp, "b.txt")));
    }

    [Fact]
    public void TestIsNetworkPath()
    {
        Assert.True(NativePathUtil.IsNetworkPath("//server/share"));
        Assert.True(NativePathUtil.IsNetworkPath(@"\\server\share"));
        Assert.True(NativePathUtil.IsNetworkPath("//?/c:/x"));
        Assert.True(NativePathUtil.IsNetworkPath("/??/c:/x"));
        Assert.True(NativePathUtil.IsNetworkPath("/??"));
        Assert.False(NativePathUtil.IsNetworkPath("/??x"));
        Assert.False(NativePathUtil.IsNetworkPath("/a/b"));
        Assert.False(NativePathUtil.IsNetworkPath("c:/a"));
        Assert.False(NativePathUtil.IsNetworkPath("/"));
    }

    [Fact]
    public void TestOSCaseSensitivity()
    {
        IFS fs = OsVfsUtil.FS();
        if (OperatingSystem.IsWindows()) Assert.True(fs.CaseSensitivity().IsCaseInsensitive());
        else if (OperatingSystem.IsLinux()) Assert.True(fs.CaseSensitivity().IsCaseSensitive());
    }

    /// <summary>TS5033 shows these.</summary>
    [Fact]
    public void WriteErrorsHaveTheWordsOfGo()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "elsewhere the words are those of .NET (KNOWN_DIFFS.md)");
        IFS fs = OsVfsUtil.FS();
        RootedDirectoryPath root = TsPathUtil.RootedDirectoryPathFromAbsolute(_tmp);
        RootedFilePath file = root.ResolveFile("a.txt");
        string path = file.AsString();
        string? Write(string name) => fs.WriteFile(root.ResolveFile(name), "x")?.Message;
        Assert.Null(Write("a.txt"));
        Assert.StartsWith("mkdir " + path + ": ", Write("a.txt/b.txt"));
        Assert.StartsWith("mkdir " + path + ": ", Write("a.txt/b/c.txt"));
        Assert.Equal("open " + root.AsString() + ": is a directory", fs.WriteFile(TsPathUtil.RootedFilePathFromAbsolute(root.AsString()), "x")?.Message);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            string? message = Write("a.txt");
            Assert.StartsWith("open " + path + ": ", message);
            Assert.DoesNotContain("\\", message);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void TestOSWriteRemoveAndEntries()
    {
        IFS fs = OsVfsUtil.FS();
        RootedDirectoryPath root = TsPathUtil.RootedDirectoryPathFromAbsolute(_tmp);
        RootedFilePath file = root.ResolveFile("sub/dir/b.ts");
        Assert.Null(fs.WriteFile(file, "x"));
        Assert.Null(fs.AppendFile(file, "y"));
        Assert.Equal(("xy", true), fs.ReadFile(file));
        Assert.Null(fs.WriteFile(root.ResolveFile("sub/a.ts"), ""));

        Entries entries = fs.GetAccessibleEntries(root.ResolveDirectory("sub"));
        Assert.Equal(["a.ts"], entries.Files);
        Assert.Equal(["dir"], entries.Directories);
        Assert.NotNull(entries.Symlinks);
        Assert.Empty(entries.Symlinks);

        Assert.True(fs.DirectoryExists(root.ResolveDirectory("sub/dir")));
        Assert.True(fs.FileExists(file));
        Assert.False(fs.FileExists(root.ResolveFile("sub/dir")));
        IFileInfo? info = fs.Stat(file.AsPath());
        Assert.NotNull(info);
        Assert.Equal(2, info.Size);
        Assert.Equal("b.ts", info.Name);

        Assert.Null(fs.Remove(root.ResolveDirectory("sub").AsPath()));
        Assert.False(fs.DirectoryExists(root.ResolveDirectory("sub")));
        Assert.Null(fs.Remove(root.ResolveDirectory("sub").AsPath())); // missing is not an error
    }

    /// <summary>Go: <c>mklink</c> (helpers_test.go). On Windows directory links are junctions.</summary>
    private static void Mklink(string target, string link, bool isDir)
    {
        if (OperatingSystem.IsWindows() && isDir)
        {
            using Process p = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", link, target])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }
        else if (isDir)
        {
            Directory.CreateSymbolicLink(link, target);
        }
        else
        {
            File.CreateSymbolicLink(link, target);
        }
    }

    private (string targetFile, string linkFile) SetupSymlinks()
    {
        string target = Path.Combine(_tmp, "target");
        string targetFile = Path.Combine(target, "file");
        string link = Path.Combine(_tmp, "link");
        string linkFile = Path.Combine(link, "file");
        Directory.CreateDirectory(target);
        File.WriteAllText(targetFile, "hello");
        Mklink(target, link, isDir: true);
        return (targetFile, linkFile);
    }

    [Fact]
    public void TestSymlinkRealpath()
    {
        (string targetFile, string linkFile) = SetupSymlinks();
        Assert.Equal("hello", File.ReadAllText(linkFile));

        IFS fs = OsVfsUtil.FS();
        RootedPath targetRealpath = fs.Realpath(TsPathUtil.RootedFilePathFromAbsolute(targetFile).AsPath());
        RootedPath linkRealpath = fs.Realpath(TsPathUtil.RootedFilePathFromAbsolute(linkFile).AsPath());
        Assert.Equal(targetRealpath, linkRealpath);
    }

    [Fact]
    public void TestSymlinkEntries()
    {
        SetupSymlinks();
        IFS fs = OsVfsUtil.FS();
        Entries entries = fs.GetAccessibleEntries(TsPathUtil.RootedDirectoryPathFromAbsolute(_tmp));
        Assert.Equal(["link", "target"], entries.Directories);
        Assert.NotNull(entries.Symlinks);
        Assert.Contains("link", entries.Symlinks);
        Assert.DoesNotContain("target", entries.Symlinks);
        Assert.True(fs.FileExists(TsPathUtil.RootedFilePathFromAbsolute(Path.Combine(_tmp, "link", "file"))));
    }

    [Fact]
    public void TestEmbeddedLibs()
    {
        IFS fs = BundledUtil.WrapFS(OsVfsUtil.FS());
        string[] files = [.. fs.GetAccessibleEntries(BundledUtil.LibDirectoryPath()).Files];
        GoSort.SortStrings(files);
        Assert.Equal(BundledUtil.LibNames, files);

        (string contents, bool ok) = fs.ReadFile(BundledUtil.LibDirectoryPath().ResolveFile("lib.es5.d.ts"));
        Assert.True(ok);
        Assert.StartsWith("/*! *****", contents, StringComparison.Ordinal);
        Assert.True(fs.DirectoryExists(BundledUtil.LibDirectoryPath()));
        Assert.False(fs.FileExists(BundledUtil.LibDirectoryPath().ResolveFile("lib.nope.d.ts")));
        IFileInfo? info = fs.Stat(BundledUtil.LibDirectoryPath().ResolveFile("lib.es5.d.ts").AsPath());
        Assert.NotNull(info);
        Assert.Equal("lib.es5.d.ts", info.Name);
        Assert.Equal(Encoding.UTF8.GetByteCount(contents), info.Size);
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0xFF, 0x62 }, "a\uFFFDb")]
    [InlineData(new byte[] { 0xE2, 0x82, 0x41 }, "\uFFFD\uFFFDA")] // truncated 3-byte sequence: one U+FFFD per byte
    [InlineData(new byte[] { 0xED, 0xA0, 0x80 }, "\uFFFD\uFFFD\uFFFD")] // encoded surrogate
    [InlineData(new byte[] { 0xC0, 0xAF }, "\uFFFD\uFFFD")] // overlong
    [InlineData(new byte[] { 0xF0, 0x9F, 0x98, 0x80, 0x80 }, "\U0001F600\uFFFD")]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x78 }, "x")] // UTF-8 BOM stripped
    [InlineData(new byte[] { 0xFF, 0xFE, 0x41, 0x00, 0x00, 0xD8, 0x42 }, "A\uFFFD")] // LE, lone surrogate, odd byte dropped
    [InlineData(new byte[] { 0xFE, 0xFF, 0xD8, 0x3D, 0xDE, 0x00, 0x00, 0x41 }, "\U0001F600A")] // BE surrogate pair
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0xDC, 0x00, 0xD8, 0x00, 0xDC }, "\uFFFD\U00010000")]
    [InlineData(new byte[] { 0xFF, 0xFE }, "")]
    [InlineData(new byte[0], "")]
    public void TestDecodeBytes(byte[] input, string expected) => Assert.Equal(expected, InternalUtil.DecodeBytes(input));

    [Fact]
    public void TestDecodeBytesLongInvalid()
    {
        byte[] input = new byte[5000];
        for (int i = 0; i < input.Length; i++) input[i] = i % 3 == 0 ? (byte)0x80 : (byte)'a';
        string decoded = InternalUtil.DecodeBytes(input);
        Assert.Equal(input.Length, decoded.Length);
        for (int i = 0; i < input.Length; i++) Assert.Equal(i % 3 == 0 ? '\uFFFD' : 'a', decoded[i]);
    }
}
