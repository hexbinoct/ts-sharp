// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/snapshot.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using CompilerProgram = TsSharp.Compiling.Program;

namespace TsSharp.Execute.Incremental;

/// <summary>Go: <c>incremental.FileInfo</c>.</summary>
public sealed class FileInfo
{
    internal string version = "";
    internal string signature = "";
    internal bool affectsGlobalScope;
    internal ModuleKind impliedNodeFormat; // Go: core.ResolutionMode

    public string Version() => version;
    public string Signature() => signature;
    public bool AffectsGlobalScope() => affectsGlobalScope;
    public ModuleKind ImpliedNodeFormat() => impliedNodeFormat;
}

/// <summary>Go: <c>incremental.FileEmitKind</c>.</summary>
[Flags]
public enum FileEmitKind : uint
{
    None = 0,
    Js = 1 << 0, // emit js file
    JsMap = 1 << 1, // emit js.map file
    JsInlineMap = 1 << 2, // emit inline source map in js file
    DtsErrors = 1 << 3, // emit dts errors
    DtsEmit = 1 << 4, // emit d.ts file
    DtsMap = 1 << 5, // emit d.ts.map file

    Dts = DtsErrors | DtsEmit,
    AllJs = Js | JsMap | JsInlineMap,
    AllDtsEmit = DtsEmit | DtsMap,
    AllDts = Dts | DtsMap,
    All = AllJs | AllDts,
}

/// <summary>
/// Go: <c>incremental.emitSignature</c>. Signature (Hash of d.ts emitted), is string if it was emitted using same d.ts.map
/// option as what compilerOptions indicate, otherwise tuple of string
/// </summary>
internal sealed class emitSignature
{
    internal string signature = "";
    internal string[] signatureWithDifferentOptions;

    /// <summary>
    /// Covert to Emit signature based on oldOptions and EmitSignature format
    /// If d.ts map options differ then swap the format, otherwise use as is
    /// </summary>
    internal emitSignature getNewEmitSignature(CompilerOptions oldOptions, CompilerOptions newOptions)
    {
        if (oldOptions.DeclarationMap.IsTrue() == newOptions.DeclarationMap.IsTrue())
        {
            return this;
        }
        if (signatureWithDifferentOptions == null)
        {
            return new emitSignature { signatureWithDifferentOptions = [signature] };
        }
        return new emitSignature { signature = signatureWithDifferentOptions[0] };
    }
}

/// <summary>Go: <c>incremental.buildInfoDiagnosticWithFileName</c>.</summary>
internal sealed class buildInfoDiagnosticWithFileName
{
    // filename if it is for a File thats other than its stored for
    internal PathKey file;
    internal bool noFile;
    internal int pos;
    internal int end;
    internal int code;
    internal Category category;
    internal string source = "";
    internal string messageText = "";
    internal string messageKey = "";
    internal string[] messageArgs;
    internal List<buildInfoDiagnosticWithFileName> messageChain;
    internal List<buildInfoDiagnosticWithFileName> relatedInformation;
    internal bool reportsUnnecessary;
    internal bool reportsDeprecated;
    internal bool skippedOnNoEmit;
    internal RepopulateDiagnosticInfo repopulateInfo;

    internal Diagnostic toDiagnostic(CompilerProgram p, SourceFile file)
    {
        SourceFile fileForDiagnostic = null;
        if (!this.file.IsEmpty)
        {
            fileForDiagnostic = p.GetSourceFileByPath(this.file);
        }
        else if (!noFile)
        {
            fileForDiagnostic = file;
        }

        if (repopulateInfo != null)
        {
            return IncrementalUtil.repopulateDiagnosticChain(this, p, fileForDiagnostic);
        }

        List<Diagnostic> messageChain = null;
        foreach (var msg in this.messageChain ?? [])
        {
            (messageChain ??= []).Add(msg.toDiagnostic(p, fileForDiagnostic));
        }
        List<Diagnostic> relatedInformation = null;
        foreach (var info in this.relatedInformation ?? [])
        {
            (relatedInformation ??= []).Add(info.toDiagnostic(p, fileForDiagnostic));
        }
        var diagnostic = AstUtil.NewDiagnosticFromSerialized(
            fileForDiagnostic,
            IncrementalUtil.utf16Range(fileForDiagnostic, pos, end),
            code,
            category,
            messageKey,
            messageArgs,
            messageChain,
            relatedInformation,
            reportsUnnecessary,
            reportsDeprecated,
            skippedOnNoEmit);
        if (source != "" || messageText != "")
        {
            diagnostic.SetExternalData(source, messageText);
        }
        return diagnostic;
    }

