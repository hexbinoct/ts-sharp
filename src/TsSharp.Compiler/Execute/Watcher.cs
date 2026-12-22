// Ported from TypeScript v7.1.2: tsc/internal/execute/watcher.go (stub: lane 19)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Execute.Tsc;
using TsSharp.TsOptions;

namespace TsSharp.Execute;

/// <summary>
/// Go: <c>execute.Watcher</c>. The --watch implementation needs execute/watchmanager and fswatch, which lane 19 ports;
/// until then every entry point fails clearly.
/// </summary>
public sealed class Watcher : IWatcher
{
    internal void start(Context ctx) => throw new NotImplementedException("port: execute/watcher.go:(*Watcher).start (lane 19)");

    public void DoCycle(Context ctx) => throw new NotImplementedException("port: execute/watcher.go:(*Watcher).DoCycle (lane 19)");
}

public static partial class ExecuteUtil
{
    internal static Watcher createWatcher(
        ISystem sys,
        ParsedCommandLine configParseResult,
        CompilerOptions compilerOptionsFromCommandLine,
        OrderedMap<string, object> commandLineRaw,
        DiagnosticReporter reportDiagnostic,
        DiagnosticsReporter reportErrorSummary,
        ICommandLineTesting testing) =>
        throw new NotImplementedException("port: execute/watcher.go:createWatcher (lane 19: needs execute/watchmanager and fswatch)");
}
