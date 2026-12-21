// Test helpers for the module tests.
// Ported from TypeScript v7.1.2: tsc/internal/module/resolver_test.go (resolutionTestInputs, caseInsensitiveViewFS)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Module;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;

namespace TsSharp.Tests.Module;

/// <summary>Go: <c>resolutionTestInputs</c>.</summary>
internal sealed class ResolutionTestInputs(IFS fs, RootedDirectoryPath cwd) : IResolutionHost
{
    public IFS FS() => fs;

    public RootedDirectoryPath GetCurrentDirectory() => cwd;
}

/// <summary>An <see cref="IFS"/> that forwards every call (Go: a struct embedding <c>vfs.FS</c>).</summary>
internal class ForwardingFS(IFS inner) : IFS
{
    protected IFS Inner => inner;

    public virtual CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();

    public virtual bool FileExists(RootedFilePath path) => inner.FileExists(path);

    public virtual (string contents, bool ok) ReadFile(RootedFilePath path) => inner.ReadFile(path);

    public virtual Exception? WriteFile(RootedFilePath path, string data) => inner.WriteFile(path, data);

    public virtual Exception? AppendFile(RootedFilePath path, string data) => inner.AppendFile(path, data);

    public virtual Exception? Remove(RootedPath path) => inner.Remove(path);

    public virtual Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => inner.Chtimes(path, aTime, mTime);

    public virtual bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);

    public virtual Entries GetAccessibleEntries(RootedDirectoryPath path) => inner.GetAccessibleEntries(path);

    public virtual IFileInfo? Stat(RootedPath path) => inner.Stat(path);

    public virtual RootedPath Realpath(RootedPath path) => inner.Realpath(path);
}

/// <summary>Go: <c>caseInsensitiveViewFS</c>.</summary>
internal sealed class CaseInsensitiveViewFS(IFS inner) : ForwardingFS(inner)
{
    public override CaseSensitivity CaseSensitivity() => global::TsSharp.TsPath.CaseSensitivity.CaseInsensitive;
}

internal static class ModuleTestUtil
{
    public static IFS FromMap(Dictionary<string, string> files, CaseSensitivity caseSensitivity) => VfsTestUtil.FromMap(files, caseSensitivity);

    public static RootedFilePath File(string path) => (RootedFilePath)path;

    public static RootedDirectoryPath Dir(string path) => (RootedDirectoryPath)path;
}
