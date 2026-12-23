// Ported from TypeScript v7.1.2: tsc/internal/ls/host.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.SourceMap;
using TsSharp.TsPath;

namespace TsSharp.LanguageServices;

public readonly record struct WorkspaceFolder(RootedDirectoryPath Path, string Name);

/// <summary>What the language service needs from its owner, a snapshot of a session.</summary>
public interface Host
{
    CaseSensitivity CaseSensitivity();
    (string contents, bool ok) ReadFile(RootedFilePath path);
    Converters Converters();
    UserPreferences GetPreferences(string activeFile);
    WorkspaceFolder[] GetWorkspaceFolders();
    ECMALineInfo? GetECMALineInfo(RootedFilePath fileName);

    /// <summary>May be null: then no file is prepared for auto-imports.</summary>
    Registry? AutoImportRegistry();

    // Used for module specifier completions.
    // ! Do not use for anything else, as this violates the principle that
    // the host is a snapshot-in-time.
    RootedFilePath[] ReadDirectory(RootedDirectoryPath path, string[]? extensions, string[]? excludes, string[]? includes, int depth);
    string[] GetDirectories(RootedDirectoryPath path);
    bool DirectoryExists(RootedDirectoryPath path);
    bool FileExists(RootedFilePath path);
}
