// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/export.go, export_stringer_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.LanguageServices.AutoImport;

internal enum moduleIDKind : byte
{
    Invalid = 0,
    File,
    Ambient,
}

/// <summary>
/// ModuleID uniquely identifies either a file module or an ambient module.
/// For file modules, value is a tspath.PathKey; for ambient modules, a tspath.ModuleSpecifier.
/// </summary>
public readonly record struct ModuleID
{
    private readonly string value;
    private readonly moduleIDKind kind;

    internal ModuleID(string value, moduleIDKind kind)
    {
        this.value = value;
        this.kind = kind;
    }

    public string AsString() => value ?? "";

    public bool IsAmbient() => kind == moduleIDKind.Ambient;

    public (PathKey path, bool ok) AsPathKey() => kind == moduleIDKind.File ? (TsPathUtil.PathKeyFromCanonical(value), true) : default;

    /// <summary>IsFile reports whether m identifies the file module at path.</summary>
    public bool IsFile(PathKey path) => kind == moduleIDKind.File && value == path.AsString();

    public (ModuleSpecifier specifier, bool ok) AsModuleSpecifier() => kind == moduleIDKind.Ambient ? (TsPathUtil.ToModuleSpecifier(value), true) : default;

    /// <summary>
    /// PERF: a list of completions looks up thousands of modules. Paths are long and begin alike, so this takes only the end. Without
    /// protection against names that are chosen to collide, which .NET's hash of a string has.
    /// </summary>
    public override int GetHashCode()
    {
        ReadOnlySpan<char> text = value;
        var hash = (ulong)text.Length;
        foreach (ulong part in MemoryMarshal.Cast<char, ulong>(text.Length > 32 ? text[^32..] : text))
        {
            hash = (BitOperations.RotateLeft(hash, 5) ^ part) * 0x9E3779B97F4A7C15;
        }
        // What is left of a text that is no multiple of 4 long. Often its only part.
        for (int i = text.Length & ~3; text.Length < 32 && i < text.Length; i++) hash = (hash ^ text[i]) * 0x9E3779B97F4A7C15;
        return (int)(hash >> 32);
    }
}

public readonly record struct ExportID(ModuleID ModuleID, string ExportName)
{
    public override int GetHashCode() => ModuleID.GetHashCode() * 31 + (int)SymbolTable.hash(ExportName ?? "");
}

public enum ExportSyntax : byte
{
    None = 0,
    /// <summary>export const x = {}</summary>
    Modifier,
    /// <summary>export { x }</summary>
    Named,
    /// <summary>export default function f() {}</summary>
    DefaultModifier,
    /// <summary>export default f</summary>
    DefaultDeclaration,
    /// <summary>export = x</summary>
    Equals,
    /// <summary>export as namespace x</summary>
    UMD,
    /// <summary>export * from "module"</summary>
    Star,
    /// <summary>module.exports = {}</summary>
    CommonJSModuleExports,
    /// <summary>exports.x = {}</summary>
    CommonJSExportsProperty,
}

public sealed class Export : Named
{
    public ModuleID ModuleID;
    public string ExportName = "";
    public RootedFilePath ModuleFileName;
    public ModuleSpecifier UnresolvedModuleSpecifier;
    public SymbolFlags Flags;
    public ExportSyntax Syntax;
    internal string localName = "";

    /// <summary>
    /// through is the name of the module symbol's export that this export was found on,
    /// either 'export=', InternalSymbolNameExportStar, or empty string.
    /// </summary>
    internal string through = "";

    // Checker-set fields

    public ExportID Target;
    public ScriptElementKindModifier ScriptElementKindModifiers;
    public ScriptElementKind ScriptElementKind;
    public bool IsTypeOnly;

    /// <summary>The file where the export was found.</summary>
    public PathKey Path;

    public string PackageName = "";

    public ExportID ExportID => new(ModuleID, ExportName);

    public string Name()
    {
        if (localName != "")
        {
            return localName;
        }
        if (ExportName == InternalSymbolNameExportEquals)
        {
            return Target.ExportName ?? "";
        }
        return ExportName;
    }

    public bool IsRenameable() => ExportName is InternalSymbolNameExportEquals or InternalSymbolNameDefault;

    public string AmbientModuleName() => ModuleID.IsAmbient() ? ModuleID.AsString() : "";

    public bool IsUnresolvedAlias() => Flags == SymbolFlags.Alias;
}

public static partial class AutoImportUtil
{
    internal static ModuleID fileModuleID(PathKey path) => new(path.AsString(), moduleIDKind.File);

    internal static ModuleID ambientModuleID(string specifier) => new(specifier, moduleIDKind.Ambient);

    public static Export SymbolToExport(Symbol symbol, Checker ch)
    {
        if (symbol.Parent() != null && CheckerUtil.IsExternalModuleSymbol(symbol.Parent()))
        {
            var (id, fileName, ok) = tryGetModuleIDAndFileNameOfModuleSymbol(symbol.Parent());
            return ok ? extractFirstExport(symbol, ch, id, fileName, GetSourceFileOfModule(symbol.Parent())) : null;
        }

        if (symbol.Declarations() is not [var declaration, ..])
        {
            return null;
        }

        var file = GetSourceFileOfNode(declaration);
        if (file.Symbol == null)
        {
            return null;
        }

        var moduleSymbol = ch.GetMergedSymbol(file.Symbol);
        var moduleID = fileModuleID(file.PathKey());
        var moduleFileName = file.FileName();
        var target = ch.GetMergedSymbol(ch.SkipAlias(symbol));

        return tryGetModuleExport(InternalSymbolNameDefault, target, moduleSymbol, ch, moduleID, moduleFileName, file) ??
            tryGetModuleExport(InternalSymbolNameExportEquals, target, moduleSymbol, ch, moduleID, moduleFileName, file) ??
            tryGetModuleExport(symbol.Name(), target, moduleSymbol, ch, moduleID, moduleFileName, file);
    }

    private static Export tryGetModuleExport(string exportName, Symbol target, Symbol moduleSymbol, Checker ch, ModuleID moduleID, RootedFilePath moduleFileName, SourceFile file)
    {
        var exported = ch.TryGetMemberInModuleExportsAndProperties(exportName, moduleSymbol);
        if (exported != null && ch.GetMergedSymbol(ch.SkipAlias(exported)) == target)
        {
            return extractFirstExport(exported, ch, moduleID, moduleFileName, file);
        }
        return null;
    }

    private static Export extractFirstExport(Symbol symbol, Checker ch, ModuleID moduleID, RootedFilePath moduleFileName, SourceFile file)
    {
        List<Export> exports = [];
        var extractor = new symbolExtractor("", ch, CaseSensitivity.CaseInsensitive, null);
        extractor.extractFromSymbol(symbol.Name(), symbol, moduleID, moduleFileName, file, exports);
        return exports.Count > 0 ? exports[0] : null;
    }
}
