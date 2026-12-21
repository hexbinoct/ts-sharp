// Ported from TypeScript v7.1.2: tsc/internal/compiler/processingDiagnostic.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.processingDiagnosticKind</c>.</summary>
internal enum processingDiagnosticKind
{
    UnknownReference = 0,
    ExplainingFileInclude = 1,
}

/// <summary>Go: <c>compiler.processingDiagnostic</c>.</summary>
internal sealed class processingDiagnostic
{
    internal processingDiagnosticKind kind;
    internal FileIncludeReason reason;
    internal includeExplainingDiagnostic explanation;

    /// <summary>Go: <c>(*processingDiagnostic).asFileIncludeReason</c>.</summary>
    internal FileIncludeReason asFileIncludeReason() => reason;

    /// <summary>Go: <c>(*processingDiagnostic).asIncludeExplainingDiagnostic</c>.</summary>
    internal includeExplainingDiagnostic asIncludeExplainingDiagnostic() => explanation;

    /// <summary>Go: <c>(*processingDiagnostic).toDiagnostic</c>.</summary>
    internal Diagnostic toDiagnostic(Program program)
    {
        switch (kind)
        {
            case processingDiagnosticKind.UnknownReference:
            {
                var @ref = asFileIncludeReason();
                var loc = @ref.getReferencedLocation(program);
                switch (@ref.kind)
                {
                    case fileIncludeKind.TypeReferenceDirective:
                        return loc.diagnosticAt(Diagnostics.Cannot_find_type_definition_file_for_0, loc.@ref.Value.FileName);
                    case fileIncludeKind.LibReferenceDirective:
                    {
                        string libName = TsPathUtil.ToFileNameLowerCase(loc.@ref.Value.FileName);
                        string unqualifiedLibName = libName.StartsWith("lib.", StringComparison.Ordinal) ? libName[4..] : libName;
                        if (unqualifiedLibName.EndsWith(".d.ts", StringComparison.Ordinal))
                        {
                            unqualifiedLibName = unqualifiedLibName[..^5];
                        }
                        string suggestion = CoreUtil.GetSpellingSuggestionForStrings(unqualifiedLibName, TsOptionsUtil.Libs) ?? "";
                        return loc.diagnosticAt(
                            suggestion != "" ? Diagnostics.Cannot_find_lib_definition_for_0_Did_you_mean_1 : Diagnostics.Cannot_find_lib_definition_for_0,
                            libName, suggestion);
                    }
                    default:
                        throw new InvalidOperationException("unknown include kind");
                }
            }
            case processingDiagnosticKind.ExplainingFileInclude:
                return createDiagnosticExplainingFile(program);
            default:
                throw new InvalidOperationException("unknown processingDiagnosticKind");
        }
    }

    /// <summary>Go: <c>(*processingDiagnostic).createDiagnosticExplainingFile</c>.</summary>
    internal Diagnostic createDiagnosticExplainingFile(Program program)
    {
        var diag = asIncludeExplainingDiagnostic();
        List<Diagnostic> includeDetails = null;
        List<Diagnostic> relatedInfo = null;
        Diagnostic[] redirectInfo = null;
        FileIncludeReason preferredLocation = null;
        var seenReasons = new Set<FileIncludeReason>();
        if (CompilerUtil.isReferencedFile(diag.diagnosticReason) && !program.includeProcessor.getReferenceLocation(diag.diagnosticReason, program).isSynthetic)
        {
            preferredLocation = diag.diagnosticReason;
        }

        void processRelatedInfo(FileIncludeReason includeReason)
        {
            if (preferredLocation == null && CompilerUtil.isReferencedFile(includeReason) && !program.includeProcessor.getReferenceLocation(includeReason, program).isSynthetic)
            {
                preferredLocation = includeReason;
            }
            else if (preferredLocation != includeReason)
            {
                var info = program.includeProcessor.getRelatedInfo(includeReason, program);
                if (info != null)
                {
                    (relatedInfo ??= []).Add(info);
                }
            }
        }
        void processInclude(FileIncludeReason includeReason)
        {
            if (!seenReasons.AddIfAbsent(includeReason))
            {
                return;
            }
            (includeDetails ??= []).Add(includeReason.toDiagnostic(program, false, default));
            processRelatedInfo(includeReason);
        }

        // !!! todo sheetal caching

        if (!diag.file.IsEmpty)
        {
            List<FileIncludeReason> reasons = null;
            program.fileIncludeReasons?.TryGetValue(diag.file, out reasons);
            includeDetails = new List<Diagnostic>(reasons?.Count ?? 0);
            foreach (var reason in reasons ?? [])
            {
                processInclude(reason);
            }
            redirectInfo = program.includeProcessor.explainRedirectAndImpliedFormat(program, diag.file, static fileName => fileName.AsString());
        }
        if (diag.diagnosticReason != null)
        {
            processInclude(diag.diagnosticReason);
        }
        List<Diagnostic> chain = null;
        if (includeDetails != null && (preferredLocation == null || seenReasons.Len() != 1))
        {
            var fileReason = AstUtil.NewCompilerDiagnostic(Diagnostics.The_file_is_in_the_program_because_Colon);
            fileReason.SetMessageChain(includeDetails);
            chain = [fileReason];
        }
        if (redirectInfo != null)
        {
            (chain ??= []).AddRange(redirectInfo);
        }

        Diagnostic result = null;
        object[] args = diag.args == null ? [] : Array.ConvertAll(diag.args, static object (arg) => arg);
        if (preferredLocation != null)
        {
            result = program.includeProcessor.getReferenceLocation(preferredLocation, program).diagnosticAt(diag.message, args);
        }
        result ??= AstUtil.NewCompilerDiagnostic(diag.message, args);
        if (chain != null)
        {
            result.SetMessageChain(chain);
        }
        if (relatedInfo != null)
        {
            result.SetRelatedInfo(relatedInfo);
        }
        return result;
    }
}

/// <summary>Go: <c>compiler.includeExplainingDiagnostic</c>.</summary>
internal sealed class includeExplainingDiagnostic
{
    internal PathKey file;
    internal FileIncludeReason diagnosticReason;
    internal Message message;
    internal string[] args;
}
