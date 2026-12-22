// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/host.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Compiling;
using TsSharp.TsPath;

namespace TsSharp.Execute.Incremental;

/// <summary>Go: <c>incremental.Host</c>.</summary>
public interface Host
{
    DateTime GetMTime(RootedFilePath fileName);
    Exception SetMTime(RootedFilePath fileName, DateTime mTime);
}

/// <summary>Go: <c>incremental.host</c>.</summary>
internal sealed class incrementalHost : Host
{
    internal CompilerHost compilerHost;

    public DateTime GetMTime(RootedFilePath fileName) => IncrementalUtil.GetMTime(compilerHost, fileName);

    public Exception SetMTime(RootedFilePath fileName, DateTime mTime) => compilerHost.FS().Chtimes(fileName.AsPath(), default, mTime);
}

public static partial class IncrementalUtil
{
    public static Host CreateHost(CompilerHost compilerHost) => new incrementalHost { compilerHost = compilerHost };

    public static DateTime GetMTime(CompilerHost host, RootedFilePath fileName)
    {
        var stat = host.FS().Stat(fileName.AsPath());
        DateTime mTime = default;
        if (stat != null)
        {
            mTime = stat.ModTime;
        }
        return mTime;
    }
}
