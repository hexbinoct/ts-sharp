// Ported from TypeScript v7.1.2: tsc/internal/execute/build/orchestrator.go (stub: lane 19)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Core;
using TsSharp.Execute.Tsc;
using TsSharp.TsOptions;

namespace TsSharp.Execute.Build;

/// <summary>Go: <c>build.Options</c>.</summary>
public sealed class Options
{
    public ISystem Sys;
    public ParsedBuildCommandLine Command;
    public ICommandLineTesting Testing;
}

/// <summary>Go: <c>build.Orchestrator</c>. tsc --build is ported by lane 19 (execute/build).</summary>
public sealed class Orchestrator
{
    public CommandLineResult Start(Context ctx) => throw new NotImplementedException("port: execute/build/orchestrator.go:(*Orchestrator).Start (lane 19)");
}

public static partial class BuildUtil
{
    public static Orchestrator NewOrchestrator(Options opts) =>
        throw new NotImplementedException("port: execute/build/orchestrator.go:NewOrchestrator (lane 19)");
}