    internal Diagnostic toDiagnosticWithoutRepopulate(CompilerProgram p, SourceFile file)
    {
        List<Diagnostic> messageChain = null;
        foreach (var msg in this.messageChain ?? [])
        {
            (messageChain ??= []).Add(msg.toDiagnostic(p, file));
        }
        List<Diagnostic> relatedInformation = null;
        foreach (var info in this.relatedInformation ?? [])
        {
            (relatedInformation ??= []).Add(info.toDiagnostic(p, file));
        }
        return AstUtil.NewDiagnosticFromSerialized(
            file,
            IncrementalUtil.utf16Range(file, pos, end),
            code,
            category,
            messageKey,
            messageArgs,
            messageChain,
            relatedInformation,
            reportsUnnecessary,
            reportsDeprecated,
            skippedOnNoEmit);
    }
}

/// <summary>Go: <c>incremental.DiagnosticsOrBuildInfoDiagnosticsWithFileName</c>.</summary>
public sealed class DiagnosticsOrBuildInfoDiagnosticsWithFileName
{
    internal Diagnostic[] diagnostics;
    internal List<buildInfoDiagnosticWithFileName> buildInfoDiagnostics;

    internal Diagnostic[] getDiagnostics(CompilerProgram p, SourceFile file)
    {
        if (diagnostics != null)
        {
            return diagnostics;
        }
        // Convert and cache the diagnostics
        diagnostics = CoreUtil.Map(buildInfoDiagnostics, diag => diag.toDiagnostic(p, file));
        return diagnostics;
    }
}

public static partial class IncrementalUtil
{
    public static string ComputeHash(ReadOnlySpan<char> text, bool hashWithText)
    {
        var hashBytes = Xxh3.HashString128(text);
        // Go: hex.EncodeToString(xxh3.Uint128.Bytes()) — big-endian hi then lo.
        string hash = string.Create(CultureInfo.InvariantCulture, $"{hashBytes.Hi:x16}{hashBytes.Lo:x16}");
        return hashWithText ? $"{hash}-{text}" : hash;
    }

    public static FileEmitKind GetFileEmitKind(CompilerOptions options)
    {
        var result = FileEmitKind.Js;
        if (options.SourceMap.IsTrue())
        {
            result |= FileEmitKind.JsMap;
        }
        if (options.InlineSourceMap.IsTrue())
        {
            result |= FileEmitKind.JsInlineMap;
        }
        if (options.GetEmitDeclarations())
        {
            result |= FileEmitKind.Dts;
        }
        if (options.DeclarationMap.IsTrue())
        {
            result |= FileEmitKind.DtsMap;
        }
        if (options.EmitDeclarationOnly.IsTrue())
        {
            result &= FileEmitKind.AllDts;
        }
        return result;
    }

    internal static FileEmitKind getPendingEmitKindWithOptions(CompilerOptions options, CompilerOptions oldOptions)
    {
        var oldEmitKind = GetFileEmitKind(oldOptions);
        var newEmitKind = GetFileEmitKind(options);
        return getPendingEmitKind(newEmitKind, oldEmitKind);
    }

    internal static FileEmitKind getPendingEmitKind(FileEmitKind emitKind, FileEmitKind oldEmitKind)
    {
        if (oldEmitKind == emitKind)
        {
            return FileEmitKind.None;
        }
        if (oldEmitKind == 0 || emitKind == 0)
        {
            return emitKind;
        }
        var diff = oldEmitKind ^ emitKind;
        var result = FileEmitKind.None;
        // If there is diff in Js emit, pending emit is js emit flags
        if ((diff & FileEmitKind.AllJs) != 0)
        {
            result |= emitKind & FileEmitKind.AllJs;
        }
        // If dts errors pending, add dts errors flag
        if ((diff & FileEmitKind.DtsErrors) != 0)
        {
            result |= emitKind & FileEmitKind.AllDts;
        }
        // If there is diff in Dts emit, pending emit is dts emit flags
        if ((diff & FileEmitKind.AllDtsEmit) != 0)
        {
            result |= emitKind & FileEmitKind.AllDtsEmit;
        }
        return result;
    }

