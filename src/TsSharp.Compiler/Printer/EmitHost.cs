// Ported from TypeScript v7.1.2: tsc/internal/printer/emithost.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Printing;

// NOTE: EmitHost operations must be thread-safe
public interface EmitHost
{
    CompilerOptions Options();
    SourceFile[] SourceFiles();
    ExtensionRewrite[] ContentMapperExtensionRewrites();
    string ContentMapperExtensionForFileName(RootedFilePath fileName);
    CaseSensitivity CaseSensitivity();
    RootedDirectoryPath CommonSourceDirectory();
    bool IsEmitBlocked(RootedFilePath file);
    Exception WriteFile(RootedFilePath fileName, string text);
    ModuleKind GetEmitModuleFormatOfFile(HasFileName file);
    EmitResolver NewEmitResolver(EmitContext emitContext);
    bool IsSourceFileFromExternalLibrary(SourceFile file);
}
