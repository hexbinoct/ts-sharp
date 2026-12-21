// Ported from TypeScript v7.1.2: tsc/internal/compiler/includeprocessor.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.fileIncludeData</c> (embedded in processedFiles; a class here so it is shared by reference).</summary>
internal sealed class fileIncludeData
{
    internal Dictionary<PathKey, List<FileIncludeReason>> fileIncludeReasons;
    internal List<processingDiagnostic> processingDiagnostics;

    /// <summary>Go: <c>(*fileIncludeData).addProcessingDiagnostic</c>.</summary>
    internal void addProcessingDiagnostic(params ReadOnlySpan<processingDiagnostic> d)
    {
        processingDiagnostics ??= [];
        processingDiagnostics.AddRange(d);
    }

    /// <summary>Go: <c>(*fileIncludeData).addProcessingDiagnosticsForFileCasing</c>.</summary>
    internal void addProcessingDiagnosticsForFileCasing(PathKey file, string existingCasing, string currentCasing, FileIncludeReason reason)
    {
        bool anyReferenced = false;
        if (fileIncludeReasons != null && fileIncludeReasons.TryGetValue(file, out var reasons))
        {
            foreach (var r in reasons)
            {
                if (CompilerUtil.isReferencedFile(r))
                {
                    anyReferenced = true;
                    break;
                }
            }
        }
        if (!CompilerUtil.isReferencedFile(reason) && anyReferenced)
        {
            addProcessingDiagnostic(new processingDiagnostic
            {
                kind = processingDiagnosticKind.ExplainingFileInclude,
                explanation = new includeExplainingDiagnostic
                {
                    file = file,
                    diagnosticReason = reason,
                    message = Diagnostics.Already_included_file_name_0_differs_from_file_name_1_only_in_casing,
                    args = [existingCasing, currentCasing],
                },
            });
        }
        else
        {
            addProcessingDiagnostic(new processingDiagnostic
            {
                kind = processingDiagnosticKind.ExplainingFileInclude,
                explanation = new includeExplainingDiagnostic
                {
                    file = file,
                    diagnosticReason = reason,
                    message = Diagnostics.File_name_0_differs_from_already_included_file_name_1_only_in_casing,
                    args = [currentCasing, existingCasing],
                },
            });
        }
    }
}

/// <summary>Go: <c>compiler.includeReasonDiagnosticKey</c> (the reason is compared by reference).</summary>
internal readonly record struct includeReasonDiagnosticKey(FileIncludeReason reason, bool relativeFileName, RootedDirectoryPath relativeTo);

/// <summary>Go: <c>compiler.includeProcessor</c>.</summary>
internal sealed class includeProcessor
{
    internal readonly SyncMap<includeReasonDiagnosticKey, Diagnostic> reasonDiagnostics = new();
    internal readonly SyncMap<FileIncludeReason, referenceFileLocation> reasonToReferenceLocation = new();
    internal readonly SyncMap<FileIncludeReason, Diagnostic> includeReasonToRelatedInfo = new();
    internal readonly SyncMap<PathKey, Diagnostic[]> redirectAndFileFormat = new();
    internal DiagnosticsCollection computedDiagnostics;
    private bool computedDiagnosticsDone;
    private readonly Lock computedDiagnosticsOnce = new();
    internal ObjectLiteralExpression compilerOptionsSyntax;
    private bool compilerOptionsSyntaxDone;
    private readonly Lock compilerOptionsSyntaxOnce = new();

    /// <summary>Go: <c>(*includeProcessor).getDiagnostics</c>.</summary>
    internal DiagnosticsCollection getDiagnostics(Program p)
    {
        lock (computedDiagnosticsOnce)
        {
            if (!computedDiagnosticsDone)
            {
                computedDiagnostics = new DiagnosticsCollection();
                foreach (var d in p.processingDiagnostics ?? [])
                {
                    computedDiagnostics.Add(d.toDiagnostic(p));
                }
                foreach (var resolutions in p.resolvedModules.Values)
                {
                    if (resolutions == null) continue;
                    foreach (var resolvedModule in resolutions.Values)
                    {
                        foreach (var diag in resolvedModule.ResolutionDiagnostics ?? [])
                        {
                            computedDiagnostics.Add(diag);
                        }
                    }
                }
                foreach (var typeResolutions in p.typeResolutionsInFile.Values)
                {
                    if (typeResolutions == null) continue;
                    foreach (var resolvedTypeRef in typeResolutions.Values)
                    {
                        foreach (var diag in resolvedTypeRef.ResolutionDiagnostics ?? [])
                        {
                            computedDiagnostics.Add(diag);
                        }
                    }
                }
                computedDiagnosticsDone = true;
            }
        }
        return computedDiagnostics;
    }

