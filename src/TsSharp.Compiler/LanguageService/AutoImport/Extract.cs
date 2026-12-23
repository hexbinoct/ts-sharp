// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/extract.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Module;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.LanguageServices.AutoImport;

/// <summary>Knows whether the checker was used: until then, an export is described without it.</summary>
internal struct checkerLease(Checker checker)
{
    private bool used;

    public Checker GetChecker()
    {
        used = true;
        return checker;
    }

    public readonly Checker TryChecker() => used ? checker : null;
}

/// <summary>For one thread. Go's counters are atomic.</summary>
internal class symbolExtractor(string packageName, Checker checker, CaseSensitivity caseSensitivity, Func<RootedFilePath, RootedFilePath> realpath)
{
    private readonly NameResolver localNameResolver = new() { CompilerOptions = CompilerOptions.EmptyCompilerOptions };
    protected readonly CaseSensitivity caseSensitivity = caseSensitivity;

    // Statistics
    public int exports;
    public int usedChecker;

    /// <summary>
    /// getModuleID returns the ModuleID for a file, using realpath if available.
    /// This ensures that symlinked packages use their realpath as ModuleID,
    /// deduplicating exports from files that appear via multiple symlink paths.
    /// </summary>
    protected ModuleID getModuleID(SourceFile file) =>
        AutoImportUtil.fileModuleID(realpath != null ? caseSensitivity.PathKey(realpath(file.FileName()).AsPath()) : file.PathKey());

    /// <summary>
    /// getModuleIDForSymbol returns the ModuleID for a module symbol, using realpath
    /// normalization when available for source files.
    /// </summary>
    private (ModuleID, bool ok) getModuleIDForSymbol(Symbol symbol)
    {
        var (moduleID, fileName, ok) = AutoImportUtil.tryGetModuleIDAndFileNameOfModuleSymbol(symbol);
        if (!ok)
        {
            return default;
        }
        // If fileName is set, this is a source file that may need realpath normalization
        if (!fileName.IsEmpty && realpath != null && GetNonAugmentationDeclaration(symbol) is { Kind: Kind.SourceFile } decl)
        {
            return (getModuleID(decl.AsSourceFile()), true);
        }
        return (moduleID, true);
    }

    internal void extractFromSymbol(string name, Symbol symbol, ModuleID moduleID, RootedFilePath moduleFileName, SourceFile file, List<Export> exports)
    {
        if (shouldIgnoreSymbol(symbol))
        {
            return;
        }

        var checkerLease = new checkerLease(checker);
        if (name == InternalSymbolNameExportStar)
        {
            // allExports includes named exports from the file that will be processed separately;
            // we want to add only the ones that come from the star
            var named = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
            foreach (var (exportName, namedExport) in symbol.Parent().Exports().All())
            {
                if (exportName != InternalSymbolNameExportStar)
                {
                    named.Add(namedExport);
                }
            }

            foreach (var reexportedSymbol in checker.GetExportsOfModule(symbol.Parent()) ?? [])
            {
                // PERF: Go looks up each named export in the list and deletes it. A symbol is in the list once.
                if (named.Remove(reexportedSymbol))
                {
                    continue;
                }
                var (export, _) = createExport(reexportedSymbol, moduleID, moduleFileName, ExportSyntax.Star, file, ref checkerLease);
                if (export != null)
                {
                    var parent = checkerLease.GetChecker().GetMergedSymbol(reexportedSymbol.Parent());
                    if (parent != null && parent.IsExternalModule() && getModuleIDForSymbol(parent) is (var targetModuleID, true))
                    {
                        export.Target = new ExportID(targetModuleID, reexportedSymbol.Name());
                    }
                    export.through = InternalSymbolNameExportStar;
                    exports.Add(export);
                }
            }
            return;
        }

        var syntax = getSyntax(symbol);
        var (first, target) = createExport(symbol, moduleID, moduleFileName, syntax, file, ref checkerLease);
        if (first == null)
        {
            return;
        }

        exports.Add(first);

        if (target != null)
        {
            if (syntax == ExportSyntax.Equals && (target.Flags() & SymbolFlags.Namespace) != 0)
            {
                foreach (var (innerName, namedExport) in target.Exports().All())
                {
                    if (innerName != InternalSymbolNameExportStar)
                    {
                        add(namedExport, ref checkerLease);
                    }
                }
            }
        }
        else if (syntax == ExportSyntax.CommonJSModuleExports)
        {
            var expression = symbol.Declarations()[0].AsBinaryExpression().Right;
            if (expression.Kind == Kind.ObjectLiteralExpression)
            {
                // what is actually desirable here? I think it would be reasonable to only treat these as exports
                // if *every* property is a shorthand property or identifier: identifier
                // At least, it would be sketchy if there were any methods, computed properties...
                foreach (var prop in expression.AsObjectLiteralExpression().Properties.Nodes)
                {
                    if (IsShorthandPropertyAssignment(prop) || IsPropertyAssignment(prop) && prop.Name().Kind == Kind.Identifier)
                    {
                        add(expression.Symbol().Members().Get(prop.Name().Text()), ref checkerLease);
                    }
                }
            }
        }

        void add(Symbol symbol, ref checkerLease checkerLease)
        {
            var (export, _) = createExport(symbol, moduleID, moduleFileName, syntax, file, ref checkerLease);
            if (export != null)
            {
                export.through = name;
                exports.Add(export);
            }
        }
    }

