// SHIM (lane compiler): the API of tsc/internal/transformers/declarations that the compiler package's emitter calls
// (transform.go: OutputPaths, DeclarationEmitHost, NewDeclarationTransformer; supplementalreferences.go). Owner: lane 16
// (wip/declarations) — when its port lands on main, delete this file and keep these names.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.ModuleSpecifiers;
using TsSharp.Printing;
using TsSharp.TsPath;

namespace TsSharp.Transformers.Declarations;

/// <summary>Go: <c>declarations.OutputPaths</c>.</summary>
public interface OutputPaths
{
    RootedFilePath DeclarationFilePath();
    RootedFilePath JsFilePath();
}

/// <summary>Go: <c>declarations.DeclarationEmitHost</c> — used to be passed in the TransformationContext, which is now just an EmitContext.</summary>
public interface DeclarationEmitHost : ModuleSpecifierGenerationHost
{
    // ContentMapperExtensionRewrites, CaseSensitivity: from OutputPathsHost (via ModuleSpecifierGenerationHost).
    SourceFile GetSourceFileFromReference(SourceFile origin, FileReference @ref);
    OutputPaths GetOutputPathsFor(SourceFile file, bool forceDtsPaths);
    bool SourceFileMayBeEmitted(SourceFile file, bool forceDtsEmit);
}

/// <summary>Go: <c>declarations.DeclarationTransformer</c>.</summary>
public sealed class DeclarationTransformer
{
    public SourceFile TransformSourceFile(SourceFile sourceFile) =>
        throw new NotImplementedException("port: transformers/declarations/transform.go:TransformSourceFile");

    public Diagnostic[] GetDiagnostics() =>
        throw new NotImplementedException("port: transformers/declarations/transform.go:GetDiagnostics");
}

/// <summary>Go: <c>declarations.SupplementalReferencesTransformer</c>.</summary>
public sealed class SupplementalReferencesTransformer
{
    public SourceFile TransformSourceFile(SourceFile sourceFile) =>
        throw new NotImplementedException("port: transformers/declarations/supplementalreferences.go:TransformSourceFile");

    public Diagnostic[] GetDiagnostics() =>
        throw new NotImplementedException("port: transformers/declarations/supplementalreferences.go:GetDiagnostics");
}

public static partial class DeclarationsUtil
{
    /// <summary>Go: <c>declarations.NewDeclarationTransformer</c>.</summary>
    public static DeclarationTransformer NewDeclarationTransformer(DeclarationEmitHost host, EmitResolver resolver, CompilerOptions compilerOptions, RootedFilePath declarationFilePath) =>
        throw new NotImplementedException("port: transformers/declarations/transform.go:NewDeclarationTransformer");

    /// <summary>Go: <c>declarations.NewSupplementalReferencesTransformer</c>.</summary>
    public static SupplementalReferencesTransformer NewSupplementalReferencesTransformer(DeclarationEmitHost host, SourceFile sourceFile, RootedFilePath declarationFilePath, bool forceDeclarationPaths) =>
        throw new NotImplementedException("port: transformers/declarations/supplementalreferences.go:NewSupplementalReferencesTransformer");
}
