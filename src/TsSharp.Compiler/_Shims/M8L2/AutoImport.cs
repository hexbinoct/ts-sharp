// Shim for TypeScript v7.1.2: tsc/internal/ls/autoimport/{registry,view}.go, until lane M8 L7 ports them.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.TsPath;

namespace TsSharp.LanguageServices.AutoImport;

/// <summary>Identifies a project; a key of dictionaries, so implementations need value equality. Go: <c>interface { fmt.Stringer }</c>.</summary>
public interface ProjectID
{
    string String();
}

public sealed partial class Registry;

public sealed partial class View;

public static partial class AutoImportUtil
{
    /// <summary>Go: a method of <c>*Registry</c>, which may be nil.</summary>
    public static bool IsPreparedForImportingFile(this Registry? r, RootedFilePath fileName, ProjectID projectID, UserPreferences preferences) =>
        r != null ? throw new NotImplementedException("port: autoimport/registry.go:Registry.IsPreparedForImportingFile") : false;

    public static View NewView(Registry? registry, SourceFile importingFile, ProjectID projectID, Compiling.Program program, Checker typeChecker, ModuleSpecifiers.UserPreferences preferences) =>
        throw new NotImplementedException("port: autoimport/view.go:NewView");
}