    /// <summary>createExport creates an Export for the given symbol, returning the Export and the target symbol if the export is an alias.</summary>
    private (Export export, Symbol target) createExport(Symbol symbol, ModuleID moduleID, RootedFilePath moduleFileName, ExportSyntax syntax, SourceFile file, ref checkerLease checkerLease)
    {
        if (shouldIgnoreSymbol(symbol))
        {
            return default;
        }

        var export = new Export
        {
            ExportName = symbol.Name(),
            ModuleID = moduleID,
            ModuleFileName = moduleFileName,
            Syntax = syntax,
            Flags = symbol.CombinedLocalAndExportSymbolFlags(),
            Path = file.PathKey(),
            PackageName = packageName,
        };

        if (syntax == ExportSyntax.UMD)
        {
            export.ExportName = InternalSymbolNameExportEquals;
            export.localName = symbol.Name();
        }

        Symbol targetSymbol = null;
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            targetSymbol = tryResolveSymbol(symbol, syntax, ref checkerLease);
            if (targetSymbol != null)
            {
                Node decl = null;
                if (targetSymbol.Declarations() is [var targetDeclaration, ..])
                {
                    decl = targetDeclaration;
                }
                else if ((targetSymbol.CheckFlags() & CheckFlags.Mapped) != 0 &&
                    checkerLease.GetChecker().GetMappedTypeSymbolOfProperty(targetSymbol)?.Declarations() is [var mappedDeclaration, ..])
                {
                    decl = mappedDeclaration;
                }
                // !!! consider GetImmediateAliasedSymbol to go as far as we can
                decl ??= symbol.Declarations()[0] ?? throw new InvalidOperationException("no declaration for aliased symbol");

                var parent = targetSymbol.Parent();
                var ch = checkerLease.TryChecker();
                if (ch != null)
                {
                    export.Flags = ch.GetSymbolFlags(targetSymbol, false /*excludeTypeOnlyMeanings*/);
                    export.IsTypeOnly = ch.GetTypeOnlyAliasDeclaration(symbol) != null;
                    parent = ch.GetMergedSymbol(parent);
                }
                else
                {
                    export.Flags = targetSymbol.Flags();
                    export.IsTypeOnly = CoreUtil.Some<Node>(symbol.Declarations(), IsPartOfTypeOnlyImportOrExportDeclaration);
                }
                export.ScriptElementKind = LsUtilities.GetSymbolKind(ch, targetSymbol, decl);
                export.ScriptElementKindModifiers = LsUtilities.GetSymbolModifiers(ch, targetSymbol);
                var targetModuleID = AutoImportUtil.fileModuleID(GetSourceFileOfNode(decl).PathKey());
                if (parent != null && parent.IsExternalModule() && getModuleIDForSymbol(parent) is (var id, true))
                {
                    targetModuleID = id;
                }
                export.Target = new ExportID(targetModuleID, targetSymbol.Name());
            }
        }
        else
        {
            export.ScriptElementKind = LsUtilities.GetSymbolKind(checkerLease.TryChecker(), symbol, symbol.Declarations()[0]);
            export.ScriptElementKindModifiers = LsUtilities.GetSymbolModifiers(checkerLease.TryChecker(), symbol);
        }

