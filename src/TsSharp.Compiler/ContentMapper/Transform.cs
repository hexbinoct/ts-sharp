// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/transform.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Parsing;
using TsSharp.SpanMapping;
using TsSharp.TsPath;

namespace TsSharp.ContentMapping;

/// <summary>Go: <c>contentmapper.SourceFiles</c> — the canonical output and its unnamed supplemental compiler inputs.</summary>
public struct SourceFiles
{
    public SourceFile Canonical;
    public SourceFile[] Supplemental;
}

public static partial class ContentMapperUtil
{
    /// <summary>
    /// Go: <c>contentmapper.TransformAndParse</c> — runs the given content mapper's transform for a content-mapped
    /// source file and parses the resulting TypeScript.
    /// </summary>
    public static (SourceFiles files, Exception err) TransformAndParse(SourceFileParseOptions parseOptions, string content, Mapper mapper, Project project)
    {
        var (transformIdentity, err) = project.Identity(mapper);
        if (err != null)
        {
            return (default, NewTransformError(TransformErrorKind.Project, err));
        }
        var (result, transformErr) = project.Transform(mapper, new Request { FileName = parseOptions.FileName, Content = content });
        if (transformErr != null)
        {
            return (default, transformErr);
        }
        return ParseResult(parseOptions, content, mapper, transformIdentity, result);
    }

    /// <summary>Go: <c>contentmapper.ParseResult</c> — validates and parses one mapper result and all its supplemental outputs.</summary>
    public static (SourceFiles files, Exception err) ParseResult(SourceFileParseOptions parseOptions, string content, Mapper mapper, string transformIdentity, Result result)
    {
        if (result.Mappings == null)
        {
            return (default, NewTransformError(TransformErrorKind.Mappings, null));
        }
        var problem = result.Mappings.Validate(result.Text ?? "", content ?? "");
        if (problem != null)
        {
            return (default, problem);
        }
        var virtualExtension = result.VirtualExtension;
        if (!IsSupportedVirtualExtension(virtualExtension))
        {
            return (default, NewTransformError(TransformErrorKind.Response, null));
        }
        var baseParseOptions = parseOptions;
        var virtualFileName = baseParseOptions.FileName.AppendSuffix(virtualExtension);
        parseOptions = baseParseOptions;
        if (isModuleVirtualExtension(virtualExtension))
        {
            parseOptions.ExternalModuleIndicatorOptions.Force = true;
        }
        var sourceFile = ParserUtil.ParseSourceFile(parseOptions, result.Text ?? "", CoreUtil.GetScriptKindFromFileName(virtualFileName));
        if (result.Diagnostics is { Length: > 0 })
        {
            // The runner produces diagnostics without a source file (it doesn't have one yet); associate
            // them with the file now so they are reported against it.
            foreach (var diagnostic in result.Diagnostics)
            {
                diagnostic.SetFile(sourceFile);
            }
            sourceFile.SetDiagnostics([.. sourceFile.Diagnostics() ?? [], .. result.Diagnostics]);
        }
        var supplementalResults = result.Supplemental ?? [];
        var supplementalFiles = new List<SourceFile>(supplementalResults.Length);
        for (int i = 0; i < supplementalResults.Length; i++)
        {
            var supplemental = supplementalResults[i];
            if (supplemental.Mappings == null)
            {
                return (default, NewTransformError(TransformErrorKind.Mappings, null));
            }
            var supplementalProblem = supplemental.Mappings.Validate(supplemental.Text ?? "", content ?? "");
            if (supplementalProblem != null)
            {
                return (default, supplementalProblem);
            }
            var supplementalOptions = baseParseOptions;
            if (!IsSupportedVirtualExtension(supplemental.VirtualExtension))
            {
                return (default, NewTransformError(TransformErrorKind.Response, null));
            }
            var suffix = "." + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + supplemental.VirtualExtension;
            supplementalOptions.FileName = supplementalOptions.FileName.AppendSuffix(suffix);
            supplementalOptions.PathKey = parseOptions.PathKey.AppendCanonicalSuffix(suffix);
            if (isModuleVirtualExtension(supplemental.VirtualExtension))
            {
                supplementalOptions.ExternalModuleIndicatorOptions.Force = true;
            }
            var file = ParserUtil.ParseSourceFile(supplementalOptions, supplemental.Text ?? "", CoreUtil.GetScriptKindFromFileName(supplementalOptions.FileName));
            supplementalFiles.Add(file);
        }
        var files = new SourceFiles { Canonical = sourceFile, Supplemental = supplementalFiles.ToArray() };
        var mapperIdentity = mapper.Identity();
        sourceFile.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            ContentMapper = mapperIdentity,
            TransformIdentity = transformIdentity,
            ParseOptions = baseParseOptions,
            VirtualFileName = virtualFileName,
            OriginalText = content ?? "",
            SpanMap = result.Mappings,
            DiagnosticDirectives = result.DiagnosticDirectives,
            SupplementalSourceFiles = files.Supplemental,
        });
        for (int i = 0; i < files.Supplemental.Length; i++)
        {
            var file = files.Supplemental[i];
            var supplemental = supplementalResults[i];
            file.SetContentMapperInfo(new ContentMapperSourceFileInfo
            {
                ContentMapper = mapperIdentity,
                TransformIdentity = transformIdentity,
                ParseOptions = baseParseOptions,
                VirtualFileName = file.FileName(),
                OriginalText = content ?? "",
                SpanMap = supplemental.Mappings,
                DiagnosticDirectives = supplemental.DiagnosticDirectives,
                CanonicalSourceFile = sourceFile,
            });
        }
        return (files, null);
    }

    private static bool isModuleVirtualExtension(string extension) =>
        extension == TsPathUtil.ExtensionMts || extension == TsPathUtil.ExtensionCts || extension == TsPathUtil.ExtensionMjs || extension == TsPathUtil.ExtensionCjs;

    /// <summary>Go: <c>contentmapper.CheckSupplementalFileNameCollisions</c> — rejects compiler-assigned virtual filenames that name physical files.</summary>
    public static Exception CheckSupplementalFileNameCollisions(SourceFiles files, Func<RootedFilePath, bool> fileExists)
    {
        foreach (var file in files.Supplemental ?? [])
        {
            if (fileExists(file.FileName()))
            {
                return new SupplementalFileCollisionError(file.FileName());
            }
        }
        return null;
    }
}
