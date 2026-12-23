// Ported from TypeScript v7.1.2: tsc/internal/ls/languageservice.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.SourceMap;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.LanguageServices;

/// <summary>
/// Answers the requests of an editor about one program. As in Go it is made for one request, from a snapshot in time, and
/// is not safe for use by several threads.
/// </summary>
public sealed partial class LanguageService : SourceMap.Host
{
    internal readonly ProjectID projectID;
    internal readonly Host host;
    internal readonly UserPreferences activeConfig;
    internal readonly Program program;
    internal readonly Converters converters;
    internal readonly Dictionary<PathKey, DocumentPositionMapper> documentPositionMappers = [];

    /// <summary>Go: <c>NewLanguageService</c>.</summary>
    public LanguageService(ProjectID projectID, Program program, Host host, string activeFile)
    {
        this.projectID = projectID;
        this.host = host;
        this.program = program;
        converters = host.Converters();
        activeConfig = host.GetPreferences(activeFile);
    }

    public Program GetProgram() => program;

    public UserPreferences UserPreferences() => activeConfig;

    public FormatCodeSettings FormatOptions() => activeConfig.FormatCodeSettings;

    internal (Program program, SourceFile file) tryGetProgramAndFile(RootedFilePath fileName) => (program, program.GetSourceFile(fileName));

    internal (Program program, SourceFile file) getProgramAndFile(DocumentUri documentURI)
    {
        var fileName = documentURI.FileName();
        var file = program.GetSourceFile(fileName);
        return file != null ? (program, file) : throw new InvalidOperationException("file not found: " + fileName.AsString());
    }

    public DocumentPositionMapper GetDocumentPositionMapper(RootedFilePath fileName)
    {
        var path = program.PathKeyForFileName(fileName);
        if (!documentPositionMappers.TryGetValue(path, out var d))
        {
            d = SourceMapUtil.GetDocumentPositionMapper(this, fileName);
            documentPositionMappers.Add(path, d);
        }
        return d;
    }

    public (string text, bool ok) ReadFile(RootedFilePath fileName) => host.ReadFile(fileName);

    public CaseSensitivity CaseSensitivity() => host.CaseSensitivity();

    public ECMALineInfo GetECMALineInfo(RootedFilePath fileName) => host.GetECMALineInfo(fileName);

    /// <summary>
    /// getPreparedAutoImportView returns an auto-import view for the given file if the registry is prepared
    /// to provide up-to-date auto-imports for it. If not, it returns ErrNeedsAutoImports.
    /// </summary>
    internal (View view, Exception err) getPreparedAutoImportView(SourceFile fromFile, Checker typeChecker)
    {
        var registry = host.AutoImportRegistry();
        var registryFile = fromFile.CanonicalSourceFile() ?? fromFile;
        if (!registry.IsPreparedForImportingFile(registryFile.FileName(), projectID, UserPreferences()))
        {
            return (null, LanguageServiceUtil.ErrNeedsAutoImports);
        }

        return (getCurrentAutoImportView(fromFile, typeChecker), null);
    }

    /// <summary>
    /// getCurrentAutoImportView returns an auto-import view for the given file, based on the current state
    /// of the auto-import registry, which may or may not be up-to-date.
    /// </summary>
    internal View getCurrentAutoImportView(SourceFile fromFile, Checker typeChecker) =>
        AutoImportUtil.NewView(
            host.AutoImportRegistry(),
            fromFile,
            projectID,
            program,
            typeChecker,
            UserPreferences().ModuleSpecifierPreferences());

    /// <summary>Used for module specifier completions.</summary>
    public bool DirectoryExists(RootedDirectoryPath path) => host.DirectoryExists(path);

    /// <summary>Used for module specifier completions.</summary>
    public RootedFilePath[] ReadDirectory(RootedDirectoryPath path, string[] extensions, string[] includes) =>
        host.ReadDirectory(path, extensions, null /*excludes*/, includes, VfsMatchUtil.UnlimitedDepth);

    public string[] GetDirectories(RootedDirectoryPath path) => host.GetDirectories(path);
}