        if (symbol.Name() is InternalSymbolNameDefault or InternalSymbolNameExportEquals)
        {
            export.localName = getDefaultLikeExportName(symbol);
            if (isUnusableName(export.localName))
            {
                export.localName = export.Target.ExportName ?? "";
            }
            if (isUnusableName(export.localName) && targetSymbol != null)
            {
                export.localName = getDefaultLikeExportName(targetSymbol);
            }
            if (isUnusableName(export.localName))
            {
                // Last resort: derive identifier from the file name. Use FileName() (original
                // casing) rather than ModuleID/Path() which is lowercased on case-insensitive
                // file systems, losing PascalCase.
                export.localName = LsUtilities.ModuleSpecifierToValidIdentifier(fileNameForDefaultExportName(targetSymbol, moduleFileName, moduleID), false);
            }
        }

        if (isUnusableName(export.Name()))
        {
            return default;
        }

        exports++;
        if (checkerLease.TryChecker() != null)
        {
            usedChecker++;
        }

        return (export, targetSymbol);
    }

    private static string getDefaultLikeExportName(Symbol symbol) =>
        AutoImportUtil.getDefaultLikeExportNameFromDeclaration(BinderUtil.GetLocalSymbolForExportDefault(symbol) ?? symbol);

    private Symbol tryResolveSymbol(Symbol symbol, ExportSyntax syntax, ref checkerLease checkerLease)
    {
        if (!IsNonLocalAlias(symbol, SymbolFlags.None))
        {
            return symbol;
        }

        Node loc = null;
        switch (syntax)
        {
            case ExportSyntax.Named:
            {
                var decl = GetDeclarationOfKind(symbol, Kind.ExportSpecifier);
                if (decl.Parent.Parent.AsExportDeclaration().ModuleSpecifier == null && (decl.Name() ?? decl.PropertyName()) is { Kind: Kind.Identifier } n)
                {
                    loc = n;
                }
                break;
            }
            // !!! check if module.exports = foo is marked as an alias
            case ExportSyntax.Equals when symbol.Name() == InternalSymbolNameExportEquals:
            case ExportSyntax.DefaultDeclaration:
            {
                var decl = GetDeclarationOfKind(symbol, Kind.ExportAssignment);
                if (decl.Expression().Kind == Kind.Identifier)
                {
                    loc = decl.Expression();
                }
                break;
            }
        }

        if (loc != null)
        {
            var local = localNameResolver.Resolve(loc, loc.Text(), SymbolFlags.All, null, false, false);
            if (local != null && !IsNonLocalAlias(local, SymbolFlags.None))
            {
                return local;
            }
        }

        var ch = checkerLease.GetChecker();
        var resolved = ch.GetAliasedSymbol(symbol);
        return ch.IsUnknownSymbol(resolved) ? null : resolved;
    }

    private static bool shouldIgnoreSymbol(Symbol symbol) => (symbol.Flags() & SymbolFlags.Prototype) != 0;

    private static ExportSyntax getSyntax(Symbol symbol)
    {
        foreach (var decl in symbol.Declarations() ?? [])
        {
            switch (decl.Kind)
            {
                case Kind.ExportSpecifier:
                    return ExportSyntax.Named;
                case Kind.ExportAssignment:
                    return decl.AsExportAssignment().IsExportEquals ? ExportSyntax.Equals : ExportSyntax.DefaultDeclaration;
                case Kind.NamespaceExportDeclaration:
                    return ExportSyntax.UMD;
                case Kind.BinaryExpression:
                    switch (GetAssignmentDeclarationKind(decl))
                    {
                        case JSDeclarationKind.ModuleExports:
                            return ExportSyntax.CommonJSModuleExports;
                        case JSDeclarationKind.ExportsProperty:
                            return ExportSyntax.CommonJSExportsProperty;
                    }
                    break;
                default:
                    return (GetCombinedModifierFlags(decl) & ModifierFlags.Default) != 0 ? ExportSyntax.DefaultModifier : ExportSyntax.Modifier;
            }
        }
        return ExportSyntax.None;
    }

    private static bool isUnusableName(string name) =>
        name is "" or "_default" or InternalSymbolNameExportStar or InternalSymbolNameDefault or InternalSymbolNameExportEquals;

    /// <summary>
    /// fileNameForDefaultExportName returns the best file name to use when deriving
    /// a fallback identifier for a default-like export. It prefers the target symbol's
    /// source file (closest to the export origin), falls back to the module's original
    /// file name, and uses the lowercased moduleID only for ambient modules where no
    /// original file name is available.
    /// </summary>
    private static string fileNameForDefaultExportName(Symbol targetSymbol, RootedFilePath moduleFileName, ModuleID moduleID)
    {
        if (targetSymbol?.Declarations() is [var declaration, ..])
        {
            var fileName = GetSourceFileOfNode(declaration).FileName();
            if (!fileName.IsEmpty)
            {
                return fileName.AsString();
            }
        }
        return moduleFileName.IsEmpty ? moduleID.AsString() : moduleFileName.AsString();
    }
}

