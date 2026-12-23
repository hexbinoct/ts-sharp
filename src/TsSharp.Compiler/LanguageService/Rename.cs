// Ported from TypeScript v7.1.2: tsc/internal/ls/rename.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Message = TsSharp.DiagnosticMessages.Message;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

/// <summary>
/// RenameInfo represents the result of a rename validation check.
/// It is used by the `textDocument/prepareRename` LSP handler.
/// </summary>
public readonly record struct RenameInfo
{
    public bool CanRename { get; init; }
    public string LocalizedErrorMessage { get; init; }
    public string DisplayName { get; init; }
    public Range TriggerSpan { get; init; }

    /// <summary>Set if the rename of a module specifier renames a file.</summary>
    public RootedPath FileToRename { get; init; }

    public RootedPath NewFileName { get; init; }
}

public sealed partial class LanguageService
{
    /// <summary>Null if two edits put different texts at one place.</summary>
    private static Dictionary<DocumentUri, TextEdit[]> deduplicateRenameEdits(List<(DocumentUri uri, TextEdit edit)> mappedEdits)
    {
        var editTexts = new Dictionary<(DocumentUri, Range), string>();
        var edits = new Dictionary<DocumentUri, List<TextEdit>>();
        foreach (var (uri, edit) in mappedEdits)
        {
            if (!editTexts.TryAdd((uri, edit.Range), edit.NewText))
            {
                if (editTexts[(uri, edit.Range)] != edit.NewText)
                {
                    return null;
                }
                continue;
            }
            if (!edits.TryGetValue(uri, out var editsOfFile))
            {
                edits.Add(uri, editsOfFile = []);
            }
            editsOfFile.Add(edit);
        }
        var changes = new Dictionary<DocumentUri, TextEdit[]>(edits.Count);
        foreach (var (uri, editsOfFile) in edits)
        {
            changes.Add(uri, editsOfFile.ToArray());
        }
        return changes;
    }

    public (WorkspaceEditOrNull result, Exception err) ProvideRename(Context ctx, RenameParams @params, CrossProjectOrchestrator orchestrator) =>
        handleCrossProject(
            ctx,
            @params,
            orchestrator,
            static (ls, ctx, @params, data, options) => ls.symbolAndEntriesToRename(ctx, @params, data, options),
            combineRenameResponse,
            true /*isRename*/,
            false /*implementations*/,
            default,
            null /*defaultProjectData*/);

    public RenameInfo GetRenameInfo(Context ctx, string newName, DocumentUri documentURI, Position position)
    {
        var (program, sourceFile) = getProgramAndFile(documentURI);
        foreach (var mapped in converters.FromLSPPositionForSourceFile(sourceFile, position, Feature.Rename))
        {
            if (!mapped.Fidelity.IsExact())
            {
                continue;
            }
            var node = GetTouchingPropertyName(mapped.Script, mapped.Position);
            node = getAdjustedLocation(node, true /*forRename*/, mapped.Script);
            if (nodeIsEligibleForRename(node) && getRenameInfoForNode(ctx, newName, node, mapped.Script, program) is { } renameInfo)
            {
                return renameInfo;
            }
        }
        return getRenameInfoError(ctx, Diagnostics.You_cannot_rename_this_element);
    }

