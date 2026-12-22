// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/incremental.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Compiling;
using TsSharp.Json;
using TsSharp.TsOptions;

namespace TsSharp.Execute.Incremental;

/// <summary>Go: <c>incremental.BuildInfoReader</c>.</summary>
public interface BuildInfoReader
{
    BuildInfo ReadBuildInfo(ParsedCommandLine config);
}

/// <summary>Go: <c>incremental.buildInfoReader</c>.</summary>
internal sealed class buildInfoReader : BuildInfoReader
{
    internal CompilerHost host;

    public BuildInfo ReadBuildInfo(ParsedCommandLine config)
    {
        var buildInfoFileName = config.GetBuildInfoFileName();
        if (buildInfoFileName.IsEmpty)
        {
            return null;
        }

        // Read build info file
        var (data, ok) = host.FS().ReadFile(buildInfoFileName);
        if (!ok)
        {
            return null;
        }
        var buildInfo = new BuildInfo();
        var err = JsonUtil.Unmarshal(data, buildInfo);
        if (err != null)
        {
            return null;
        }
        return buildInfo;
    }
}

public static partial class IncrementalUtil
{
    public static BuildInfoReader NewBuildInfoReader(CompilerHost host) => new buildInfoReader { host = host };

    public static Program ReadBuildInfoProgram(ParsedCommandLine config, BuildInfoReader reader, CompilerHost host)
    {
        // Read buildInfo file
        var buildInfo = reader.ReadBuildInfo(config);
        if (buildInfo == null || !buildInfo.IsValidVersion() || !buildInfo.IsIncremental())
        {
            return null;
        }
        // If any configured content mapper's identity has changed, files it produced may be stale, so the
        // old program cannot be reused.
        var (contentMapperIdentities, err) = ContentMapperIdentities(host.ContentMapperProject());
        if (err != null || !buildInfo.ContentMapperIdentitiesMatch(contentMapperIdentities))
        {
            return null;
        }

        // Convert to information that can be used to create incremental program
        return new Program(buildInfoToSnapshot(buildInfo, config, host));
    }
}