internal sealed class exportExtractor(string packageName, Checker checker, CaseSensitivity caseSensitivity, IResolver moduleResolver, Func<RootedFilePath, RootedFilePath> realpath)
    : symbolExtractor(packageName, checker, caseSensitivity, realpath)
{
    public List<Export> extractFromFile(SourceFile file)
    {
        if (file.Symbol != null)
        {
            return extractFromModule(file);
        }
        List<Export> exports = [];
        if (file.AmbientModuleNames is { Count: > 0 })
        {
            foreach (var statement in file.Statements.Nodes)
            {
                if (IsModuleWithStringLiteralName(statement) && isNonPatternAmbientModuleDeclaration(file, statement.AsModuleDeclaration()))
                {
                    extractFromModuleDeclaration(statement.AsModuleDeclaration(), file, AutoImportUtil.ambientModuleID(statement.Name().Text()), default, exports);
                }
            }
        }
        return exports;
    }

    private static bool isNonPatternAmbientModuleDeclaration(SourceFile file, ModuleDeclaration decl)
    {
        foreach (var module in file.PatternAmbientModules ?? [])
        {
            if (module.Symbol == decl.Symbol)
            {
                return false;
            }
        }
        return true;
    }

    private List<Export> extractFromModule(SourceFile file)
    {
        var moduleID = getModuleID(file);
        var exports = new List<Export>(file.Symbol.Exports().Len());
        foreach (var (name, symbol) in file.Symbol.Exports().All())
        {
            extractFromSymbol(name, symbol, moduleID, file.FileName(), file, exports);
        }
        foreach (var augmentationName in file.ModuleAugmentations ?? [])
        {
            if (IsGlobalScopeAugmentation(augmentationName.Parent))
            {
                continue;
            }
            var decl = augmentationName.Parent.AsModuleDeclaration();
            string name = decl.Name().AsStringLiteral().Text;
            var augmentedModuleID = AutoImportUtil.ambientModuleID(name);
            RootedFilePath moduleFileName = default;
            ModuleSpecifier unresolvedModuleSpecifier = default;
            if (TsPathUtil.IsExternalModuleNameRelative(name))
            {
                var (resolved, _, _) = moduleResolver.ResolveModuleName(name, file.FileName(), ModuleKind.CommonJS, null);
                if (resolved.IsResolved())
                {
                    moduleFileName = resolved.ResolvedFileName;
                }
                else
                {
                    moduleFileName = file.FileName().Directory().ResolveFile(name);
                    unresolvedModuleSpecifier = TsPathUtil.ToModuleSpecifier(name);
                }
                augmentedModuleID = AutoImportUtil.fileModuleID(caseSensitivity.PathKey(moduleFileName.AsPath()));
            }
            int exportStart = exports.Count;
            extractFromModuleDeclaration(decl, file, augmentedModuleID, moduleFileName, exports);
            for (int i = exportStart; i < exports.Count; i++)
            {
                exports[i].UnresolvedModuleSpecifier = unresolvedModuleSpecifier;
            }
        }
        return exports;
    }

    private void extractFromModuleDeclaration(ModuleDeclaration decl, SourceFile file, ModuleID moduleID, RootedFilePath moduleFileName, List<Export> exports)
    {
        foreach (var (name, symbol) in decl.Symbol.Exports().All())
        {
            extractFromSymbol(name, symbol, moduleID, moduleFileName, file, exports);
        }
    }
}
