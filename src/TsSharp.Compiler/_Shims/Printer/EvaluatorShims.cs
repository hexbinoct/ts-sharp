// SHIM (printer lane): evaluator.Result (tsc/internal/evaluator/evaluator.go), needed by printer/emitresolver.go.
// Owner: the checker/evaluator lane — delete when evaluator.go is ported.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable

namespace TsSharp.Evaluation;

public struct Result
{
    public object Value;
    public bool IsSyntacticallyString;
    public bool ResolvedOtherFiles;
    public bool HasExternalReferences;

    public Result(object value, bool isSyntacticallyString, bool resolvedOtherFiles, bool hasExternalReferences)
    {
        Value = value;
        IsSyntacticallyString = isSyntacticallyString;
        ResolvedOtherFiles = resolvedOtherFiles;
        HasExternalReferences = hasExternalReferences;
    }
}

public static partial class EvaluatorUtil
{
    public static Result NewResult(object value, bool isSyntacticallyString, bool resolvedOtherFiles, bool hasExternalReferences) =>
        new(value, isSyntacticallyString, resolvedOtherFiles, hasExternalReferences);
}
