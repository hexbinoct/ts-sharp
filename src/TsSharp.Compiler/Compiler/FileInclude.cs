// Ported from TypeScript v7.1.2: tsc/internal/compiler/fileInclude.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Module;
using TsSharp.Scanning;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.fileIncludeKind</c>.</summary>
internal enum fileIncludeKind : byte
{
    // References from file
    Import = 0,
    ReferenceFile = 1,
    TypeReferenceDirective = 2,
    LibReferenceDirective = 3,

    RootFile = 4,
    LibFile = 5,
    AutomaticTypeDirectiveFile = 6,
    ContentMapperSupplemental = 7,
}

/// <summary>Go: <c>compiler.FileIncludeReason</c>. Compared and hashed by reference, like the Go pointer.</summary>
public sealed class FileIncludeReason
{
    internal fileIncludeKind kind;
    internal bool isDefaultLib;
    internal int index;
    internal referencedFileData referencedFile;
    internal automaticTypeDirectiveFileData automaticTypeDirective;
    internal PathKey canonicalSourceFile;

    /// <summary>Go: <c>(*FileIncludeReason).asIndex</c>.</summary>
    internal int asIndex() => index;

    /// <summary>Go: <c>(*FileIncludeReason).asLibFileIndex</c>.</summary>
    internal (int index, bool ok) asLibFileIndex() => (index, !isDefaultLib);

    /// <summary>Go: <c>(*FileIncludeReason).isReferencedFile</c> (nil-safe; see <see cref="CompilerUtil.isReferencedFile"/>).</summary>
    internal bool isReferencedFile() => kind <= fileIncludeKind.LibReferenceDirective;

    /// <summary>Go: <c>(*FileIncludeReason).asReferencedFileData</c>.</summary>
    internal referencedFileData asReferencedFileData() => referencedFile;

    /// <summary>Go: <c>(*FileIncludeReason).asAutomaticTypeDirectiveFileData</c>.</summary>
    internal automaticTypeDirectiveFileData asAutomaticTypeDirectiveFileData() => automaticTypeDirective;

    /// <summary>Go: <c>(*FileIncludeReason).getReferencedLocation</c>.</summary>
    internal referenceFileLocation getReferencedLocation(Program program)
    {
        var @ref = asReferencedFileData();
        var file = program.GetSourceFileByPath(@ref.file);
        switch (kind)
        {
            case fileIncludeKind.Import:
            {
                Node specifier = null;
                bool isSynthetic = @ref.synthetic != syntheticImportKind.None;
                if (@ref.synthetic == syntheticImportKind.Helpers)
                {
                    program.importHelpersImportSpecifiers?.TryGetValue(@ref.file, out specifier);
                }
                else if (@ref.synthetic == syntheticImportKind.JSXRuntime)
                {
                    specifier = program.jsxRuntimeImportSpecifiers[@ref.file].specifier;
                }
                else if (@ref.index < (file.Imports()?.Length ?? 0))
                {
                    specifier = file.Imports()[@ref.index];
                }
                else
                {
                    int augIndex = file.Imports()?.Length ?? 0;
                    foreach (var imp in file.ModuleAugmentations ?? [])
                    {
                        if (imp.Kind == Kind.StringLiteral)
                        {
                            if (augIndex == @ref.index)
                            {
                                specifier = imp;
                                break;
                            }
                            augIndex++;
                        }
                    }
                }
                var resolution = program.GetResolvedModuleFromModuleSpecifier(file, specifier);
                return new referenceFileLocation
                {
                    file = file,
                    node = specifier,
                    packageId = resolution.PackageId,
                    isSynthetic = isSynthetic,
                };
            }
            case fileIncludeKind.ReferenceFile:
                return new referenceFileLocation { file = file, @ref = file.ReferencedFiles[@ref.index] };
            case fileIncludeKind.TypeReferenceDirective:
                return new referenceFileLocation { file = file, @ref = file.TypeReferenceDirectives[@ref.index] };
            case fileIncludeKind.LibReferenceDirective:
                return new referenceFileLocation { file = file, @ref = file.LibReferenceDirectives[@ref.index] };
            default:
                throw new InvalidOperationException($"unknown reason: {(byte)kind}");
        }
    }

