// Ported from TypeScript v7.1.2: tsc/internal/ls/file_rename.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.ModuleSpecifiers;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.LanguageServices;

/// <summary>The new path of a file that is renamed, or that is in a directory that is. Go: a closure, <c>pathUpdater</c>.</summary>
internal readonly struct pathUpdater(RootedPath oldPath, RootedPath newPath, CaseSensitivity caseSensitivity)
{
    public (RootedFilePath path, bool ok) Update(RootedFilePath path)
    {
        if (caseSensitivity.CompareFilePaths(path, TsPathUtil.RootedFilePathFromPath(oldPath)) == 0)
        {
            return (TsPathUtil.RootedFilePathFromPath(newPath), true);
        }
        var (relativePath, ok) = caseSensitivity.RelativeFilePathFromDirectory(TsPathUtil.RootedDirectoryPathFromPath(oldPath), path);
        return ok ? (TsPathUtil.RootedDirectoryPathFromPath(newPath).ResolveRelativeFile(relativePath), true) : default;
    }
}

internal readonly record struct movedFile(SourceFile sourceFile, RootedFilePath newFileName);

public sealed partial class LanguageService
{
    public TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile[] GetEditsForFileRename(Context ctx, DocumentUri oldURI, DocumentUri newURI)
    {
        var oldFile = oldURI.FileName();
        var newFile = newURI.FileName();
        var oldToNew = new pathUpdater(oldFile.AsPath(), newFile.AsPath(), CaseSensitivity());

        var changeTracker = new Tracker(ctx, program.Options(), FormatOptions(), converters);
        updateTsconfigFiles(program, changeTracker, oldToNew, oldFile, newFile);
        updateImportsForFileRename(program, changeTracker, oldToNew);

        var documentChanges = new List<TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile>();

        // When renaming e.g. `foo.d.css.ts` -> `bar.d.css.ts`, also rename `foo.css` -> `bar.css` if it exists.
        if (oldFile.IsDeclarationFile() && newFile.IsDeclarationFile())
        {
            foreach (string ext in TsPathUtil.GetPossibleOriginalInputExtensionForExtension(oldFile.DeclarationFileExtension()))
            {
                var oldOriginalPath = oldFile.ChangeFullExtension(ext);
                if (host.FileExists(oldOriginalPath) &&
                    Array.IndexOf(TsPathUtil.GetPossibleOriginalInputExtensionForExtension(newFile.DeclarationFileExtension()), ext) >= 0)
                {
                    documentChanges.Add(new RenameFile
                    {
                        OldUri = LsConvUtil.FileNameToDocumentURI(oldOriginalPath),
                        NewUri = LsConvUtil.FileNameToDocumentURI(newFile.ChangeFullExtension(ext)),
                    });
                }
            }
        }

        // (Go: a map, in random order.)
        foreach (var (fileName, edits) in changeTracker.GetChanges().changes)
        {
            documentChanges.Add(new TextDocumentEdit
            {
                TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = LsConvUtil.FileNameToDocumentURI(fileName) },
                Edits = Array.ConvertAll(edits, static edit => new TextEditOrAnnotatedTextEditOrSnippetTextEdit(edit)),
            });
        }

