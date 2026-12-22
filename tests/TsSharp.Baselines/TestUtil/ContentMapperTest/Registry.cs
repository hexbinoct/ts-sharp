// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/registry.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.Ipc;

namespace TsSharp.TestUtil.ContentMapperTest;

public static partial class ContentMapperTestUtil
{
    public const string TransformingMapper = "compiler-test-mapper";
    public const string VerbatimMapper = "verbatim-mapper";
    public const string ModuleVerbatimMapper = "module-verbatim-mapper";
    public const string FormatVerbatimMapper = "format-verbatim-mapper";
    public const string DynamicVerbatimMapper = "dynamic-verbatim-mapper";
    public const string DiagnosticCodeCollisionMapper = "diagnostic-code-collision-mapper";
    public const string FailingMapper = "failing-mapper";
    public const string SynthesizingMapper = "synthesizing-mapper";
    public const string ComponentMapper = "component-mapper";
    public const string DuplicateMapper = "duplicate-mapper";
    public const string LispMapper = "lisp-mapper";
    public const string SupplementalMapper = "supplemental-mapper";
    public const string SupplementalDiagnosticsMapper = "supplemental-diagnostics-mapper";
    public const string SupplementalGlobalsMapper = "supplemental-globals-mapper";
    public const string SupplementalModuleMapper = "supplemental-module-mapper";
    public const string PrefixedSupplementalMapper = "prefixed-supplemental-mapper";
    public const string UnmappedFoldingMapper = "unmapped-folding-mapper";
    public const string HoistingMapper = "hoisting-mapper";
    public const string DuplicateProjectionMapper = "duplicate-projection-mapper";

    private static readonly Dictionary<string, Func<ProjectLifecycle, Handler>> mapperHandlers = new(StringComparer.Ordinal)
    {
        [TransformingMapper] = static _ => new TransformingHandler(),
        [VerbatimMapper] = static _ => new verbatimHandler(),
        [ModuleVerbatimMapper] = static _ => new moduleVerbatimHandler(),
        [FormatVerbatimMapper] = static _ => new formatVerbatimHandler(),
        [DynamicVerbatimMapper] = static lifecycle => new dynamicVerbatimHandler(lifecycle),
        [DiagnosticCodeCollisionMapper] = static _ => new diagnosticCodeCollisionHandler(),
        [FailingMapper] = static _ => new failingHandler(),
        [SynthesizingMapper] = static _ => new synthesizingHandler(),
        [ComponentMapper] = static _ => new componentHandler(),
        [DuplicateMapper] = static _ => new duplicateHandler(),
        [LispMapper] = static _ => new lispHandler(),
        [SupplementalMapper] = static _ => new supplementalHandler(),
        [SupplementalDiagnosticsMapper] = static _ => new supplementalDiagnosticsHandler(),
        [SupplementalGlobalsMapper] = static _ => new supplementalGlobalsHandler(),
        [SupplementalModuleMapper] = static _ => new supplementalModuleHandler(),
        [PrefixedSupplementalMapper] = static _ => new prefixedSupplementalHandler(),
        [UnmappedFoldingMapper] = static _ => new unmappedFoldingHandler(),
        [HoistingMapper] = static _ => new hoistingHandler(),
        [DuplicateProjectionMapper] = static _ => new duplicateProjectionHandler(),
    };

    internal static (Handler handler, Exception err) handlerForMapper(string[] command, ProjectLifecycle lifecycle)
    {
        if (command == null || command.Length == 0)
        {
            return (null, GoErrors.New("contentmappertest: empty mapper command"));
        }
        if (!mapperHandlers.TryGetValue(command[0], out var constructor))
        {
            return (null, GoErrors.New("contentmappertest: unknown mapper command [" + string.Join(" ", command) + "]"));
        }
        return (constructor(lifecycle), null);
    }
}