    private (WorkspaceEditOrNull result, Exception err) symbolAndEntriesToRename(Context ctx, RenameParams @params, SymbolAndEntriesData data, symbolEntryTransformOptions options)
    {
        _ = options;
        if (!nodeIsEligibleForRename(data.OriginalNode))
        {
            return (default, null);
        }

        // Defense-in-depth: validate rename eligibility even if the client skipped prepareRename.
        // Use getRenameInfoForNode directly with the already-resolved node to avoid
        // re-resolving the position and polluting state baselines.
        var sourceFile = GetSourceFileOfNode(data.OriginalNode);
        if (getRenameInfoForNode(ctx, @params.NewName, data.OriginalNode, sourceFile, program) is not { CanRename: true })
        {
            return (default, null);
        }

        var mappedEdits = new List<(DocumentUri uri, TextEdit edit)>();
        var (ch, done) = program.GetTypeChecker(ctx);
        try
        {
            var quotePreference = LsUtilities.GetQuotePreference(sourceFile, UserPreferences());
            bool useAliasesForRename = UserPreferences().ProvidePrefixAndSuffixTextForRename.IsTrueOrUnknown();
            bool renameToNonIdentifier = useAliasesForRename && !ScannerUtil.IsIdentifierText(@params.NewName, LanguageVariant.Standard);

            var entries = new List<ReferenceEntry>();
            foreach (var symbolAndEntries in data.SymbolsAndEntries)
            {
                // A non-identifier name cannot be bound as a local, so `import { foo }` becomes
                // `import { "new-name" as foo }` and uses of the local `foo` are left alone.
                if (renameToNonIdentifier && symbolAndEntries.definition?.symbol is { } symbol &&
                    GetDeclarationOfKind(symbol, Kind.ImportSpecifier) is { } spec && spec.PropertyName() == null && !isRenamingImportSpecifierLocal(data.OriginalNode, spec, ch))
                {
                    foreach (var entry in symbolAndEntries.references)
                    {
                        if (entry.kind != entryKind.Range && entry.node != null && GetReparsedNodeForNode(entry.node) == spec.Name())
                        {
                            entries.Add(entry);
                        }
                    }
                    continue;
                }
                entries.AddRange(symbolAndEntries.references);
            }

            foreach (var entry in entries)
            {
                var uri = getFileNameOfEntry(entry);
                if (UserPreferences().AllowRenameOfImportPath != Tristate.TSTrue && entry.node != null && IsStringLiteralLike(entry.node) && TryGetImportFromModuleSpecifier(entry.node) != null)
                {
                    continue;
                }
                string jsxAttributeText = "";
                if (entry.kind != entryKind.Range && entry.node != null && IsStringLiteral(entry.node) && IsJsxAttribute(entry.node.Parent))
                {
                    // JSX attribute strings have no escapes, so a name the quotes cannot hold replaces the whole initializer.
                    jsxAttributeText = getJsxAttributeTextForRename(entry, @params.NewName);
                }
                var (range, ok) = renameEditRange(entry);
                if (!ok)
                {
                    // The occurrence lies outside a verbatim span of a content-mapped file, so it cannot be
                    // written back to the original text. Skip it and keep renaming the remaining occurrences.
                    continue;
                }
                mappedEdits.Add((uri, new TextEdit
                {
                    Range = range,
                    NewText = jsxAttributeText != "" ? jsxAttributeText : getTextForRename(data.OriginalNode, entry, @params.NewName, ch, quotePreference, useAliasesForRename),
                }));
            }
        }
        finally
        {
            done();
        }
        return (deduplicateRenameEdits(mappedEdits) is { } changes ? new WorkspaceEdit { Changes = changes } : default(WorkspaceEditOrNull), null);
    }

    /// <summary>
    /// getJsxAttributeTextForRename returns the text for a renamed JSX attribute string. When its quotes
    /// can contain the new name, the edit keeps the entry's range inside the quotes; otherwise the entry's
    /// range widens to the whole string so the edit can replace the initializer.
    /// </summary>
    private string getJsxAttributeTextForRename(ReferenceEntry entry, string newName)
    {
        var sourceFile = GetSourceFileOfNode(entry.node);
        int start = ScannerUtil.GetTokenPosOfNode(entry.node, sourceFile, false /*includeJSDoc*/);
        if (jsxAttributeStringCanContain(newName, sourceFile.Text()[start]))
        {
            return newName;
        }
        entry.sourceFile = sourceFile;
        entry.textRange = new TextRange(start, entry.node.End());
        entry.lspRange = null;
        return jsxAttributeInitializerText(sourceFile, UserPreferences(), newName);
    }

    /// <summary>
    /// renameEditRange returns the LSP range at which a rename occurrence should be edited. For occurrences in
    /// content-mapped files it maps the transformed range strictly, returning ok=false when the occurrence is
    /// not fully within a single verbatim span, so the caller can skip an edit that cannot be applied to the
    /// original text.
    /// </summary>
    private (Range range, bool ok) renameEditRange(ReferenceEntry entry)
    {
        resolveEntry(entry);
        if (entry.node == null)
        {
            var (location, fidelity) = sourceFileRangeToLSPLocation(entry.sourceFile, entry.textRange.Value);
            return (location.Range, fidelity.IsExact());
        }
        var sourceFile = GetSourceFileOfNode(entry.node);
        if (sourceFile == null || sourceFile.SpanMap() == null)
        {
            return (getRangeOfEntry(entry), true);
        }
        var (lspRange, rangeFidelity) = converters.ToLSPRange(sourceFile, entry.textRange.Value);
        return (lspRange, rangeFidelity.IsExact());
    }

