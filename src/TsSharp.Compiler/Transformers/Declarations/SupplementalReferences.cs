// Ported from TypeScript v7.1.2: tsc/internal/transformers/declarations/supplementalreferences.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Transformers.Declarations;

/// <summary>
/// SupplementalReferencesTransformer adds triple-slash path references from a content mapper's
/// canonical declaration output to the declaration files emitted for its supplemental files.
/// This ensures that consumers loading the canonical declaration also include the supplemental types.
/// </summary>
public sealed class SupplementalReferencesTransformer
{
    internal DeclarationEmitHost host;
    internal SourceFile[] supplementalFiles;
    internal RootedFilePath declarationFilePath;
    internal bool forceDeclarationPaths;

    public SourceFile TransformSourceFile(SourceFile sourceFile)
    {
        foreach (var supplemental in supplementalFiles ?? [])
        {
            if (!host.SourceFileMayBeEmitted(supplemental, forceDeclarationPaths))
            {
                continue;
            }
            var declarationPath = host.GetOutputPathsFor(supplemental, forceDeclarationPaths).DeclarationFilePath();
            if (declarationPath.IsEmpty)
            {
                continue;
            }
            var (relativePath, ok) = host.CaseSensitivity().RelativePathFromFile(declarationFilePath, declarationPath);
            if (!ok)
            {
                throw new InvalidOperationException("supplemental declaration output must share a root with the primary declaration");
            }
            sourceFile.ReferencedFiles ??= new List<FileReference>();
            sourceFile.ReferencedFiles.Add(new FileReference
            {
                TextRange = CoreUtil.NewTextRange(-1, -1),
                FileName = relativePath.AsModuleSpecifier().AsString(),
            });
        }
        return sourceFile;
    }

    public Diagnostic[] GetDiagnostics()
    {
        return null;
    }
}

public static partial class DeclarationsUtil
{
    public static SupplementalReferencesTransformer NewSupplementalReferencesTransformer(DeclarationEmitHost host, SourceFile sourceFile, RootedFilePath declarationFilePath, bool forceDeclarationPaths)
    {
        return new SupplementalReferencesTransformer
        {
            host = host,
            supplementalFiles = sourceFile.SupplementalSourceFiles(),
            declarationFilePath = declarationFilePath,
            forceDeclarationPaths = forceDeclarationPaths,
        };
    }
}