    /// <summary>Go: <c>(*FileIncludeReason).toDiagnostic</c>.</summary>
    internal Diagnostic toDiagnostic(Program program, bool relativeFileName, RootedDirectoryPath relativeTo)
    {
        var key = new includeReasonDiagnosticKey(this, relativeFileName, relativeTo);
        var (cached, ok) = program.includeProcessor.reasonDiagnostics.Load(key);
        if (ok)
        {
            return cached;
        }
        var diagnostic = computeDiagnostic(program, fileName =>
        {
            if (relativeFileName)
            {
                var (relativePath, rok) = program.caseSensitivity.RelativeFilePathFromDirectory(relativeTo, fileName);
                if (rok)
                {
                    return relativePath.AsString();
                }
            }
            return fileName.AsString();
        });
        (diagnostic, _) = program.includeProcessor.reasonDiagnostics.LoadOrStore(key, diagnostic);
        return diagnostic;
    }

    /// <summary>Go: <c>(*FileIncludeReason).computeDiagnostic</c>.</summary>
    internal Diagnostic computeDiagnostic(Program program, Func<RootedFilePath, string> toFileName)
    {
        if (isReferencedFile())
        {
            return computeReferenceFileDiagnostic(program, toFileName);
        }
        switch (kind)
        {
            case fileIncludeKind.RootFile:
                if (program.opts.Config.ConfigFile != null)
                {
                    var config = program.opts.Config;
                    var fileName = config.FileNames()[asIndex()];
                    string matchedFileSpec = config.GetMatchedFileSpec(fileName);
                    if (matchedFileSpec != "")
                    {
                        return AstUtil.NewCompilerDiagnostic(Diagnostics.Part_of_files_list_in_tsconfig_json, matchedFileSpec, toFileName(fileName));
                    }
                    var (matchedIncludeSpec, isDefaultIncludeSpec) = config.GetMatchedIncludeSpec(fileName);
                    if (matchedIncludeSpec != "")
                    {
                        if (isDefaultIncludeSpec)
                        {
                            return AstUtil.NewCompilerDiagnostic(Diagnostics.Matched_by_default_include_pattern_Asterisk_Asterisk_Slash_Asterisk);
                        }
                        return AstUtil.NewCompilerDiagnostic(Diagnostics.Matched_by_include_pattern_0_in_1, matchedIncludeSpec, toFileName(config.ConfigName()));
                    }
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Root_file_specified_for_compilation);
                }
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Root_file_specified_for_compilation);
            case fileIncludeKind.AutomaticTypeDirectiveFile:
            {
                var data = asAutomaticTypeDirectiveFileData();
                if (!program.Options().UsesWildcardTypes())
                {
                    if (!string.IsNullOrEmpty(data.packageId.Name))
                    {
                        return AstUtil.NewCompilerDiagnostic(Diagnostics.Entry_point_of_type_library_0_specified_in_compilerOptions_with_packageId_1, data.typeReference, data.packageId.ToString());
                    }
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Entry_point_of_type_library_0_specified_in_compilerOptions, data.typeReference);
                }
                if (!string.IsNullOrEmpty(data.packageId.Name))
                {
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Entry_point_for_implicit_type_library_0_with_packageId_1, data.typeReference, data.packageId.ToString());
                }
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Entry_point_for_implicit_type_library_0, data.typeReference);
            }
            case fileIncludeKind.LibFile:
            {
                var (index, ok) = asLibFileIndex();
                if (ok)
                {
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Library_0_specified_in_compilerOptions, program.Options().Lib[index]);
                }
                string target = program.Options().GetEmitScriptTarget().String();
                if (target != "")
                {
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Default_library_for_target_0, target);
                }
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Default_library);
            }
            case fileIncludeKind.ContentMapperSupplemental:
            {
                var canonical = program.GetSourceFileByPath(canonicalSourceFile);
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Supplemental_virtual_file_produced_by_the_content_mapper_for_file_0, toFileName(canonical.FileName()));
            }
            default:
                throw new InvalidOperationException($"unknown reason: {(byte)kind}");
        }
    }

    /// <summary>Go: <c>(*FileIncludeReason).computeReferenceFileDiagnostic</c>.</summary>
    internal Diagnostic computeReferenceFileDiagnostic(Program program, Func<RootedFilePath, string> toFileName)
    {
        var referenceLocation = program.includeProcessor.getReferenceLocation(this, program);
        string referenceText = referenceLocation.text();
        bool hasPackageId = !string.IsNullOrEmpty(referenceLocation.packageId.Name);
        switch (kind)
        {
            case fileIncludeKind.Import:
                if (!referenceLocation.isSynthetic)
                {
                    if (hasPackageId)
                    {
                        return AstUtil.NewCompilerDiagnostic(Diagnostics.Imported_via_0_from_file_1_with_packageId_2, referenceText, toFileName(referenceLocation.file.FileName()), referenceLocation.packageId.ToString());
                    }
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Imported_via_0_from_file_1, referenceText, toFileName(referenceLocation.file.FileName()));
                }
                if (referencedFile.synthetic == syntheticImportKind.Helpers)
                {
                    if (hasPackageId)
                    {
                        return AstUtil.NewCompilerDiagnostic(Diagnostics.Imported_via_0_from_file_1_with_packageId_2_to_import_importHelpers_as_specified_in_compilerOptions, referenceText, toFileName(referenceLocation.file.FileName()), referenceLocation.packageId.ToString());
                    }
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Imported_via_0_from_file_1_to_import_importHelpers_as_specified_in_compilerOptions, referenceText, toFileName(referenceLocation.file.FileName()));
                }
                if (hasPackageId)
                {
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Imported_via_0_from_file_1_with_packageId_2_to_import_jsx_and_jsxs_factory_functions, referenceText, toFileName(referenceLocation.file.FileName()), referenceLocation.packageId.ToString());
                }
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Imported_via_0_from_file_1_to_import_jsx_and_jsxs_factory_functions, referenceText, toFileName(referenceLocation.file.FileName()));
            case fileIncludeKind.ReferenceFile:
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Referenced_via_0_from_file_1, referenceText, toFileName(referenceLocation.file.FileName()));
            case fileIncludeKind.TypeReferenceDirective:
                if (hasPackageId)
                {
                    return AstUtil.NewCompilerDiagnostic(Diagnostics.Type_library_referenced_via_0_from_file_1_with_packageId_2, referenceText, toFileName(referenceLocation.file.FileName()), referenceLocation.packageId.ToString());
                }
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Type_library_referenced_via_0_from_file_1, referenceText, toFileName(referenceLocation.file.FileName()));
            case fileIncludeKind.LibReferenceDirective:
                return AstUtil.NewCompilerDiagnostic(Diagnostics.Library_referenced_via_0_from_file_1, referenceText, toFileName(referenceLocation.file.FileName()));
            default:
                throw new InvalidOperationException($"unknown reason: {(byte)kind}");
        }
    }

    /// <summary>Go: <c>(*FileIncludeReason).toRelatedInfo</c>.</summary>
    internal Diagnostic toRelatedInfo(Program program)
    {
        if (isReferencedFile())
        {
            return computeReferenceFileRelatedInfo(program);
        }
        if (program.opts.Config.ConfigFile == null)
        {
            return null;
        }
        var config = program.opts.Config;
        switch (kind)
        {
            case fileIncludeKind.RootFile:
            {
                var fileName = config.FileNames()[asIndex()];
                string matchedFileSpec = config.GetMatchedFileSpec(fileName);
                if (matchedFileSpec != "")
                {
                    var filesNode = TsOptionsUtil.GetTsConfigPropArrayElementValue(config.ConfigFile.SourceFile, "files", matchedFileSpec);
                    if (filesNode != null)
                    {
                        return TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(config.ConfigFile.SourceFile, filesNode.AsNode(), Diagnostics.File_is_matched_by_files_list_specified_here);
                    }
                }
                else
                {
                    var (matchedIncludeSpec, isDefaultIncludeSpec) = config.GetMatchedIncludeSpec(fileName);
                    if (matchedIncludeSpec != "" && !isDefaultIncludeSpec)
                    {
                        var includeNode = TsOptionsUtil.GetTsConfigPropArrayElementValue(config.ConfigFile.SourceFile, "include", matchedIncludeSpec);
                        if (includeNode != null)
                        {
                            return TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(config.ConfigFile.SourceFile, includeNode.AsNode(), Diagnostics.File_is_matched_by_include_pattern_specified_here);
                        }
                    }
                }
                break;
            }
            case fileIncludeKind.AutomaticTypeDirectiveFile:
                if (!program.Options().UsesWildcardTypes())
                {
                    var data = asAutomaticTypeDirectiveFileData();
                    var typesSyntax = TsOptionsUtil.GetOptionsSyntaxByArrayElementValue(program.includeProcessor.getCompilerOptionsObjectLiteralSyntax(program), "types", data.typeReference);
                    if (typesSyntax != null)
                    {
                        return TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(config.ConfigFile.SourceFile, typesSyntax.AsNode(), Diagnostics.File_is_entry_point_of_type_library_specified_here);
                    }
                }
                break;
            case fileIncludeKind.LibFile:
            {
                var (index, ok) = asLibFileIndex();
                if (ok)
                {
                    var libSyntax = TsOptionsUtil.GetOptionsSyntaxByArrayElementValue(program.includeProcessor.getCompilerOptionsObjectLiteralSyntax(program), "lib", program.Options().Lib[index]);
                    if (libSyntax != null)
                    {
                        return TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(config.ConfigFile.SourceFile, libSyntax.AsNode(), Diagnostics.File_is_library_specified_here);
                    }
                }
                else
                {
                    string target = program.Options().GetEmitScriptTarget().String();
                    if (target != "")
                    {
                        var targetValueSyntax = TsOptionsUtil.ForEachPropertyAssignment(program.includeProcessor.getCompilerOptionsObjectLiteralSyntax(program), "target", TsOptionsUtil.GetCallbackForFindingPropertyAssignmentByValue(target));
                        if (targetValueSyntax != null)
                        {
                            return TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(config.ConfigFile.SourceFile, targetValueSyntax.AsNode(), Diagnostics.File_is_default_library_for_target_specified_here);
                        }
                    }
                }
                break;
            }
            case fileIncludeKind.ContentMapperSupplemental:
                return null;
            default:
                throw new InvalidOperationException($"unknown reason: {(byte)kind}");
        }
        return null;
    }

    /// <summary>Go: <c>(*FileIncludeReason).computeReferenceFileRelatedInfo</c>.</summary>
    internal Diagnostic computeReferenceFileRelatedInfo(Program program)
    {
        var referenceLocation = program.includeProcessor.getReferenceLocation(this, program);
        if (referenceLocation.isSynthetic)
        {
            return null;
        }
        switch (kind)
        {
            case fileIncludeKind.Import:
                return referenceLocation.diagnosticAt(Diagnostics.File_is_included_via_import_here);
            case fileIncludeKind.ReferenceFile:
                return referenceLocation.diagnosticAt(Diagnostics.File_is_included_via_reference_here);
            case fileIncludeKind.TypeReferenceDirective:
                return referenceLocation.diagnosticAt(Diagnostics.File_is_included_via_type_library_reference_here);
            case fileIncludeKind.LibReferenceDirective:
                return referenceLocation.diagnosticAt(Diagnostics.File_is_included_via_library_reference_here);
            default:
                throw new InvalidOperationException($"unknown reason: {(byte)kind}");
        }
    }
}