    /// <summary>getRenameInfoForNode performs detailed validation for a rename operation on a specific node. Null if it is no symbol to rename.</summary>
    private RenameInfo? getRenameInfoForNode(Context ctx, string newName, Node node, SourceFile sourceFile, Program program)
    {
        var (ch, done) = program.GetTypeChecker(ctx);
        try
        {
            var symbol = ch.GetSymbolAtLocation(node);
            if (symbol == null)
            {
                if (IsStringLiteralLike(node))
                {
                    // Allow renaming of string literal types with contextual string literal types
                    var type = getContextualTypeFromParentOrAncestorTypeNode(node, ch);
                    if (type != null && (type.IsStringLiteral() || type.IsUnion() && Array.TrueForAll(type.Types(), static t => t.IsStringLiteral())))
                    {
                        return getRenameInfoSuccess(node, sourceFile, node.Text(), converters);
                    }
                }
                else if (IsLabelName(node))
                {
                    return getRenameInfoSuccess(node, sourceFile, node.Text(), converters);
                }
                return null;
            }

            // Only allow a symbol to be renamed if it actually has at least one declaration.
            if (symbol.Declarations() is not { Length: > 0 })
            {
                return null;
            }

            if (renameBlockedReason(sourceFile, node, symbol, ch, program) is { } message)
            {
                return getRenameInfoError(ctx, message);
            }

            if (IsStringLiteralLike(node) && TryGetImportFromModuleSpecifier(node) != null)
            {
                return UserPreferences().AllowRenameOfImportPath.IsTrue() ? getRenameInfoForModule(ctx, newName, node, sourceFile, symbol) : null;
            }

            return getRenameInfoSuccess(node, sourceFile, ch.SymbolToString(symbol), converters);
        }
        finally
        {
            done();
        }
    }

    /// <summary>
    /// renameBlockedReason returns a non-nil diagnostic message if the rename should be blocked
    /// because the symbol is a library definition, a default keyword, or would cross node_modules boundaries.
    /// </summary>
    private Message renameBlockedReason(SourceFile sourceFile, Node node, Symbol symbol, Checker ch, Program program)
    {
        foreach (var declaration in symbol.Declarations())
        {
            if (isDefinedInLibraryFile(program, declaration))
            {
                return Diagnostics.You_cannot_rename_elements_that_are_defined_in_the_standard_TypeScript_library;
            }
        }

        // Cannot rename `default` as in `import { default as foo } from "./someModule"`
        if (IsIdentifier(node) && node.Text() == "default" && symbol.Parent() != null && (symbol.Parent().Flags() & SymbolFlags.Module) != 0)
        {
            return Diagnostics.You_cannot_rename_this_element;
        }

        return wouldRenameInOtherNodeModules(sourceFile, symbol, ch, UserPreferences());
    }

    /// <summary>getRenameInfoForModule handles rename validation for module specifiers.</summary>
    private RenameInfo? getRenameInfoForModule(Context ctx, string newName, Node specifier, SourceFile sourceFile, Symbol moduleSymbol)
    {
        if (!TsPathUtil.IsExternalModuleNameRelative(specifier.Text()))
        {
            return getRenameInfoError(ctx, Diagnostics.You_cannot_rename_a_module_via_a_global_import);
        }
        if (!ClientSupportsDocumentChanges(ctx) || !ClientSupportsRenameResourceOperations(ctx))
        {
            return getRenameInfoError(ctx, Diagnostics.File_rename_is_not_supported_by_the_editor);
        }

        var moduleSourceFile = Array.Find(moduleSymbol.Declarations(), IsSourceFile);
        if (moduleSourceFile == null)
        {
            return null;
        }

        var fileName = moduleSourceFile.AsSourceFile().FileName();
        RootedPath withoutIndex = default;
        if (!specifier.Text().EndsWith("/index", StringComparison.Ordinal) && !specifier.Text().EndsWith("/index.js", StringComparison.Ordinal))
        {
            withoutIndex = tryRemoveIndexFileName(fileName);
        }

        var displayName = withoutIndex.AsString() != "" ? withoutIndex : fileName.AsPath();
        var newFileName = getNewFileNameForModuleRename(displayName, specifier.Text(), newName);

        // Span should only be the last component of the path. + 1 to account for the quote character.
        int indexAfterLastSlash = specifier.Text().LastIndexOf('/') + 1;
        int start = GetStartOfNode(specifier, sourceFile, false /*includeJSDoc*/) + 1 + indexAfterLastSlash;
        int length = specifier.Text().Length - indexAfterLastSlash;

        var (triggerSpan, fidelity) = converters.ToLSPRange(sourceFile, new TextRange(start, start + length));
        if (!fidelity.IsExact())
        {
            return null;
        }
        return new RenameInfo
        {
            CanRename = true,
            DisplayName = specifier.Text()[indexAfterLastSlash..],
            TriggerSpan = triggerSpan,
            FileToRename = displayName,
            NewFileName = newFileName,
        };
    }