    /// <summary>Go: <c>(*includeProcessor).getReferenceLocation</c>.</summary>
    internal referenceFileLocation getReferenceLocation(FileIncludeReason r, Program program)
    {
        var (existing, ok) = reasonToReferenceLocation.Load(r);
        if (ok)
        {
            return existing;
        }
        var (loc, _) = reasonToReferenceLocation.LoadOrStore(r, r.getReferencedLocation(program));
        return loc;
    }

    /// <summary>Go: <c>(*includeProcessor).getCompilerOptionsObjectLiteralSyntax</c>.</summary>
    internal ObjectLiteralExpression getCompilerOptionsObjectLiteralSyntax(Program program)
    {
        lock (compilerOptionsSyntaxOnce)
        {
            if (!compilerOptionsSyntaxDone)
            {
                var configFile = program.opts.Config.ConfigFile;
                if (configFile != null)
                {
                    var compilerOptionsProperty = TsOptionsUtil.ForEachTsConfigPropArray(configFile.SourceFile, "compilerOptions", static (PropertyAssignment p) => p);
                    if (compilerOptionsProperty != null &&
                        compilerOptionsProperty.Initializer != null &&
                        AstUtil.IsObjectLiteralExpression(compilerOptionsProperty.Initializer))
                    {
                        compilerOptionsSyntax = compilerOptionsProperty.Initializer.AsObjectLiteralExpression();
                    }
                }
                else
                {
                    compilerOptionsSyntax = null;
                }
                compilerOptionsSyntaxDone = true;
            }
        }
        return compilerOptionsSyntax;
    }

    /// <summary>Go: <c>(*includeProcessor).getRelatedInfo</c>.</summary>
    internal Diagnostic getRelatedInfo(FileIncludeReason r, Program program)
    {
        var (existing, ok) = includeReasonToRelatedInfo.Load(r);
        if (ok)
        {
            return existing;
        }
        var (relatedInfo, _) = includeReasonToRelatedInfo.LoadOrStore(r, r.toRelatedInfo(program));
        return relatedInfo;
    }

    /// <summary>Go: <c>(*includeProcessor).explainRedirectAndImpliedFormat</c>.</summary>
    internal Diagnostic[] explainRedirectAndImpliedFormat(Program program, PathKey filePath, Func<RootedFilePath, string> toFileName)
    {
        var (existing, ok) = redirectAndFileFormat.Load(filePath);
        if (ok)
        {
            return existing;
        }
        HasFileName file;
        SourceFile sourceFile = null;
        redirectsFile redirectsFile = null;
        program.redirectFilesByPath?.TryGetValue(filePath, out redirectsFile);
        if (redirectsFile != null)
        {
            file = redirectsFile;
        }
        else
        {
            sourceFile = program.GetSourceFileByPath(filePath);
            if (sourceFile == null)
            {
                return null;
            }
            file = sourceFile;
        }
        List<Diagnostic> result = null;
        var source = program.GetSourceOfProjectReferenceIfOutputIncluded(file);
        if (source != file.FileName())
        {
            (result ??= []).Add(AstUtil.NewCompilerDiagnostic(
                Diagnostics.File_is_output_of_project_reference_source_0,
                toFileName(source)));
        }

        if (redirectsFile != null)
        {
            var targetFile = program.GetSourceFileByPath(redirectsFile.target);
            (result ??= []).Add(AstUtil.NewCompilerDiagnostic(
                Diagnostics.File_redirects_to_file_0,
                toFileName(targetFile.FileName())));
        }

        if (sourceFile != null && AstUtil.IsExternalOrCommonJSModule(sourceFile))
        {
            var metaData = program.GetSourceFileMetaData(file.PathKey());
            switch (program.GetImpliedNodeFormatForEmit(file))
            {
                case ModuleKind.ESNext:
                    if (metaData.PackageJsonType == "module")
                    {
                        (result ??= []).Add(AstUtil.NewCompilerDiagnostic(
                            Diagnostics.File_is_ECMAScript_module_because_0_has_field_type_with_value_module,
                            toFileName(metaData.PackageJsonDirectory.ResolveFile("package.json"))));
                    }
                    break;
                case ModuleKind.CommonJS:
                    if (!string.IsNullOrEmpty(metaData.PackageJsonType))
                    {
                        (result ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.File_is_CommonJS_module_because_0_has_field_type_whose_value_is_not_module, toFileName(metaData.PackageJsonDirectory.ResolveFile("package.json"))));
                    }
                    else if (!metaData.PackageJsonDirectory.IsEmpty)
                    {
                        if (string.IsNullOrEmpty(metaData.PackageJsonType))
                        {
                            (result ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.File_is_CommonJS_module_because_0_does_not_have_field_type, toFileName(metaData.PackageJsonDirectory.ResolveFile("package.json"))));
                        }
                    }
                    else
                    {
                        (result ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.File_is_CommonJS_module_because_package_json_was_not_found));
                    }
                    break;
            }
        }

        var (stored, _) = redirectAndFileFormat.LoadOrStore(filePath, result?.ToArray());
        return stored;
    }
}