    /// <summary>
    /// repopulateDiagnosticChain recomputes a diagnostic chain entry that depends on
    /// program state which may have changed between incremental builds.
    /// </summary>
    internal static Diagnostic repopulateDiagnosticChain(buildInfoDiagnosticWithFileName b, CompilerProgram p, SourceFile file)
    {
        var info = b.repopulateInfo;
        switch (info.Kind)
        {
            case RepopulateDiagnosticKind.RepopulateModeMismatch:
                return repopulateModeMismatchChain(b, p, file);
            case RepopulateDiagnosticKind.RepopulateModuleNotFound:
                return repopulateModuleNotFoundChain(b, p, file, info);
            default:
                // Fall back to using the stored (possibly stale) data
                return b.toDiagnosticWithoutRepopulate(p, file);
        }
    }

    internal static Diagnostic repopulateModeMismatchChain(buildInfoDiagnosticWithFileName b, CompilerProgram p, SourceFile file)
    {
        if (file == null)
        {
            return b.toDiagnosticWithoutRepopulate(p, file);
        }

        var details = CheckerUtil.CreateModeMismatchDetails(p, file);

        List<Diagnostic> nextChain = null;
        foreach (var msg in b.messageChain ?? [])
        {
            (nextChain ??= []).Add(msg.toDiagnostic(p, file));
        }

        return AstUtil.NewDiagnosticFromSerialized(
            file,
            utf16Range(file, b.pos, b.end),
            details.Message.Code(),
            details.Message.Category(),
            details.Message.Key(),
            DiagnosticsUtil.StringifyArgs(details.Args),
            nextChain,
            null,
            false,
            false,
            false);
    }

    internal static Diagnostic repopulateModuleNotFoundChain(buildInfoDiagnosticWithFileName b, CompilerProgram p, SourceFile file, RepopulateDiagnosticInfo info)
    {
        if (file == null)
        {
            return b.toDiagnosticWithoutRepopulate(p, file);
        }

        string packageName = info.PackageName;
        if (string.IsNullOrEmpty(packageName))
        {
            packageName = info.ModuleReference;
        }

        var details = CheckerUtil.CreateModuleNotFoundChain(p, file, info.ModuleReference, info.Mode, packageName);

        List<Diagnostic> nextChain = null;
        foreach (var msg in b.messageChain ?? [])
        {
            (nextChain ??= []).Add(msg.toDiagnostic(p, file));
        }

        return AstUtil.NewDiagnosticFromSerialized(
            file,
            utf16Range(file, b.pos, b.end),
            details.Message.Code(),
            details.Message.Category(),
            details.Message.Key(),
            DiagnosticsUtil.StringifyArgs(details.Args),
            nextChain,
            null,
            false,
            false,
            false);
    }

    internal static ReadOnlySpan<char> getTextHandlingSourceMapForSignature(string text, WriteFileData data)
    {
        if (data.SourceMapUrlPos != -1)
        {
            return text.AsSpan(0, data.SourceMapUrlPos);
        }
        return text;
    }

    /// <summary>
    /// UTF16: Go's diagnostic positions are UTF-8 byte offsets, and .tsbuildinfo stores them as they are, so
    /// <see cref="buildInfoDiagnosticWithFileName"/> keeps UTF-8 offsets; live diagnostics (UTF-16) are converted with
    /// their file's position map on the way in and out.
    /// </summary>
    internal static int utf8Pos(SourceFile file, int pos) =>
        file == null || pos < 0 ? pos : file.GetPositionMap().UTF16ToUTF8(pos);