/// <summary>Go: <c>compiler.referencedFileData</c>.</summary>
internal sealed class referencedFileData
{
    internal PathKey file;
    internal int index;
    internal syntheticImportKind synthetic;
}

/// <summary>
/// Go: <c>compiler.syntheticImportKind</c> — identifies a synthetic import by kind rather than by node, so that include
/// reasons stay valid in programs that reuse them with a replaced file.
/// </summary>
internal enum syntheticImportKind : byte
{
    None = 0,
    Helpers = 1,
    JSXRuntime = 2,
}

/// <summary>Go: <c>compiler.referenceFileLocation</c>.</summary>
internal sealed class referenceFileLocation
{
    internal SourceFile file;
    internal Node node;
    internal FileReference? @ref;
    internal PackageId packageId;
    internal bool isSynthetic;

    /// <summary>Go: <c>(*referenceFileLocation).text</c>.</summary>
    internal string text()
    {
        if (node != null)
        {
            if (!AstUtil.NodeIsSynthesized(node))
            {
                int start = ScannerUtil.SkipTrivia(file.Text(), node.Loc.Pos);
                return file.Text()[start..node.End()];
            }
            return "\"" + node.Text() + "\"";
        }
        var r = @ref.Value;
        return file.Text()[r.Pos()..r.End()];
    }

    /// <summary>Go: <c>(*referenceFileLocation).diagnosticAt</c>.</summary>
    internal Diagnostic diagnosticAt(Message message, params object[] args)
    {
        if (node != null)
        {
            return TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(file, node, message, args);
        }
        return AstUtil.NewDiagnostic(file, @ref.Value.TextRange, message, args);
    }
}

/// <summary>Go: <c>compiler.automaticTypeDirectiveFileData</c>.</summary>
internal sealed class automaticTypeDirectiveFileData
{
    internal string typeReference;
    internal PackageId packageId;
}

public static partial class CompilerUtil
{
    /// <summary>Go: <c>compiler.newReferencedFileIncludeReason</c>.</summary>
    internal static FileIncludeReason newReferencedFileIncludeReason(fileIncludeKind kind, PathKey file, int index, syntheticImportKind synthetic) =>
        new()
        {
            kind = kind,
            referencedFile = new referencedFileData { file = file, index = index, synthetic = synthetic },
        };

    /// <summary>Go: <c>(*FileIncludeReason).isReferencedFile</c> on a possibly nil receiver.</summary>
    internal static bool isReferencedFile(FileIncludeReason r) => r != null && r.isReferencedFile();
}
