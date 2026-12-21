// Ported from TypeScript v7.1.2: tsc/internal/printer/sourcefilemetadataprovider.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.TsPath;

namespace TsSharp.Printing;

public interface SourceFileMetaDataProvider
{
    SourceFileMetaData? GetSourceFileMetaData(PathKey path); // Go: *ast.SourceFileMetaData
}