        return documentChanges.ToArray();
    }

    private void updateTsconfigFiles(Program program, Tracker changeTracker, pathUpdater oldToNew, RootedFilePath oldPath, RootedFilePath newPath)
    {
        var commandLine = program.CommandLine();
        if (commandLine?.ConfigFile?.SourceFile is not { } configFile)
        {
            return;
        }
        var configDir = configFile.FileName().Directory();
        var jsonObjectLiteral = getTsConfigObjectLiteralExpression(configFile);
        if (jsonObjectLiteral == null)
        {
            return;
        }

        foreach (var (property, propertyName) in objectProperties(jsonObjectLiteral))
        {
            switch (propertyName)
            {
                case "files":
                case "include":
                case "exclude":
                    bool foundExactMatch = updatePathsProperty(property);
                    if (foundExactMatch || propertyName != "include" || !IsArrayLiteralExpression(property.Initializer))
                    {
                        break;
                    }
                    var (oldSpec, isDefault) = commandLine.GetMatchedIncludeSpec(oldPath);
                    if (oldSpec != "" && !isDefault && commandLine.GetMatchedIncludeSpec(newPath).spec == "" && property.Initializer.Elements() is [.., var lastElement])
                    {
                        changeTracker.InsertNodeAfter(
                            configFile,
                            lastElement,
                            changeTracker.NodeFactory.NewStringLiteral(relativePathFromDirectory(configDir, newPath, CaseSensitivity()).AsString(), TokenFlags.None));
                    }
                    break;
                case "compilerOptions":
                    if (IsObjectLiteralExpression(property.Initializer))
                    {
                        updateCompilerOptions(property.Initializer.AsObjectLiteralExpression());
                    }
                    break;
            }
        }

        void updateCompilerOptions(ObjectLiteralExpression compilerOptions)
        {
            foreach (var (property, propertyName) in objectProperties(compilerOptions))
            {
                var option = TsOptionsUtil.CommandLineCompilerOptionsMap.Get(propertyName);
                if (option != null && (option.PathKind.IsRooted() || option.Kind == CommandLineOptionKind.List && option.Elements() is { } elementOption && elementOption.PathKind.IsRooted()))
                {
                    updatePathsProperty(property);
                    continue;
                }

                if (propertyName != "paths" || !IsObjectLiteralExpression(property.Initializer))
                {
                    continue;
                }
                foreach (var (pathsProperty, _) in objectProperties(property.Initializer.AsObjectLiteralExpression()))
                {
                    if (IsArrayLiteralExpression(pathsProperty.Initializer))
                    {
                        updatePathsProperty(pathsProperty);
                    }
                }
            }
        }

        bool updatePathsProperty(PropertyAssignment property)
        {
            bool foundExactMatch = false;
            foreach (var element in IsArrayLiteralExpression(property.Initializer) ? property.Initializer.Elements() ?? [] : [property.Initializer])
            {
                foundExactMatch |= tryUpdateConfigString(element);
            }
            return foundExactMatch;
        }

        bool tryUpdateConfigString(Node element)
        {
            if (!IsStringLiteral(element))
            {
                return false;
            }

            var (updated, ok) = oldToNew.Update(configDir.ResolveFile(element.Text()));
            if (!ok)
            {
                return false;
            }

            var (lspRange, fidelity) = converters.ToLSPRange(configFile, createStringTextRange(configFile, element));
            Debug.Assert(fidelity.IsExact(), "config files are not content-mapped");
            string newText = escapeJSONString(relativePathFromDirectory(configDir, updated, CaseSensitivity()).AsString(), LsUtilities.QuoteCharOfLiteral(element));
            changeTracker.ReplaceRangeWithText(configFile, lspRange, newText);
            return true;
        }
    }

    private ModuleSpecifier updateRelativePath(pathUpdater oldToNew, RootedFilePath oldImportFromPath, RootedFilePath newImportFromPath, string relativeSpecifier)
    {
        var oldAbsolute = oldImportFromPath.Directory().ResolveFile(relativeSpecifier);
        var (newAbsolute, ok) = oldToNew.Update(oldAbsolute);
        return relativeImportPathFromDirectory(newImportFromPath.Directory(), ok ? newAbsolute : oldAbsolute, CaseSensitivity());
    }

    private void updateImportsForFileRename(Program program, Tracker changeTracker, pathUpdater oldToNew)
    {
        var allFiles = program.GetSourceFiles();
        var (checker, done) = program.GetTypeChecker(Context.Background);
        try
        {
            var moduleSpecifierPreferences = UserPreferences().ModuleSpecifierPreferences();

            var movedFiles = new List<movedFile>();
            foreach (var sourceFile in allFiles)
            {
                var (newFileName, ok) = oldToNew.Update(sourceFile.OriginalFileName());
                if (ok)
                {
                    movedFiles.Add(new movedFile(sourceFile, newFileName));
                }
            }

            foreach (var sourceFile in allFiles)
            {
                var oldFileName = sourceFile.OriginalFileName();
                var (newFromOld, fileMoved) = oldToNew.Update(oldFileName);
                var newImportFromPath = fileMoved ? newFromOld : oldFileName;

                foreach (var reference in sourceFile.ReferencedFiles ?? [])
                {
                    if (!TsPathUtil.IsExternalModuleNameRelative(reference.FileName))
                    {
                        continue;
                    }
                    string updated = updateRelativePath(oldToNew, oldFileName, newImportFromPath, reference.FileName).AsString();
                    if (updated != reference.FileName && getReferencePathEdit(sourceFile, reference, updated) is { } edit)
                    {
                        changeTracker.ReplaceTextRangeWithText(sourceFile, edit.range, edit.newText);
                    }
                }

                foreach (var importStringLiteral in sourceFile.Imports() ?? [])
                {
                    string updated = getUpdatedImportSpecifier(program, checker, sourceFile, importStringLiteral, oldToNew, movedFiles, newImportFromPath, fileMoved, moduleSpecifierPreferences);
                    if (updated != "" && updated != importStringLiteral.Text())
                    {
                        changeTracker.ReplaceTextRangeWithText(
                            sourceFile,
                            createStringTextRange(sourceFile, importStringLiteral),
                            LsUtilities.EscapeString(updated, LsUtilities.QuoteCharOfLiteral(importStringLiteral)));
                    }
                }
            }
        }
        finally
        {
            done();
        }
    }

    /// <summary>We assume the source file did not move to a different program. The result is empty if there is nothing to update.</summary>
    /// <param name="sourceFile">old importing source file</param>
    private string getUpdatedImportSpecifier(
        Program program,
        Checker checker,
        SourceFile sourceFile,
        Node importLiteral,
        pathUpdater oldToNew,
        List<movedFile> movedFiles,
        RootedFilePath newImportFromPath,
        bool importingSourceFileMoved,
        ModuleSpecifiers.UserPreferences userPreferences)
    {
        if (isAmbientModuleSymbol(checker.GetSymbolAtLocation(importLiteral)))
        {
            return "";
        }

        // (Go: getSourceFileToImport.)
        var resolvedFileName = program.GetResolvedModuleFromModuleSpecifier(sourceFile, importLiteral)?.ResolvedFileName ?? default;
        if (resolvedFileName.AsString() == "")
        {
            // First fall back: try every file affected by the rename to see if any of them would match the import specifier, and if so, obtain the updated specifier for that file.
            string updated = getUpdatedImportSpecifierFromMovedSourceFiles(program, sourceFile, importLiteral, movedFiles, newImportFromPath, userPreferences);
            if (updated != "" && updated != importLiteral.Text())
            {
                return updated;
            }
            // Fall back to a regular path update for unresolved module.
            return TsPathUtil.IsExternalModuleNameRelative(importLiteral.Text())
                ? updateRelativePath(oldToNew, sourceFile.FileName(), newImportFromPath, importLiteral.Text()).AsString()
                : "";
        }

        var (newFileName, targetUpdated) = oldToNew.Update(resolvedFileName);

        // Optimization: neither the importing or imported file changed.
        if (!targetUpdated && !(importingSourceFileMoved && TsPathUtil.IsExternalModuleNameRelative(importLiteral.Text())))
        {
            return "";
        }

        return ModuleSpecifiersUtil.UpdateModuleSpecifier(
            program.Options(),
            program,
            sourceFile,
            newImportFromPath,
            TsPathUtil.ToModuleSpecifier(importLiteral.Text()),
            targetUpdated ? newFileName : resolvedFileName,
            userPreferences,
            new ModuleSpecifierOptions { OverrideImportMode = program.GetModeForUsageLocation(sourceFile, importLiteral) }).AsString();
    }
}

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// As a fall back for unresolved modules, we'll check every file affected by the rename to see if any of them would match
    /// the import specifier, and if so, we'll obtain the updated specifier for that file.
    /// </summary>
    internal static string getUpdatedImportSpecifierFromMovedSourceFiles(Program program, SourceFile sourceFile, Node importLiteral, List<movedFile> movedFiles, RootedFilePath importingSourceFileName, ModuleSpecifiers.UserPreferences userPreferences)
    {
        var options = new ModuleSpecifierOptions { OverrideImportMode = program.GetModeForUsageLocation(sourceFile, importLiteral) };
        foreach (var candidate in movedFiles)
        {
            if (specifierOf(candidate.sourceFile.FileName()) == importLiteral.Text())
            {
                return specifierOf(candidate.newFileName);
            }
        }
        return "";

        string specifierOf(RootedFilePath toFileName) =>
            ModuleSpecifiersUtil.UpdateModuleSpecifier(
                program.Options(),
                program,
                sourceFile,
                importingSourceFileName,
                TsPathUtil.ToModuleSpecifier(importLiteral.Text()),
                toFileName,
                userPreferences,
                options).AsString();
    }

    internal static TextRange createStringTextRange(SourceFile sourceFile, Node node) =>
        new(ScannerUtil.GetTokenPosOfNode(node, sourceFile, false) + 1, node.End() - 1);

    /// <summary>
    /// Reference directive paths have no escape syntax. A path containing the
    /// directive's quote is written with the other quote character instead, and a
    /// path containing both quotes or a line terminator cannot be written at all.
    /// </summary>
    internal static (TextRange range, string newText)? getReferencePathEdit(SourceFile sourceFile, FileReference reference, string path)
    {
        if (StringUtil.ContainsLineBreak(path))
        {
            return null;
        }
        string text = sourceFile.Text();
        var range = reference.TextRange;
        char quote = text[range.Pos - 1];
        if (!path.Contains(quote))
        {
            return (range, path);
        }
        char otherQuote = quote == '"' ? '\'' : '"';
        if (path.Contains(otherQuote) || range.End >= text.Length || text[range.End] != quote)
        {
            return null;
        }
        return (new TextRange(range.Pos - 1, range.End + 1), otherQuote + path + otherQuote);
    }

    internal static ObjectLiteralExpression getTsConfigObjectLiteralExpression(SourceFile tsConfigSourceFile) =>
        tsConfigSourceFile?.Statements?.Nodes is [var statement, ..] && IsObjectLiteralExpression(statement.Expression())
            ? statement.Expression().AsObjectLiteralExpression()
            : null;

    /// <summary>Go: <c>forEachObjectProperty</c>.</summary>
    internal static IEnumerable<(PropertyAssignment property, string propertyName)> objectProperties(ObjectLiteralExpression objectLiteral)
    {
        foreach (var property in objectLiteral.Properties.Nodes)
        {
            if (IsPropertyAssignment(property) && TryGetTextOfPropertyName(property.Name()) is (var name, true))
            {
                yield return (property.AsPropertyAssignment(), name);
            }
        }
    }

    internal static FileSpec relativePathFromDirectory(RootedDirectoryPath fromDirectory, RootedFilePath to, CaseSensitivity caseSensitivity)
    {
        var (relativePath, ok) = caseSensitivity.RelativePathFromDirectory(fromDirectory, to);
        return TsPathUtil.ToFileSpec(ok ? relativePath.AsString() : to.AsString());
    }

    internal static ModuleSpecifier relativeImportPathFromDirectory(RootedDirectoryPath fromDirectory, RootedFilePath to, CaseSensitivity caseSensitivity)
    {
        var (relativePath, ok) = caseSensitivity.RelativePathFromDirectory(fromDirectory, to);
        return ok ? relativePath.AsModuleSpecifier() : to.AsModuleSpecifier();
    }

    internal static bool isAmbientModuleSymbol(Symbol symbol) => symbol != null && Array.Exists(symbol.Declarations() ?? [], IsModuleWithStringLiteralName);
}