    /// <summary>The reverse of <see cref="utf8Pos"/>: a stored (UTF-8) range as a UTF-16 range of <paramref name="file"/>.</summary>
    internal static TextRange utf16Range(SourceFile file, int pos, int end)
    {
        if (file == null)
        {
            return CoreUtil.NewTextRange(pos, end);
        }
        var map = file.GetPositionMap();
        return CoreUtil.NewTextRange(pos < 0 ? pos : map.UTF8ToUTF16(pos), end < 0 ? end : map.UTF8ToUTF16(end));
    }

    internal static void diagnosticToStringBuilder(Diagnostic diagnostic, SourceFile file, StringBuilder builder)
    {
        if (diagnostic == null)
        {
            return;
        }
        builder.Append('\n');
        if (diagnostic.File() != file)
        {
            var diagnosticFileName = diagnostic.File().FileName();
            var (relativePath, ok) = CaseSensitivity.CaseInsensitive.RelativePathFromFile(file.FileName(), diagnosticFileName);
            if (ok)
            {
                builder.Append(relativePath.AsModuleSpecifier().AsString());
            }
            else
            {
                builder.Append(diagnosticFileName.AsString());
            }
        }
        if (diagnostic.File() != null)
        {
            // Go's positions are UTF-8 byte offsets; the text feeds the file's signature hash.
            int pos = utf8Pos(diagnostic.File(), diagnostic.Pos());
            int len = utf8Pos(diagnostic.File(), diagnostic.End()) - pos;
            builder.Append('(').Append(pos.ToString(CultureInfo.InvariantCulture)).Append(',').Append(len.ToString(CultureInfo.InvariantCulture)).Append("): ");
        }
        builder.Append(diagnostic.Category().Name());
        builder.Append(diagnostic.Code().ToString(CultureInfo.InvariantCulture)).Append(": ");
        builder.Append(diagnostic.MessageKey());
        builder.Append('\n');
        foreach (var arg in diagnostic.MessageArgs() ?? [])
        {
            builder.Append(arg);
            builder.Append('\n');
        }
        foreach (var chain in diagnostic.MessageChain() ?? [])
        {
            diagnosticToStringBuilder(chain, file, builder);
        }
        foreach (var info in diagnostic.RelatedInformation() ?? [])
        {
            diagnosticToStringBuilder(info, file, builder);
        }
    }
}

/// <summary>Go: <c>incremental.snapshot</c>.</summary>
internal sealed class Snapshot
{
    // These are the fields that get serialized

    // Information of the file eg. its version, signature etc
    internal SyncMap<PathKey, FileInfo> fileInfos = new();
    internal CompilerOptions options;
    //  Contains the map of ReferencedSet=Referenced files of the file if module emit is enabled
    internal referenceMap referencedMap = new();
    // Cache of semantic diagnostics for files with their Path being the key
    internal SyncMap<PathKey, DiagnosticsOrBuildInfoDiagnosticsWithFileName> semanticDiagnosticsPerFile = new();
    // Cache of dts emit diagnostics for files with their Path being the key
    internal SyncMap<PathKey, DiagnosticsOrBuildInfoDiagnosticsWithFileName> emitDiagnosticsPerFile = new();
    // The map has key by source file's path that has been changed
    internal SyncSet<PathKey> changedFilesSet = new();
    // Files pending to be emitted
    internal SyncMap<PathKey, FileEmitKind> affectedFilesPendingEmit = new();
    // Name of the file whose dts was the latest to change
    internal RootedFilePath latestChangedDtsFile;
    // Hash of d.ts emitted for the file, use to track when emit of d.ts changes
    internal SyncMap<PathKey, emitSignature> emitSignatures = new();
    // Recorded if program had errors that need to be reported even with --noCheck
    internal Tristate hasErrors;
    // Recorded if program had semantic errors only for non incremental build
    internal bool hasSemanticErrors;
    // If semantic diagnostic check is pending
    internal bool checkPending;
    // Looked up package.json files from
    internal List<RootedFilePath> packageJsons;
    internal List<RootedFilePath> missingPackageJsons;

    // Additional fields that are not serialized but needed to track state

    // Reconstructed from build-info fileNames when loading incremental state.
    internal PathKey[] fileOrder;