    /// <summary>
    /// Adjust the new name based on the old path that an import specifier resolves to.
    /// For example, if specifier "a.js" resolves to file a.ts, renaming "a.js" -> "b.js" should mean file rename a.ts -> b.ts.
    /// </summary>
    private RootedPath getNewFileNameForModuleRename(RootedPath oldPath, string specifierText, string newName)
    {
        var oldFileName = TsPathUtil.RootedFilePathFromPath(oldPath);
        var newPath = oldPath.Directory().ResolveFile(newName);
        var caseSensitivity = host.CaseSensitivity();
        string oldExt = oldFileName.IsDeclarationFile() ? oldFileName.DeclarationFileExtension() : oldFileName.AnyExtension([] /*extensions*/, caseSensitivity);
        if (!newPath.HasExtension())
        {
            newPath = newPath.AppendSuffix(oldExt);
        }
        else if (newPath.AnyExtension([] /*extensions*/, caseSensitivity) == TsPathUtil.GetAnyExtensionFromPath(specifierText, [] /*extensions*/, caseSensitivity))
        {
            newPath = newPath.ChangeAnyExtension(oldExt, [] /*extensions*/, caseSensitivity);
        }
        return newPath.AsPath();
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool nodeIsEligibleForRename(Node node) => node?.Kind switch
    {
        Kind.Identifier or Kind.PrivateIdentifier or Kind.StringLiteral or Kind.NoSubstitutionTemplateLiteral or Kind.ThisKeyword => true,
        Kind.NumericLiteral => isLiteralNameOfPropertyDeclarationOrIndexAccess(node),
        _ => false,
    };

    /// <summary>isDefinedInLibraryFile checks if a declaration is from a default library file (e.g., lib.d.ts).</summary>
    internal static bool isDefinedInLibraryFile(Program program, Node declaration)
    {
        var declSourceFile = GetSourceFileOfNode(declaration);
        return program.IsSourceFileDefaultLibrary(declSourceFile.PathKey()) && declSourceFile.FileName().IsDeclarationFile();
    }

    /// <summary>wouldRenameInOtherNodeModules checks if renaming the symbol would affect node_modules.</summary>
    internal static Message wouldRenameInOtherNodeModules(SourceFile originalFile, Symbol symbol, Checker ch, UserPreferences preferences)
    {
        if (!preferences.ProvidePrefixAndSuffixTextForRename.IsTrueOrUnknown() && (symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            var importSpecifier = Array.Find(symbol.Declarations() ?? [], IsImportSpecifier);
            if (importSpecifier != null && importSpecifier.PropertyName() == null)
            {
                symbol = ch.GetAliasedSymbol(symbol);
            }
        }

        if (symbol.Declarations() is not { Length: > 0 } declarations)
        {
            return null;
        }

        string originalPackage = ModuleUtil.NodeModulePackageRootForFile(originalFile.FileName()).AsString();
        if (originalPackage == "")
        {
            // Original source file is not in node_modules.
            foreach (var declaration in declarations)
            {
                // (Go: isInsideNodeModules of symbols.go.)
                if (GetSourceFileOfNode(declaration).FileName().ContainsLowercaseDirectorySequence("/node_modules/"))
                {
                    return Diagnostics.You_cannot_rename_elements_that_are_defined_in_a_node_modules_folder;
                }
            }
            return null;
        }

        // Original source file is in node_modules.
        foreach (var declaration in declarations)
        {
            string declPackage = ModuleUtil.NodeModulePackageRootForFile(GetSourceFileOfNode(declaration).FileName()).AsString();
            if (declPackage != "" && declPackage != originalPackage)
            {
                return Diagnostics.You_cannot_rename_elements_that_are_defined_in_another_node_modules_folder;
            }
        }
        return null;
    }

    public static bool ClientSupportsWillRenameFiles(Context ctx) => LsProtoUtil.GetClientCapabilities(ctx).Workspace.FileOperations.WillRename;

    public static bool ClientSupportsDocumentChanges(Context ctx) => LsProtoUtil.GetClientCapabilities(ctx).Workspace.WorkspaceEdit.DocumentChanges;

    public static bool ClientSupportsRenameResourceOperations(Context ctx) =>
        Array.IndexOf(LsProtoUtil.GetClientCapabilities(ctx).Workspace.WorkspaceEdit.ResourceOperations ?? [], ResourceOperationKind.Rename) >= 0;

    /// <summary>The directory of an index file; an empty path for any other file.</summary>
    internal static RootedPath tryRemoveIndexFileName(RootedFilePath fileName)
    {
        if (TsPathUtil.RemoveFileExtension(fileName.BaseName()) == "index")
        {
            var (root, relative) = fileName.RootAndRelativePath();
            if ((root.AsString() == "/" || root.AsPath().IsDynamic()) && TsPathUtil.RemoveFileExtension(relative) == "index")
            {
                return default;
            }
            return fileName.Directory().AsPath();
        }
        return default;
    }

    internal static string getTextForRename(Node originalNode, ReferenceEntry entry, string newText, Checker ch, QuotePreference quotePreference, bool useAliasesForRename)
    {
        if (entry.kind == entryKind.Range)
        {
            return newText;
        }

        if (useAliasesForRename && (IsIdentifier(originalNode) || IsStringLiteralLike(originalNode)))
        {
            var node = GetReparsedNodeForNode(entry.node);
            var kind = entry.kind;
            var parent = node.Parent;
            string name = originalNode.Text();
            string propertyText = quoteNonIdentifierName(newText, quotePreference);
            bool isShorthandAssignment = IsShorthandPropertyAssignment(parent);
            if (isShorthandAssignment || isObjectBindingElementWithoutPropertyName(parent) && parent.Name() == node && parent.AsBindingElement().DotDotDotToken == null)
            {
                if (kind == entryKind.SearchedLocalFoundProperty)
                {
                    return name + ": " + newText;
                }
                if (kind == entryKind.SearchedPropertyFoundLocal)
                {
                    return propertyText + ": " + name;
                }
                // In `const o = { x }; o.x`, symbolAtLocation at `x` in `{ x }` is the property symbol.
                // For a binding element `const { x } = o;`, symbolAtLocation at `x` is the property symbol.
                if (isShorthandAssignment)
                {
                    var grandParent = parent.Parent;
                    if (IsObjectLiteralExpression(grandParent) && IsBinaryExpression(grandParent.Parent) && IsModuleExportsAccessExpression(grandParent.Parent.AsBinaryExpression().Left))
                    {
                        return name + ": " + newText;
                    }
                    return propertyText + ": " + name;
                }
                return name + ": " + newText;
            }
            if (IsImportSpecifier(parent) && parent.PropertyName() == null)
            {
                // If the original symbol was using this alias, just rename the alias.
                if (isRenamingImportSpecifierLocal(originalNode, parent, ch))
                {
                    return name + " as " + newText;
                }
                return propertyText != newText ? propertyText + " as " + name : newText;
            }
            if (IsExportSpecifier(parent) && parent.PropertyName() == null)
            {
                // If the symbol for the node is same as declared node symbol use prefix text
                bool usePrefix = originalNode == entry.node || ch.GetSymbolAtLocation(originalNode) == ch.GetSymbolAtLocation(entry.node);
                if (IsStringLiteralLike(node))
                {
                    // For `export { "a b" } from "m"`, the edit range covers the literal's contents
                    // between its quotes, so the text closes and reopens them around " as ".
                    var quoteChar = LsUtilities.QuoteCharOfLiteral(node);
                    var (exportName, localName) = usePrefix ? (name, newText) : (newText, name);
                    return stringLiteralRenameText(node, $"{LsUtilities.EscapeString(exportName, quoteChar)}{(char)quoteChar} as {(char)quoteChar}{LsUtilities.EscapeString(localName, quoteChar)}");
                }
                return usePrefix ? name + " as " + propertyText : propertyText + " as " + name;
            }
        }

        if (IsStringLiteralLike(entry.node))
        {
            return stringLiteralRenameText(entry.node, LsUtilities.EscapeString(newText, LsUtilities.QuoteCharOfLiteral(entry.node)));
        }

        // If the node is a numerical indexing literal, then add quotes around the property access.
        if (IsNumericLiteral(entry.node) && IsAccessExpression(entry.node.Parent))
        {
            return LsUtilities.QuoteString(newText, quotePreference.GetQuoteChar());
        }

        // A numeric property name, as in `{ 0: x }`, keeps a new name that is a non-negative number
        // and must be quoted when the new name is not an identifier.
        if (IsNumericLiteral(entry.node) && IsDeclarationName(entry.node))
        {
            return !newText.StartsWith('-') && JsNumUtil.IsNumericLiteralName(newText) ? newText : quoteNonIdentifierName(newText, quotePreference);
        }

        if (IsIdentifier(entry.node) && isModuleExportNameOfSpecifier(entry.node))
        {
            return quoteNonIdentifierName(newText, quotePreference);
        }

        return newText;
    }

    internal static bool isRenamingImportSpecifierLocal(Node originalNode, Node importSpecifier, Checker ch)
    {
        var originalSymbol = IsExportSpecifier(originalNode.Parent) ? ch.GetExportSpecifierLocalTargetSymbol(originalNode.Parent) : ch.GetSymbolAtLocation(originalNode);
        return originalSymbol != null && Array.IndexOf(originalSymbol.Declarations() ?? [], importSpecifier) >= 0;
    }

    /// <summary>
    /// isModuleExportNameOfSpecifier reports whether node names a module export, which may be
    /// written as a string literal: `a` in `import { a as b }` and `export { b as a }`, and both
    /// names in `export { a as b } from "m"`.
    /// </summary>
    internal static bool isModuleExportNameOfSpecifier(Node node)
    {
        var parent = node.Parent;
        if (IsImportSpecifier(parent))
        {
            return parent.PropertyName() == node;
        }
        if (IsExportSpecifier(parent))
        {
            return parent.Name() == node || parent.Parent.Parent.AsExportDeclaration().ModuleSpecifier != null;
        }
        return IsNamespaceExport(parent);
    }

    internal static string quoteNonIdentifierName(string name, QuotePreference quotePreference) =>
        ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard) ? name : LsUtilities.QuoteString(name, quotePreference.GetQuoteChar());

    /// <summary>
    /// stringLiteralRenameText returns the edit text that gives a string literal the
    /// already escaped contents. The rename range of an empty literal includes its
    /// quotes, so the text includes them too.
    /// </summary>
    internal static string stringLiteralRenameText(Node node, string contents)
    {
        if (node.End() - ScannerUtil.GetTokenPosOfNode(node, GetSourceFileOfNode(node), false /*includeJSDoc*/) <= 2)
        {
            char quoteChar = (char)LsUtilities.QuoteCharOfLiteral(node);
            return quoteChar + contents + quoteChar;
        }
        return contents;
    }

    internal static RenameInfo getRenameInfoError(Context ctx, Message message) => new()
    {
        CanRename = false,
        LocalizedErrorMessage = message.Localize(LocaleUtil.FromContext(ctx)),
    };

    internal static RenameInfo getRenameInfoSuccess(Node node, SourceFile sourceFile, string displayName, Converters converters)
    {
        int start = GetStartOfNode(node, sourceFile, false /*includeJSDoc*/);
        int end = node.End();
        if (IsStringLiteralLike(node))
        {
            // Exclude the quotes
            start++;
            end--;
        }
        var (triggerSpan, fidelity) = converters.ToLSPRange(sourceFile, new TextRange(start, end));
        return fidelity.IsExact() ? new RenameInfo { CanRename = true, DisplayName = displayName, TriggerSpan = triggerSpan } : default;
    }
}