    // true if build info emit is pending
    private int _buildInfoEmitPending;
    internal Tristate hasErrorsFromOldState;
    internal bool hasSemanticErrorsFromOldState;
    private bool _allFilesExcludingDefaultLibraryFileDone;
    private readonly Lock _allFilesExcludingDefaultLibraryFileLock = new();
    internal List<RootedFilePath> packageJsonsFromOldState;
    internal List<RootedFilePath> missingPackageJsonsFromOldState;
    //  Cache of all files excluding default library file for the current program
    internal List<SourceFile> allFilesExcludingDefaultLibraryFile;
    internal bool hasChangedDtsFile;
    internal bool hasEmitDiagnostics;

    // Used with testing to add text of hash for better comparison
    internal bool hashWithText;

    /// <summary>Go: <c>buildInfoEmitPending.Load()</c>.</summary>
    internal bool buildInfoEmitPendingLoad() => Volatile.Read(ref _buildInfoEmitPending) != 0;

    /// <summary>Go: <c>buildInfoEmitPending.Store(v)</c>.</summary>
    internal void buildInfoEmitPendingStore(bool value) => Volatile.Write(ref _buildInfoEmitPending, value ? 1 : 0);

    internal void addFileToChangeSet(PathKey filePath)
    {
        changedFilesSet.Add(filePath);
        buildInfoEmitPendingStore(true);
    }

    internal void addFileToAffectedFilesPendingEmit(PathKey filePath, FileEmitKind emitKind)
    {
        lock (_affectedFilesPendingEmitLock)
        {
            var (existingKind, _) = affectedFilesPendingEmit.Load(filePath);
            affectedFilesPendingEmit.Store(filePath, existingKind | emitKind);
        }
        if ((emitKind & FileEmitKind.DtsErrors) != 0)
        {
            emitDiagnosticsPerFile.Delete(filePath);
        }
        buildInfoEmitPendingStore(true);
    }

    // PERF/DIVERGENCE: Go's load-then-store is racy when two goroutines add kinds for the same file; a lock keeps the
    // union (no observable difference for the single-writer paths tsgo actually has).
    private readonly Lock _affectedFilesPendingEmitLock = new();

    internal List<SourceFile> getAllFilesExcludingDefaultLibraryFile(CompilerProgram program, SourceFile firstSourceFile)
    {
        if (Volatile.Read(ref _allFilesExcludingDefaultLibraryFileDone))
        {
            return allFilesExcludingDefaultLibraryFile;
        }
        lock (_allFilesExcludingDefaultLibraryFileLock)
        {
            if (!_allFilesExcludingDefaultLibraryFileDone)
            {
                var files = program.GetSourceFiles();
                var result = new List<SourceFile>(files.Length);
                void addSourceFile(SourceFile file)
                {
                    if (!program.IsSourceFileDefaultLibrary(file.PathKey()))
                    {
                        result.Add(file);
                    }
                }
                if (firstSourceFile != null)
                {
                    addSourceFile(firstSourceFile);
                }
                foreach (var file in files)
                {
                    if (file != firstSourceFile)
                    {
                        addSourceFile(file);
                    }
                }
                allFilesExcludingDefaultLibraryFile = result;
                Volatile.Write(ref _allFilesExcludingDefaultLibraryFileDone, true);
            }
        }
        return allFilesExcludingDefaultLibraryFile;
    }

    internal string computeSignatureWithDiagnostics(SourceFile file, string text, WriteFileData data)
    {
        if (data.Diagnostics is null or [])
        {
            return computeHash(IncrementalUtil.getTextHandlingSourceMapForSignature(text, data)); // C#-only: the text as it is, not a copy
        }
        var builder = new StringBuilder();
        builder.Append(IncrementalUtil.getTextHandlingSourceMapForSignature(text, data));
        foreach (var diag in data.Diagnostics ?? [])
        {
            IncrementalUtil.diagnosticToStringBuilder(diag, file, builder);
        }
        return computeHash(builder.ToString());
    }

    internal string computeHash(ReadOnlySpan<char> text) => IncrementalUtil.ComputeHash(text, hashWithText);

    internal bool canUseIncrementalState()
    {
        if (!options.IsIncremental() && options.Build.IsTrue())
        {
            // If not incremental build (with tsc -b), we don't need to track state except diagnostics per file so we can use it
            return false;
        }
        return true;
    }
}
