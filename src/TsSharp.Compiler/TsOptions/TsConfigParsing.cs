// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/tsconfigparsing.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go `any` JSON values are boxed C# values (see TsSharp.Json): []any is object?[], *collections.OrderedMap[string, any]
// is OrderedMap<string, object?>, float64 is double, struct{}{} is Unit. Go []*ast.Diagnostic results are
// List<Diagnostic>? (null for a nil slice), as in the other tsoptions ports.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Localization;
using TsSharp.Module;
using TsSharp.NativePath;
using TsSharp.Parsing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>type extendsResult struct</c>.</summary>
internal sealed class ExtendsResult
{
    public ParsedCompilerOptions Options = null!;
    public object?[]? Include;
    public object?[]? Exclude;
    public object?[]? Files;
    public object?[]? ContentMappers;
    public RootedFilePath ContentMappersConfigFile;
    public SourceFile? ContentMapperSourceFile;
    public bool CompileOnSave;
    public Set<RootedFilePath> ExtendedSourceFiles = new();
}

/// <summary>Go: <c>type configFileSpecs struct</c>.</summary>
internal sealed class ConfigFileSpecs
{
    public object?[]? FilesSpecs; // Go: any
    // Present to report errors (user specified specs), validatedIncludeSpecs are used for file name matching
    public object?[]? IncludeSpecs; // Go: any
    // Present to report errors (user specified specs), validatedExcludeSpecs are used for file name matching
    public object?[]? ExcludeSpecs; // Go: any
    public FileSpec[]? ValidatedFilesSpec;
    public RootedFilePath[]? ValidatedFileNames;
    public Dictionary<PathKey, FileSpec>? FileSpecByPath;
    public PathPattern[]? ValidatedIncludeSpecs;
    public PathPattern[]? ValidatedExcludeSpecs;
    public FileSpec[]? ValidatedFilesSpecBeforeSubstitution;
    public PathPattern[]? ValidatedIncludeSpecsBeforeSubstitution;
    public bool IsDefaultIncludeSpec;

    public PathPattern GetMatchedIncludeSpec(RootedFilePath fileName, RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity)
    {
        if (ValidatedIncludeSpecs is null || ValidatedIncludeSpecs.Length == 0)
        {
            return default;
        }
        for (int index = 0; index < ValidatedIncludeSpecs.Length; index++)
        {
            PathPattern spec = ValidatedIncludeSpecs[index];
            SpecMatcher? includeMatcher = VfsMatchUtil.NewSpecMatcher([spec], currentDirectory, Usage.UsageFiles, caseSensitivity);
            if (includeMatcher is not null && includeMatcher.MatchFileName(fileName))
            {
                return ValidatedIncludeSpecsBeforeSubstitution![index];
            }
        }
        return default;
    }

    public FileSpec GetMatchedFileSpec(PathKey filePath) =>
        FileSpecByPath is not null && FileSpecByPath.TryGetValue(filePath, out FileSpec spec) ? spec : default;
}

/// <summary>Go: <c>type ExtendedConfigCache interface</c>.</summary>
public interface ExtendedConfigCache
{
    ExtendedConfigCacheEntry GetExtendedConfig(RootedFilePath fileName, PathKey path, PathKey[]? resolutionStack, IFS fs);
}

/// <summary>Go: <c>type ExtendedConfigCacheEntry struct</c>.</summary>
public sealed class ExtendedConfigCacheEntry
{
    internal TsConfigSourceFile? ExtendedResult;
    internal ParsedTsconfig? ExtendedConfig;
    internal List<Diagnostic>? Errors;

    /// <summary>Go: <c>(*ExtendedConfigCacheEntry).ExtendedFileNames</c>.</summary>
    public RootedFilePath[]? ExtendedFileNames()
    {
        if (ExtendedResult is not null)
        {
            return ExtendedResult.ExtendedSourceFiles?.ToArray();
        }
        return null;
    }
}

/// <summary>Go: <c>type parsedTsconfig struct</c>.</summary>
internal sealed class ParsedTsconfig
{
    public object? Raw;
    public ParsedCompilerOptions? Options;
    public TypeAcquisition? TypeAcquisition;
    public RootedFilePath[]? ExtendedConfigPaths;
    public RootedFilePath ContentMappersConfigFile;
    public SourceFile? ContentMapperSourceFile;
}

/// <summary>
/// Go: <c>type parsedCompilerOptions struct { *core.CompilerOptions; unresolvedPaths }</c>. Go's embedded pointer may
/// be nil (the wrapper around a nil existingOptions), and so may the map; both are then null here.
/// </summary>
internal sealed class ParsedCompilerOptions(CompilerOptions compilerOptions, UnresolvedCompilerOptionPaths? unresolvedPaths)
{
    public CompilerOptions CompilerOptions = compilerOptions;
    public UnresolvedCompilerOptionPaths? UnresolvedPaths = unresolvedPaths;

    public void ParseOption(string key, object? value) =>
        new CompilerOptionsParser(CompilerOptions, UnresolvedPaths).ParseOption(key, value);
}

/// <summary>Go: <c>type TsConfigSourceFile struct</c>.</summary>
public sealed class TsConfigSourceFile
{
    public List<RootedFilePath>? ExtendedSourceFiles;
    internal ConfigFileSpecs? ConfigFileSpecs;
    public SourceFile SourceFile = null!;
}

/// <summary>Go: the <c>onPropertySet</c> callback of <c>jsonConversionNotifier</c>.</summary>
internal delegate (object? value, List<Diagnostic>? errors) OnPropertySet(
    string keyText, object? value, PropertyAssignment propertyAssignment, CommandLineOption? parentOption, CommandLineOption? option);

/// <summary>Go: <c>type jsonConversionNotifier struct</c>.</summary>
internal sealed class JsonConversionNotifier(CommandLineOption rootOptions, OnPropertySet onPropertySet)
{
    public CommandLineOption RootOptions = rootOptions;
    public OnPropertySet OnPropertySet = onPropertySet;
}

/// <summary>Go: <c>type ParseConfigHost interface</c>.</summary>
public interface ParseConfigHost
{
    IFS FS();

    bool IsContentMapperPackageAllowed(RootedDirectoryPath packageDirectory);
}

/// <summary>Go: <c>type defaultParseConfigHost struct</c>.</summary>
internal sealed class DefaultParseConfigHost(IFS fs) : ParseConfigHost
{
    public IFS FS() => fs;

    public bool IsContentMapperPackageAllowed(RootedDirectoryPath packageDirectory) => true;
}

/// <summary>Go: <c>type tsConfigOptions struct</c> (unused in tsgo; kept for parity).</summary>
internal sealed class TsConfigOptions
{
    public Dictionary<string, string[]>? Prop;
    public ProjectReference[]? References;
    public string NotDefined = "";
}

/// <summary>Go: <c>type propOfRaw struct</c>.</summary>
internal struct PropOfRaw
{
    public object?[]? SliceValue;
    public string WrongValue;
}

/// <summary>Go: <c>type extensionSiblings struct</c> — computes keys of files that differ from file only by extension.</summary>
internal struct ExtensionSiblings
{
    public RootedFilePath File;
    public PathKey Key;
    public string Ext;
    // keyMapper is set when sibling keys cannot be derived from the file's key.
    public Func<RootedFilePath, PathKey>? KeyMapper;

    public readonly PathKey SiblingKey(string ext)
    {
        if (KeyMapper is not null)
        {
            return KeyMapper(File.ChangeExtension(ext));
        }
        return Key.ReplaceCanonicalExtension(Ext, ext);
    }
}

public static partial class TsOptionsUtil
{
    private static void AppendErrors(ref List<Diagnostic>? errors, List<Diagnostic>? items)
    {
        if (items is not null && items.Count != 0)
        {
            (errors ??= []).AddRange(items);
        }
    }

    private static void AppendError(ref List<Diagnostic>? errors, Diagnostic item) => (errors ??= []).Add(item);

    private static ReadOnlySpan<T> AsSpan<T>(List<T>? list) => CollectionsMarshal.AsSpan(list);

    internal static (ParsedTsconfig config, List<Diagnostic>? errors) ParseOwnConfigOfJsonSourceFile(
        SourceFile sourceFile,
        IFS fs,
        RootedDirectoryPath basePath,
        RootedFilePath configFileName)
    {
        ParsedCompilerOptions compilerOptions = GetDefaultCompilerOptions(configFileName);
        TypeAcquisition typeAcquisition = GetDefaultTypeAcquisition(configFileName);
        RootedFilePath[]? extendedConfigPaths = null;
        List<Node>? rootCompilerOptions = null;
        List<Diagnostic>? errors = null;
        (object? value, List<Diagnostic>? errors) OnPropertySet(
            string keyText,
            object? value,
            PropertyAssignment propertyAssignment,
            CommandLineOption? parentOption, // TsConfigOnlyOption,
            CommandLineOption? option)
        {
            // Ensure value is verified except for extends which is handled in its own way for error reporting
            List<Diagnostic>? propertySetErrors = null;
            if (option is not null && !ReferenceEquals(option, ExtendsOptionDeclaration))
            {
                (value, propertySetErrors) = ConvertJsonOption(option, value, basePath, propertyAssignment, propertyAssignment.Initializer, sourceFile);
            }
            if (parentOption is not null && parentOption.Name != "undefined" && value is not null)
            {
                if (option is not null && option.Name != "")
                {
                    switch (parentOption.Name)
                    {
                        case "compilerOptions":
                            compilerOptions.ParseOption(option.Name, value);
                            break;
                        case "typeAcquisition":
                            ParseTypeAcquisition(option.Name, value, typeAcquisition);
                            break;
                    }
                }
                else if (keyText != "" && ExtraKeyDiagnostics(parentOption.Name) is not null)
                {
                    Message unknownNameDiag = ExtraKeyDiagnostics(parentOption.Name)!;
                    if (parentOption.ElementOptions is not null)
                    {
                        CommandLineOption? possibleOption = parentOption.ElementOptions.Get(keyText);
                        possibleOption ??= parentOption.ElementOptions.GetSpellingSuggestion(keyText);
                        if (possibleOption is not null && possibleOption.Name != keyText)
                        {
                            AppendError(ref propertySetErrors, CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(
                                sourceFile,
                                propertyAssignment.Name(),
                                ExtraKeyDidYouMeanDiagnostics(parentOption.Name)!,
                                keyText,
                                possibleOption.Name));
                        }
                        else
                        {
                            AppendError(ref propertySetErrors, CreateUnknownOptionError(
                                keyText,
                                unknownNameDiag,
                                "", /*unknownOptionErrorText*/
                                propertyAssignment.Name(),
                                sourceFile,
                                null, /*alternateMode*/
                                null, /*unknownDidYouMeanDiagnostic*/
                                null /*optionsNameMap*/));
                        }
                    }
                    else
                    {
                        // errors = append(errors, ast.NewCompilerDiagnostic(diagnostics.Unknown_compiler_option_0_Did_you_mean_1, keyText, core.FindKey(parentOption.ElementOptions, keyText)))
                    }
                }
            }
            else if (ReferenceEquals(parentOption, TsconfigRootOptionsMap))
            {
                if (ReferenceEquals(option, ExtendsOptionDeclaration))
                {
                    (RootedFilePath[]? configPath, List<Diagnostic>? err) = GetExtendsConfigPathOrArray(value, fs, basePath, configFileName, propertyAssignment, propertyAssignment.Initializer, sourceFile);
                    extendedConfigPaths = configPath;
                    AppendErrors(ref propertySetErrors, err);
                }
                else if (option is null)
                {
                    if (keyText == "excludes")
                    {
                        AppendError(ref propertySetErrors, CreateDiagnosticForNodeInSourceFile(sourceFile, propertyAssignment.Name(), Diagnostics.Unknown_option_excludes_Did_you_mean_exclude));
                    }
                    if (CoreUtil.Find<CommandLineOption>(OptionsForCompiler, (CommandLineOption option) => option.Name == keyText) is not null)
                    {
                        (rootCompilerOptions ??= []).Add(propertyAssignment.Name());
                    }
                }
            }
            return (value, propertySetErrors);
        }

        (object? json, List<Diagnostic>? err) = ConvertConfigFileToObject(
            sourceFile,
            new JsonConversionNotifier(
                TsconfigRootOptionsMap,
                OnPropertySet));
        AppendErrors(ref errors, err);
        if (rootCompilerOptions is not null && rootCompilerOptions.Count != 0 && json is OrderedMap<string, object?> jsonObject && !jsonObject.Has("compilerOptions"))
        {
            AppendError(ref errors, CreateDiagnosticForNodeInSourceFile(
                sourceFile,
                rootCompilerOptions[0],
                Diagnostics.X_0_should_be_set_inside_the_compilerOptions_object_of_the_config_json_file,
                AstUtil.GetTextOfPropertyName(rootCompilerOptions[0])));
        }
        return (new ParsedTsconfig
        {
            Raw = json,
            Options = compilerOptions,
            TypeAcquisition = typeAcquisition,
            ExtendedConfigPaths = extendedConfigPaths,
            ContentMappersConfigFile = configFileName,
        }, errors);
    }

    internal static SourceFile? TsconfigToSourceFile(TsConfigSourceFile? tsconfigSourceFile)
    {
        if (tsconfigSourceFile is null)
        {
            return null;
        }
        return tsconfigSourceFile.SourceFile;
    }

    /// <summary>Go: <c>NewTsconfigSourceFileFromFilePath</c>.</summary>
    public static TsConfigSourceFile NewTsconfigSourceFileFromFilePath(RootedFilePath configFileName, PathKey configPath, string configSourceText)
    {
        SourceFile sourceFile = ParserUtil.ParseSourceFile(new SourceFileParseOptions
        {
            FileName = configFileName,
            PathKey = configPath,
        }, configSourceText, ScriptKind.JSON);
        return new TsConfigSourceFile
        {
            SourceFile = sourceFile,
        };
    }

    internal static (object? value, List<Diagnostic>? errors) ConvertConfigFileToObject(
        SourceFile sourceFile,
        JsonConversionNotifier? jsonConversionNotifier)
    {
        Node? rootExpression = null;
        if (sourceFile.Statements.Nodes.Length > 0)
        {
            rootExpression = sourceFile.Statements.Nodes[0].Expression();
        }
        if (rootExpression is not null && rootExpression.Kind != Kind.ObjectLiteralExpression)
        {
            string baseFileName = "tsconfig.json";
            if (sourceFile.FileName().BaseName() == "jsconfig.json")
            {
                baseFileName = "jsconfig.json";
            }
            List<Diagnostic> errors = [CreateDiagnosticForNodeInSourceFile(sourceFile, rootExpression, Diagnostics.The_root_value_of_a_0_file_must_be_an_object, baseFileName)];
            // Last-ditch error recovery. Somewhat useful because the JSON parser will recover from some parse errors by
            // synthesizing a top-level array literal expression. There's a reasonable chance the first element of that
            // array is a well-formed configuration object, made into an array element by stray characters.
            if (AstUtil.IsArrayLiteralExpression(rootExpression))
            {
                Node? firstObject = CoreUtil.Find<Node>(rootExpression.Elements(), AstUtil.IsObjectLiteralExpression);
                if (firstObject is not null)
                {
                    return ConvertToJson(sourceFile, firstObject, true /*returnValue*/, jsonConversionNotifier);
                }
            }
            return (new OrderedMap<string, object?>(), errors);
        }
        return ConvertToJson(sourceFile, rootExpression, true, jsonConversionNotifier);
    }

    internal static bool IsCompilerOptionsValue(CommandLineOption? option, object? value)
    {
        if (option is not null)
        {
            if (value is null)
            {
                return !option.DisallowNullOrUndefined();
            }
            if (option.Kind == CommandLineOptionKind.List)
            {
                return value is Array;
            }
            if (option.Kind == CommandLineOptionKind.ListOrElement)
            {
                if (value is Array)
                {
                    return true;
                }
                else
                {
                    return IsCompilerOptionsValue(option.Elements(), value);
                }
            }
            if (option.Kind == CommandLineOptionKind.String)
            {
                return value is string;
            }
            if (option.Kind == CommandLineOptionKind.Boolean)
            {
                return value is bool;
            }
            if (option.Kind == CommandLineOptionKind.Number)
            {
                return value is double;
            }
            if (option.Kind == CommandLineOptionKind.Object)
            {
                return value is OrderedMap<string, object?>;
            }
            if (option.Kind == CommandLineOptionKind.Enum && value is string)
            {
                return true;
            }
        }
        return false;
    }

    internal static (object? value, List<Diagnostic>? errors) ValidateJsonOptionValue(
        CommandLineOption opt,
        object? val,
        Node? valueExpression,
        SourceFile? sourceFile)
    {
        if (val is null)
        {
            return (null, null);
        }

        List<Diagnostic>? errors = null;

        switch (opt.ExtraValidation)
        {
            case ExtraValidation.Locale:
                (_, bool ok) = LocaleUtil.Parse((string)val);
                if (!ok)
                {
                    AppendError(ref errors, CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, valueExpression, Diagnostics.Locale_must_be_an_IETF_BCP_47_language_tag_Examples_Colon_0_1, "en", "ja-jp"));
                }
                break;
        }

        if (errors is not null && errors.Count > 0)
        {
            return (null, errors);
        }
        return (val, null);
    }

    internal static (object?[]? values, List<Diagnostic>? errors) ConvertJsonOptionOfListType(
        CommandLineOption option,
        object? values,
        RootedDirectoryPath basePath,
        PropertyAssignment? propertyAssignment,
        Node? valueExpression,
        SourceFile? sourceFile)
    {
        Node? expression = null;
        List<Diagnostic>? errors = null;
        if (values is object?[] arr)
        {
            object?[]? mappedValues = CoreUtil.MapIndex(arr, (object? v, int index) =>
            {
                if (valueExpression is not null)
                {
                    expression = valueExpression.Elements()[index];
                }
                (object? result, List<Diagnostic>? err) = ConvertJsonOption(option.Elements()!, v, basePath, propertyAssignment, expression, sourceFile);
                AppendErrors(ref errors, err);
                return result;
            });
            object?[]? filteredValues = mappedValues;
            if (!option.ListPreserveFalsyValues)
            {
                filteredValues = CoreUtil.Filter(mappedValues, static (object? v) =>
                    v is not null && v is not false && !(v is double d && d == 0) && v is not "");
            }
            return (filteredValues, errors);
        }
        return (null, errors);
    }

    private const string ConfigDirTemplate = "${configDir}";

    internal static bool StartsWithConfigDirTemplate(string value) =>
        StringUtil.GoToLower(value).StartsWith(StringUtil.GoToLower(ConfigDirTemplate), StringComparison.Ordinal);

    internal static object? NormalizeNonListOptionValue(CommandLineOption option, RootedDirectoryPath basePath, object? value)
    {
        if (option.PathKind.IsRooted())
        {
            string path = TsPathUtil.NormalizeSlashes((string)value!);
            if (!StartsWithConfigDirTemplate(path))
            {
                path = TsPathUtil.GetNormalizedAbsolutePath(path, basePath);
            }
            if (path == "")
            {
                path = ".";
            }
            return path;
        }
        return value;
    }

    /// <summary>
    /// Go: <c>isNetworkPathValue</c> — reports whether a path written in a config file refers to a network location
    /// once resolved against basePath. Checking the resolved path matches what the file system refuses to access,
    /// since normalization can add or remove a `/??/` prefix.
    /// </summary>
    internal static bool IsNetworkPathValue(string value, RootedDirectoryPath basePath) =>
        NativePathUtil.IsNetworkPath(TsPathUtil.GetNormalizedAbsolutePath(value, basePath));

    internal static (object? value, List<Diagnostic>? errors) ConvertJsonOption(
        CommandLineOption opt,
        object? value,
        RootedDirectoryPath basePath,
        PropertyAssignment? propertyAssignment,
        Node? valueExpression,
        SourceFile? sourceFile)
    {
        if (opt.IsCommandLineOnly)
        {
            Node? nodeValue = null;
            if (propertyAssignment is not null)
            {
                nodeValue = propertyAssignment.Name();
            }
            if (sourceFile is null && nodeValue is null)
            {
                return (null, [AstUtil.NewCompilerDiagnostic(Diagnostics.Option_0_can_only_be_specified_on_command_line, opt.Name)]);
            }
            else
            {
                return (null, [CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, nodeValue, Diagnostics.Option_0_can_only_be_specified_on_command_line, opt.Name)]);
            }
        }
        if (IsCompilerOptionsValue(opt, value))
        {
            switch (opt.Kind)
            {
                case CommandLineOptionKind.List:
                    return ConvertJsonOptionOfListType(opt, value, basePath, propertyAssignment, valueExpression, sourceFile); // as ArrayLiteralExpression | undefined
                case CommandLineOptionKind.ListOrElement:
                    if (value is Array)
                    {
                        return ConvertJsonOptionOfListType(opt, value, basePath, propertyAssignment, valueExpression, sourceFile);
                    }
                    else
                    {
                        return ConvertJsonOption(opt.Elements()!, value, basePath, propertyAssignment, valueExpression, sourceFile);
                    }
                case CommandLineOptionKind.Enum:
                    if (value is null)
                    {
                        return (null, null);
                    }
                    return ConvertJsonOptionOfEnumType(opt, (string)value, valueExpression, sourceFile);
            }

            (object? validatedValue, List<Diagnostic>? errors) = ValidateJsonOptionValue(opt, value, valueExpression, sourceFile);
            if ((errors is not null && errors.Count > 0) || validatedValue is null)
            {
                return (validatedValue, errors);
            }
            else if (validatedValue is string path && opt.PathKind.IsRooted() && IsNetworkPathValue(path, basePath))
            {
                return (null, [CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, valueExpression, Diagnostics.Network_path_0_is_not_supported, path)]);
            }
            else
            {
                return (NormalizeNonListOptionValue(opt, basePath, validatedValue), errors);
            }
        }
        else
        {
            return (null, [CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(sourceFile, valueExpression, Diagnostics.Compiler_option_0_requires_a_value_of_type_1, opt.Name, GetCompilerOptionValueTypeString(opt))]);
        }
    }

    internal static (RootedFilePath[]? paths, List<Diagnostic>? errors) GetExtendsConfigPathOrArray(
        object? value, // Go: CompilerOptionsValue
        IFS fs,
        RootedDirectoryPath basePath,
        RootedFilePath configFileName,
        PropertyAssignment? propertyAssignment,
        Node? valueExpression,
        SourceFile? sourceFile)
    {
        List<RootedFilePath>? extendedConfigPathArray = null;
        RootedDirectoryPath newBase = basePath;
        if (!configFileName.IsEmpty)
        {
            newBase = configFileName.Directory();
        }
        if (value is null)
        {
            (_, List<Diagnostic>? nullErrors) = ConvertJsonOption(ExtendsOptionDeclaration, value, basePath, propertyAssignment, valueExpression, sourceFile);
            return (extendedConfigPathArray?.ToArray(), nullErrors);
        }
        if (value is string str)
        {
            (RootedFilePath val, List<Diagnostic>? err) = GetExtendsConfigPath(str, fs, newBase, valueExpression, sourceFile);
            if (!val.IsEmpty)
            {
                (extendedConfigPathArray ??= []).Add(val);
            }
            return (extendedConfigPathArray?.ToArray(), err);
        }
        List<Diagnostic>? errors = null;
        if (value is Array)
        {
            // Go: value.([]any) — panics for any other slice type.
            object?[] values = (object?[])value;
            for (int index = 0; index < values.Length; index++)
            {
                object? fileName = values[index];
                Node? expression = null;
                if (valueExpression is not null)
                {
                    expression = valueExpression.Elements()[index];
                }
                if (IsStringValue(fileName))
                {
                    (RootedFilePath val, List<Diagnostic>? err) = GetExtendsConfigPath((string)fileName!, fs, newBase, expression, sourceFile);
                    if (!val.IsEmpty)
                    {
                        (extendedConfigPathArray ??= []).Add(val);
                    }
                    AppendErrors(ref errors, err);
                }
                else
                {
                    (_, List<Diagnostic>? err) = ConvertJsonOption(ExtendsOptionDeclaration.Elements()!, fileName, basePath, propertyAssignment, expression, sourceFile);
                    AppendErrors(ref errors, err);
                }
            }
        }
        else
        {
            (_, errors) = ConvertJsonOption(ExtendsOptionDeclaration, value, basePath, propertyAssignment, valueExpression, sourceFile);
        }
        return (extendedConfigPathArray?.ToArray(), errors);
    }

    internal static (RootedFilePath path, List<Diagnostic>? errors) GetExtendsConfigPath(
        string extendedConfig,
        IFS fs,
        RootedDirectoryPath basePath,
        Node? valueExpression,
        SourceFile? sourceFile)
    {
        extendedConfig = TsPathUtil.NormalizeSlashes(extendedConfig);
        List<Diagnostic>? errors = null;
        SourceFile? errorFile = null;
        if (sourceFile is not null)
        {
            errorFile = sourceFile;
        }
        if (IsNetworkPathValue(extendedConfig, basePath))
        {
            AppendError(ref errors, CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(errorFile, valueExpression, Diagnostics.Network_path_0_is_not_supported, extendedConfig));
            return (default, errors);
        }
        if (TsPathUtil.IsRootedDiskPath(extendedConfig) || extendedConfig.StartsWith("./", StringComparison.Ordinal) || extendedConfig.StartsWith("../", StringComparison.Ordinal))
        {
            RootedFilePath extendedConfigPath = TsPathUtil.ToRootedFilePath(extendedConfig, basePath);
            if (!fs.FileExists(extendedConfigPath) && !extendedConfigPath.ExtensionIs(TsPathUtil.ExtensionJson))
            {
                extendedConfigPath = extendedConfigPath.AppendSuffix(TsPathUtil.ExtensionJson);
                if (!fs.FileExists(extendedConfigPath))
                {
                    AppendError(ref errors, CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(errorFile, valueExpression, Diagnostics.File_0_not_found, extendedConfig));
                    return (default, errors);
                }
            }
            return (extendedConfigPath, errors);
        }
        // If the path isn't a rooted or relative path, resolve like a module
        ResolvedModule resolved = ModuleUtil.ResolveConfig(extendedConfig, basePath.ResolveFile("tsconfig.json"), fs);
        if (resolved.IsResolved())
        {
            return (resolved.ResolvedFileName, errors);
        }
        if (extendedConfig == "")
        {
            AppendError(ref errors, CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(errorFile, valueExpression, Diagnostics.Compiler_option_0_cannot_be_given_an_empty_string, "extends"));
        }
        else
        {
            AppendError(ref errors, CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(errorFile, valueExpression, Diagnostics.File_0_not_found, extendedConfig));
        }
        return (default, errors);
    }

    // Go: CommandLineOptionNameMap, its methods, commandLineOptionsToMap and CommandLineCompilerOptionsMap are in NameMap.cs.

    internal static O ConvertMapToOptions<O>(OrderedMap<string, object?> compilerOptions, O result)
        where O : OptionParser
    {
        // Values have already been validated and converted.
        foreach (KeyValuePair<string, object?> entry in compilerOptions.Entries())
        {
            result.ParseOption(entry.Key, entry.Value);
        }
        return result;
    }

    internal static (O result, List<Diagnostic>? errors) ConvertOptionsFromJson<O>(CommandLineOptionNameMap optionsNameMap, object? jsonOptions, RootedDirectoryPath basePath, O result)
        where O : OptionParser
    {
        if (jsonOptions is null)
        {
            return (result, null);
        }
        if (jsonOptions is not OrderedMap<string, object?> jsonMap)
        {
            // !!! probably should be an error
            return (result, null);
        }
        List<Diagnostic>? errors = null;
        foreach (KeyValuePair<string, object?> entry in jsonMap.Entries())
        {
            string key = entry.Key;
            CommandLineOption? opt = optionsNameMap.Get(key);
            if (opt is not null && opt.Name != key)
            {
                // Case-insensitive match found but exact case doesn't match - provide "did you mean" suggestion
                AppendError(ref errors, CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(null, null, result.UnknownDidYouMeanDiagnostic(), key, opt.Name));
                continue;
            }
            if (opt is null)
            {
                AppendError(ref errors, CreateUnknownOptionError(key, result.UnknownOptionDiagnostic(), "", null, null, null, result.UnknownDidYouMeanDiagnostic(), optionsNameMap));
                continue;
            }

            (object? convertJson, List<Diagnostic>? err) = ConvertJsonOption(opt, entry.Value, basePath, null, null, null);
            AppendErrors(ref errors, err);
            result.ParseOption(key, convertJson);
        }
        return (result, errors);
    }

    internal static (object? value, List<Diagnostic>? errors) ConvertArrayLiteralExpressionToJson(
        SourceFile sourceFile,
        Node[]? elements,
        CommandLineOption? elementOption,
        bool returnValue)
    {
        if (!returnValue)
        {
            foreach (Node element in elements.AsSpan())
            {
                ConvertPropertyValueToJson(sourceFile, element, elementOption, returnValue, null);
            }
            return (null, null);
        }
        // Filter out invalid values
        if (elements is null || elements.Length == 0)
        {
            // Always return an empty array, even if elements is nil.
            // The parser will produce nil slices instead of allocating empty ones.
            return (Array.Empty<object?>(), null);
        }
        List<Diagnostic>? errors = null;
        List<object?>? value = null;
        foreach (Node element in elements)
        {
            (object? convertedValue, List<Diagnostic>? err) = ConvertPropertyValueToJson(sourceFile, element, elementOption, returnValue, null);
            AppendErrors(ref errors, err);
            if (convertedValue is not null)
            {
                (value ??= []).Add(convertedValue);
            }
        }
        // DIVERGENCE: when every element converts to nil, Go returns a nil []any inside a non-nil `any` (it marshals
        // as [] and is not == nil); C# has no typed null, so the closest equivalent is an empty array.
        return (value?.ToArray() ?? [], errors);
    }

    /// <summary>
    /// Go: <c>ParseConfigFileTextToJson</c> — parses the text of the tsconfig.json file. fileName is the path to the
    /// config file, jsonText is the text of the config file.
    /// </summary>
    public static (object? config, List<Diagnostic>? errors) ParseConfigFileTextToJson(RootedFilePath fileName, PathKey path, string jsonText)
    {
        SourceFile jsonSourceFile = ParserUtil.ParseSourceFile(new SourceFileParseOptions
        {
            FileName = fileName,
            PathKey = path,
        }, jsonText, ScriptKind.JSON);
        (object? config, List<Diagnostic>? errors) = ConvertConfigFileToObject(jsonSourceFile /*jsonConversionNotifier*/, null);
        Diagnostic[]? parseDiagnostics = jsonSourceFile.Diagnostics();
        if (parseDiagnostics is not null && parseDiagnostics.Length > 0)
        {
            errors = [parseDiagnostics[0]];
        }
        return (config, errors);
    }

    /// <summary>Go: <c>NewDefaultParseConfigHost</c> — creates a host that allows content mapper packages from any location.</summary>
    public static ParseConfigHost NewDefaultParseConfigHost(IFS fs) => new DefaultParseConfigHost(fs);

    /// <summary>Go: <c>ParseJsonSourceFileConfigFileContent</c>.</summary>
    public static ParsedCommandLine ParseJsonSourceFileConfigFileContent(
        TsConfigSourceFile sourceFile,
        ParseConfigHost host,
        RootedDirectoryPath basePath,
        CompilerOptions? existingOptions,
        OrderedMap<string, object?>? existingOptionsRaw,
        PathKey[]? resolutionStack,
        ExtendedConfigCache? extendedConfigCache)
    {
        // tracing?.push(tracing.Phase.Parse, "parseJsonSourceFileConfigFileContent", { path: sourceFile.fileName });
        ParsedCommandLine result = ParseJsonConfigFileContentWorker(null /*json*/, sourceFile, host, basePath, existingOptions, existingOptionsRaw, sourceFile.SourceFile.FileName(), resolutionStack, extendedConfigCache);
        // tracing?.pop();
        return result;
    }

    internal static (OrderedMap<string, object?>? value, List<Diagnostic>? errors) ConvertObjectLiteralExpressionToJson(
        SourceFile sourceFile,
        bool returnValue,
        ObjectLiteralExpression node,
        CommandLineOption? objectOption,
        JsonConversionNotifier? jsonConversionNotifier)
    {
        OrderedMap<string, object?>? result = null;
        if (returnValue)
        {
            result = new OrderedMap<string, object?>();
        }
        List<Diagnostic>? errors = null;
        foreach (Node element in node.Properties.Nodes.AsSpan())
        {
            if (element.Kind != Kind.PropertyAssignment)
            {
                AppendError(ref errors, AstUtil.NewDiagnostic(sourceFile, element.Loc, Diagnostics.Property_assignment_expected));
                continue;
            }

            if (element.QuestionToken() is { } token)
            {
                AppendError(ref errors, AstUtil.NewDiagnostic(sourceFile, token.Loc, Diagnostics.The_0_modifier_can_only_be_used_in_TypeScript_files, "?"));
            }
            string textOfKey = "";
            if (!AstUtil.IsComputedNonLiteralName(element.Name()))
            {
                (textOfKey, _) = AstUtil.TryGetTextOfPropertyName(element.Name());
            }
            string keyText = textOfKey;
            CommandLineOption? option = null;
            if (keyText != "" && objectOption is not null && objectOption.ElementOptions is not null)
            {
                option = objectOption.ElementOptions.Get(keyText);
                if (option is not null && option.Name != keyText)
                {
                    option = null;
                }
            }
            (object? value, List<Diagnostic>? err) = ConvertPropertyValueToJson(sourceFile, element.AsPropertyAssignment().Initializer, option, returnValue, jsonConversionNotifier);
            AppendErrors(ref errors, err);
            if (keyText != "")
            {
                if (returnValue)
                {
                    result!.Set(keyText, value);
                }
                // Notify key value set, if user asked for it
                if (jsonConversionNotifier is not null)
                {
                    (_, List<Diagnostic>? setErr) = jsonConversionNotifier.OnPropertySet(keyText, value, element.AsPropertyAssignment(), objectOption, option);
                    AppendErrors(ref errors, setErr);
                }
            }
        }
        return (result, errors);
    }

    /// <summary>
    /// Go: <c>convertToJson</c> — converts the json syntax tree into the json value and report errors. This returns the
    /// json value (apart from checking errors) only if returnValue provided is true. Otherwise it just checks the
    /// errors and returns undefined.
    /// </summary>
    internal static (object? value, List<Diagnostic>? errors) ConvertToJson(
        SourceFile sourceFile,
        Node? rootExpression,
        bool returnValue,
        JsonConversionNotifier? jsonConversionNotifier)
    {
        if (rootExpression is null)
        {
            if (returnValue)
            {
                return (default(Unit), null);
            }
            else
            {
                return (null, null);
            }
        }
        CommandLineOption? rootOptions = null;
        if (jsonConversionNotifier is not null)
        {
            rootOptions = jsonConversionNotifier.RootOptions;
        }
        return ConvertPropertyValueToJson(sourceFile, rootExpression, rootOptions, returnValue, jsonConversionNotifier);
    }

    internal static bool IsDoubleQuotedString(Node node) => AstUtil.IsStringLiteral(node);

    internal static (object? value, List<Diagnostic>? errors) ConvertPropertyValueToJson(SourceFile sourceFile, Node valueExpression, CommandLineOption? option, bool returnValue, JsonConversionNotifier? jsonConversionNotifier)
    {
        switch (valueExpression.Kind)
        {
            case Kind.TrueKeyword:
                return (true, null);
            case Kind.FalseKeyword:
                return (false, null);
            case Kind.NullKeyword: // todo: how to manage null
                return (null, null);

            case Kind.StringLiteral:
                if (!IsDoubleQuotedString(valueExpression))
                {
                    return (valueExpression.Text(), [AstUtil.NewDiagnostic(sourceFile, valueExpression.Loc, Diagnostics.String_literal_with_double_quotes_expected)]);
                }
                return (valueExpression.Text(), null);

            case Kind.NumericLiteral:
                return ((double)JsNumUtil.FromString(valueExpression.Text()), null);
            case Kind.PrefixUnaryExpression:
                if (valueExpression.AsPrefixUnaryExpression().Operator != Kind.MinusToken || valueExpression.AsPrefixUnaryExpression().Operand.Kind != Kind.NumericLiteral)
                {
                    break; // not valid JSON syntax
                }
                return ((double)(-JsNumUtil.FromString(valueExpression.AsPrefixUnaryExpression().Operand.Text())), null);
            case Kind.ObjectLiteralExpression:
                ObjectLiteralExpression objectLiteralExpression = valueExpression.AsObjectLiteralExpression();
                // Currently having element option declaration in the tsconfig with type "object"
                // determines if it needs onSetValidOptionKeyValueInParent callback or not
                // At moment there are only "compilerOptions", "typeAcquisition" and "typingOptions"
                // that satisfies it and need it to modify options set in them (for normalizing file paths)
                // vs what we set in the json
                // If need arises, we can modify this interface and callbacks as needed
                return ConvertObjectLiteralExpressionToJson(sourceFile, returnValue, objectLiteralExpression, option, jsonConversionNotifier);
            case Kind.ArrayLiteralExpression:
                (object? result, List<Diagnostic>? arrayErrors) = ConvertArrayLiteralExpressionToJson(
                    sourceFile,
                    valueExpression.Elements(),
                    option,
                    returnValue);
                return (result, arrayErrors);
        }
        // Not in expected format
        List<Diagnostic> errors;
        if (option is not null)
        {
            errors = [AstUtil.NewDiagnostic(sourceFile, valueExpression.Loc, Diagnostics.Compiler_option_0_requires_a_value_of_type_1, option.Name, GetCompilerOptionValueTypeString(option))];
        }
        else
        {
            errors = [AstUtil.NewDiagnostic(sourceFile, valueExpression.Loc, Diagnostics.Property_value_can_only_be_string_literal_numeric_literal_true_false_null_object_literal_or_array_literal)];
        }
        return (null, errors);
    }

    /// <summary>
    /// Go: <c>ParseJsonConfigFileContent</c> — parses the contents of a config file (tsconfig.json).
    /// json: The contents of the config file to parse;
    /// host: File system and content mapper authorization used to parse config inputs;
    /// basePath: A root directory to resolve relative path entries in the config file to. e.g. outDir.
    /// </summary>
    public static ParsedCommandLine ParseJsonConfigFileContent(object? json, ParseConfigHost host, RootedDirectoryPath basePath, CompilerOptions? existingOptions, RootedFilePath configFileName, PathKey[]? resolutionStack, ExtendedConfigCache? extendedConfigCache)
    {
        object? normalized = NormalizeJsonValue(json);
        if (normalized is not OrderedMap<string, object?> jsonObject)
        {
            jsonObject = new OrderedMap<string, object?>();
        }
        ParsedCommandLine result = ParseJsonConfigFileContentWorker(jsonObject, null /*sourceFile*/, host, basePath, existingOptions, null /*existingOptionsRaw*/, configFileName, resolutionStack, extendedConfigCache);
        return result;
    }

    internal static object? NormalizeJsonValue(object? value)
    {
        switch (value)
        {
            case OrderedMap<string, object?> orderedMap:
                foreach (KeyValuePair<string, object?> entry in orderedMap.Entries())
                {
                    orderedMap.Set(entry.Key, NormalizeJsonValue(entry.Value));
                }
                return orderedMap;
            case Dictionary<string, object?> map:
            {
                OrderedMap<string, object?> result = CollectionsUtil.NewOrderedMapWithSizeHint<string, object?>(map.Count);
                var keys = new List<string>(map.Keys);
                GoSort.SortFunc(keys, StringUtil.CompareCodePoints);
                foreach (string key in keys)
                {
                    object? child = map[key];
                    result.Set(key, NormalizeJsonValue(child));
                }
                return result;
            }
            case object?[] anySlice:
            {
                var result = new object?[anySlice.Length];
                for (int i = 0; i < anySlice.Length; i++)
                {
                    result[i] = NormalizeJsonValue(anySlice[i]);
                }
                return result;
            }
            default:
            {
                // Go: reflect over any other slice or array kind (a nil slice is null already here).
                if (value is not Array reflected)
                {
                    return value;
                }
                var result = new object?[reflected.Length];
                for (int i = 0; i < reflected.Length; i++)
                {
                    result[i] = NormalizeJsonValue(reflected.GetValue(i));
                }
                return result;
            }
        }
    }

    /// <summary>Go: <c>convertToObject</c> — converts the json syntax tree into the json value.</summary>
    internal static (object? value, List<Diagnostic>? errors) ConvertToObject(SourceFile sourceFile)
    {
        Node? rootExpression = null;
        if (sourceFile.Statements.Nodes.Length != 0)
        {
            rootExpression = sourceFile.Statements.Nodes[0].Expression();
        }
        return ConvertToJson(sourceFile, rootExpression, true /*returnValue*/, null /*jsonConversionNotifier*/);
    }

    internal static (ParsedCompilerOptions options, List<Diagnostic>? errors) ConvertCompilerOptionsFromJsonWorker(object? jsonOptions, RootedDirectoryPath basePath, RootedFilePath configFileName)
    {
        ParsedCompilerOptions options = GetDefaultCompilerOptions(configFileName);
        (_, List<Diagnostic>? errors) = ConvertOptionsFromJson(CommandLineCompilerOptionsMap, jsonOptions, basePath, new CompilerOptionsParser(
            options.CompilerOptions,
            options.UnresolvedPaths));
        if (!configFileName.IsEmpty)
        {
            options.CompilerOptions.ConfigFilePath = configFileName;
        }
        return (options, errors);
    }

    internal static (TypeAcquisition options, List<Diagnostic>? errors) ConvertTypeAcquisitionFromJsonWorker(object? jsonOptions, RootedDirectoryPath basePath, RootedFilePath configFileName)
    {
        TypeAcquisition options = GetDefaultTypeAcquisition(configFileName);
        (_, List<Diagnostic>? errors) = ConvertOptionsFromJson(TypeAcquisitionDeclaration.ElementOptions!, jsonOptions, basePath, new TypeAcquisitionParser(options));
        return (options, errors);
    }

    internal static (ParsedTsconfig config, List<Diagnostic>? errors) ParseOwnConfigOfJson(
        OrderedMap<string, object?> json,
        IFS fs,
        RootedDirectoryPath basePath,
        RootedFilePath configFileName)
    {
        List<Diagnostic>? errors = null;
        if (json.Has("excludes"))
        {
            AppendError(ref errors, AstUtil.NewCompilerDiagnostic(Diagnostics.Unknown_option_excludes_Did_you_mean_exclude));
        }
        (ParsedCompilerOptions options, List<Diagnostic>? err) = ConvertCompilerOptionsFromJsonWorker(json.GetOrZero("compilerOptions"), basePath, configFileName);
        (TypeAcquisition typeAcquisition, List<Diagnostic>? err2) = ConvertTypeAcquisitionFromJsonWorker(json.GetOrZero("typeAcquisition"), basePath, configFileName);
        AppendErrors(ref errors, err);
        AppendErrors(ref errors, err2);
        (object? compileOnSave, bool hasCompileOnSave) = json.Get("compileOnSave");
        if (hasCompileOnSave)
        {
            (object? converted, List<Diagnostic>? compileOnSaveErrors) = ConvertJsonOption(CompileOnSaveCommandLineOption, compileOnSave, basePath, null, null, null);
            AppendErrors(ref errors, compileOnSaveErrors);
            json.Set("compileOnSave", converted);
        }
        RootedFilePath[]? extendedConfigPaths = null;
        object? extends = json.GetOrZero("extends");
        if (extends is not null && extends is not "")
        {
            (extendedConfigPaths, err) = GetExtendsConfigPathOrArray(extends, fs, basePath, configFileName, null, null, null);
            AppendErrors(ref errors, err);
        }
        var parsedConfig = new ParsedTsconfig
        {
            Raw = json,
            Options = options,
            TypeAcquisition = typeAcquisition,
            ExtendedConfigPaths = extendedConfigPaths,
            ContentMappersConfigFile = configFileName,
        };
        return (parsedConfig, errors);
    }

    internal static (TsConfigSourceFile file, List<Diagnostic> errors) ReadJsonConfigFile(RootedFilePath fileName, PathKey path, Func<RootedFilePath, (string contents, bool ok)> readFile)
    {
        List<Diagnostic> diagnostic = [];
        string text = TryReadFile(fileName, readFile, diagnostic);
        if (text != "")
        {
            return (new TsConfigSourceFile
            {
                SourceFile = ParserUtil.ParseSourceFile(new SourceFileParseOptions
                {
                    FileName = fileName,
                    PathKey = path,
                }, text, ScriptKind.JSON),
            }, diagnostic);
        }
        else
        {
            var factory = new NodeFactory();
            var file = new TsConfigSourceFile
            {
                SourceFile = factory.NewSourceFile(new SourceFileParseOptions { FileName = fileName, PathKey = path }, "", factory.NewNodeList([]), factory.NewToken(Kind.EndOfFile)).AsSourceFile(),
            };
            file.SourceFile.SetDiagnostics(diagnostic.ToArray());
            return (file, diagnostic);
        }
    }

    internal static (ParsedTsconfig? config, List<Diagnostic>? errors) GetExtendedConfig(
        TsConfigSourceFile? sourceFile,
        RootedFilePath extendedConfigFileName,
        IFS fs,
        PathKey[]? resolutionStack,
        ExtendedConfigCache? extendedConfigCache,
        ExtendsResult result)
    {
        List<Diagnostic>? errors = null;
        PathKey extendedConfigPath = fs.CaseSensitivity().PathKey(extendedConfigFileName.AsPath());

        ExtendedConfigCacheEntry cacheEntry;
        // Bypass the cache when we detect a cycle in the resolution stack.
        // The cache locks entries during parsing, and a cycle would cause the same goroutine
        // to re-lock the same entry, resulting in a deadlock. Let parseConfig handle the
        // circularity error via its own resolution stack check.
        if (extendedConfigCache is not null && Array.IndexOf(resolutionStack ?? [], extendedConfigPath) < 0)
        {
            cacheEntry = extendedConfigCache.GetExtendedConfig(extendedConfigFileName, extendedConfigPath, resolutionStack, fs);
        }
        else
        {
            cacheEntry = ParseExtendedConfig(extendedConfigFileName, extendedConfigPath, resolutionStack, fs, extendedConfigCache);
        }

        if (cacheEntry.Errors is not null && cacheEntry.Errors.Count > 0)
        {
            AppendErrors(ref errors, cacheEntry.Errors);
        }

        if (cacheEntry.ExtendedResult is not null)
        {
            if (sourceFile is not null)
            {
                result.ExtendedSourceFiles.Add(cacheEntry.ExtendedResult.SourceFile.FileName());
                foreach (RootedFilePath extendedSourceFile in AsSpan(cacheEntry.ExtendedResult.ExtendedSourceFiles))
                {
                    result.ExtendedSourceFiles.Add(extendedSourceFile);
                }
            }
        }
        return (cacheEntry.ExtendedConfig, errors);
    }

    /// <summary>Go: <c>ParseExtendedConfig</c>.</summary>
    public static ExtendedConfigCacheEntry ParseExtendedConfig(
        RootedFilePath fileName,
        PathKey path,
        PathKey[]? resolutionStack,
        IFS fs,
        ExtendedConfigCache? extendedConfigCache)
    {
        (TsConfigSourceFile extendedResult, List<Diagnostic> readErrors) = ReadJsonConfigFile(fileName, path, fs.ReadFile);
        var entry = new ExtendedConfigCacheEntry
        {
            ExtendedResult = extendedResult,
        };

        if (readErrors.Count > 0)
        {
            entry.Errors = readErrors;
            return entry;
        }

        Diagnostic[]? parseDiagnostics = extendedResult.SourceFile.Diagnostics();
        if (parseDiagnostics is not null && parseDiagnostics.Length > 0)
        {
            entry.Errors = [.. parseDiagnostics];
            return entry;
        }

        (entry.ExtendedConfig, entry.Errors) = ParseConfig(null, extendedResult, fs, fileName.Directory(), fileName, resolutionStack, extendedConfigCache);
        return entry;
    }

    /// <summary>
    /// Go: <c>parseConfig</c> — just extracts options/include/exclude/files out of a config file. It does not resolve
    /// the included files.
    /// </summary>
    internal static (ParsedTsconfig config, List<Diagnostic>? errors) ParseConfig(
        OrderedMap<string, object?>? json,
        TsConfigSourceFile? sourceFile,
        IFS fs,
        RootedDirectoryPath basePath,
        RootedFilePath configFileName,
        PathKey[]? resolutionStack,
        ExtendedConfigCache? extendedConfigCache)
    {
        CaseSensitivity caseSensitivity = fs.CaseSensitivity();
        PathKey resolvedPath = caseSensitivity.PathKey(basePath.AsPath());
        if (!configFileName.IsEmpty)
        {
            resolvedPath = caseSensitivity.PathKey(configFileName.AsPath());
        }
        List<Diagnostic>? errors = null;
        int resolvedIndex = Array.IndexOf(resolutionStack ?? [], resolvedPath);
        if (resolvedIndex >= 0)
        {
            ParsedTsconfig result;
            var cycle = new List<string>(resolutionStack!.Length - resolvedIndex + 1);
            for (int i = resolvedIndex; i < resolutionStack.Length; i++)
            {
                cycle.Add(resolutionStack[i].AsString());
            }
            cycle.Add(resolvedPath.AsString());
            AppendError(ref errors, AstUtil.NewCompilerDiagnostic(Diagnostics.Circularity_detected_while_resolving_configuration_Colon_0, string.Join(" -> ", cycle)));
            if (json is not null)
            {
                result = new ParsedTsconfig { Raw = json };
            }
            else
            {
                (object? rawResult, List<Diagnostic>? err) = ConvertToObject(sourceFile!.SourceFile);
                AppendErrors(ref errors, err);
                result = new ParsedTsconfig { Raw = rawResult };
            }
            return (result, errors);
        }

        ParsedTsconfig ownConfig;
        List<Diagnostic>? ownErr;
        if (json is not null)
        {
            (ownConfig, ownErr) = ParseOwnConfigOfJson(json, fs, basePath, configFileName);
        }
        else
        {
            (ownConfig, ownErr) = ParseOwnConfigOfJsonSourceFile(TsconfigToSourceFile(sourceFile)!, fs, basePath, configFileName);
        }
        AppendErrors(ref errors, ownErr);
        ownConfig.ContentMapperSourceFile = TsconfigToSourceFile(sourceFile);
        if (ownConfig.Options is not null && ownConfig.Options.CompilerOptions.Paths is not null)
        {
            // If we end up needing to resolve relative paths from 'paths' relative to
            // the config file location, we'll need to know where that config file was.
            // Since 'paths' can be inherited from an extended config in another directory,
            // we wouldn't know which directory to use unless we store it here.
            ownConfig.Options.CompilerOptions.PathsBasePath = basePath;
        }

        void ApplyExtendedConfig(ExtendsResult result, RootedFilePath extendedConfigPath)
        {
            (ParsedTsconfig? extendedConfig, List<Diagnostic>? extendedErrors) = GetExtendedConfig(sourceFile, extendedConfigPath, fs, resolutionStack, extendedConfigCache, result);
            AppendErrors(ref errors, extendedErrors);
            if (extendedConfig is not null && extendedConfig.Options is not null)
            {
                object? extendsRaw = extendedConfig.Raw;
                string relativeDifference = "";
                object?[]? RebaseExtendedSpecs(object?[]? specs)
                {
                    return CoreUtil.Map(specs, (object? value) =>
                    {
                        if (value is not string spec || StartsWithConfigDirTemplate(spec) || TsPathUtil.IsRootedDiskPath(spec))
                        {
                            return value;
                        }
                        if (relativeDifference == "")
                        {
                            relativeDifference = TsPathUtil.ConvertToRelativePath(extendedConfigPath.Directory().AsString(), basePath, caseSensitivity);
                        }
                        return TsPathUtil.CombinePaths(relativeDifference, spec);
                    });
                }
                void SetPropertyValue(string propertyName)
                {
                    if (ownConfig.Raw is OrderedMap<string, object?> ownRawMap && ownRawMap.Has(propertyName))
                    {
                        return;
                    }
                    if (propertyName == "include" || propertyName == "exclude" || propertyName == "files")
                    {
                        if (extendsRaw is OrderedMap<string, object?> rawMap && rawMap.Has(propertyName))
                        {
                            if (rawMap.GetOrZero(propertyName) is object?[] slice)
                            {
                                object?[]? value = RebaseExtendedSpecs(slice);
                                if (propertyName == "include")
                                {
                                    result.Include = value;
                                }
                                else if (propertyName == "exclude")
                                {
                                    result.Exclude = value;
                                }
                                else if (propertyName == "files")
                                {
                                    result.Files = value;
                                }
                            }
                        }
                    }
                }

                SetPropertyValue("include");
                SetPropertyValue("exclude");
                SetPropertyValue("files");
                if (extendsRaw is OrderedMap<string, object?> extendedRawMap && extendedRawMap.Has("contentMappers"))
                {
                    result.ContentMapperSourceFile = extendedConfig.ContentMapperSourceFile;
                    result.ContentMappers = extendedRawMap.GetOrZero("contentMappers") as object?[];
                    result.ContentMappersConfigFile = extendedConfig.ContentMappersConfigFile;
                    result.ContentMappers = CoreUtil.Map(result.ContentMappers, (object? value) =>
                    {
                        if (value is not OrderedMap<string, object?> mapper)
                        {
                            return value;
                        }
                        if (mapper.GetOrZero("include") is not object?[] include)
                        {
                            return value;
                        }
                        mapper = mapper.Clone()!;
                        mapper.Set("include", RebaseExtendedSpecs(include));
                        return mapper;
                    });
                }
                if (extendsRaw is OrderedMap<string, object?> extendedRawMap2 && extendedRawMap2.Has("compileOnSave"))
                {
                    if (extendedRawMap2.GetOrZero("compileOnSave") is bool compileOnSave)
                    {
                        result.CompileOnSave = compileOnSave;
                    }
                }
                MergeParsedCompilerOptions(result.Options, extendedConfig.Options, extendsRaw);
            }
        }

        if (ownConfig.ExtendedConfigPaths is not null && ownConfig.ExtendedConfigPaths.Length != 0)
        {
            // copy the resolution stack so it is never reused between branches in potential diamond-problem scenarios.
            resolutionStack = [.. resolutionStack ?? [], resolvedPath];
            var result = new ExtendsResult
            {
                Options = new ParsedCompilerOptions(new CompilerOptions(), new UnresolvedCompilerOptionPaths()),
            };
            foreach (RootedFilePath extendedConfigPath in ownConfig.ExtendedConfigPaths)
            {
                ApplyExtendedConfig(result, extendedConfigPath);
            }
            var ownRaw = (OrderedMap<string, object?>)ownConfig.Raw!;
            if (result.Include is not null)
            {
                ownRaw.Set("include", result.Include);
            }
            if (result.Exclude is not null)
            {
                ownRaw.Set("exclude", result.Exclude);
            }
            if (result.Files is not null)
            {
                ownRaw.Set("files", result.Files);
            }
            if (result.ContentMappers is not null && !ownRaw.Has("contentMappers"))
            {
                ownRaw.Set("contentMappers", result.ContentMappers);
                ownConfig.ContentMappersConfigFile = result.ContentMappersConfigFile;
                ownConfig.ContentMapperSourceFile = result.ContentMapperSourceFile;
            }
            if (result.CompileOnSave && !ownRaw.Has("compileOnSave"))
            {
                ownRaw.Set("compileOnSave", result.CompileOnSave);
            }
            if (sourceFile is not null)
            {
                // Go iterates the set in random order; the sorted insertion makes the result order-independent.
                foreach (RootedFilePath extendedSourceFile in result.ExtendedSourceFiles.Keys() ?? [])
                {
                    if (caseSensitivity.PathKey(extendedSourceFile.AsPath()) != resolvedPath)
                    {
                        CoreUtil.InsertSorted(sourceFile.ExtendedSourceFiles ??= [], extendedSourceFile, static (RootedFilePath a, RootedFilePath b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
                    }
                }
            }
            ownConfig.Options = MergeParsedCompilerOptions(result.Options, ownConfig.Options, ownConfig.Raw);
        }
        return (ownConfig, errors);
    }

    internal const string DefaultIncludeSpec = "**/*";

    internal static bool IsStringValue(object? value) => value is string;

    /// <summary>
    /// Go: <c>parseJsonConfigFileContentWorker</c> — parses the contents of a config file from json or json source file
    /// (tsconfig.json). json: The contents of the config file to parse; sourceFile: sourceFile corresponding to the
    /// Json; host: Instance of ParseConfigHost used to enumerate files in folder; basePath: A root directory to resolve
    /// relative path entries in the config file to. e.g. outDir; resolutionStack: Only present for
    /// backwards-compatibility. Should be empty.
    /// </summary>
    internal static ParsedCommandLine ParseJsonConfigFileContentWorker(
        OrderedMap<string, object?>? json,
        TsConfigSourceFile? sourceFile,
        ParseConfigHost host,
        RootedDirectoryPath basePath,
        CompilerOptions? existingOptions,
        OrderedMap<string, object?>? existingOptionsRaw,
        RootedFilePath configFileName,
        PathKey[]? resolutionStack,
        ExtendedConfigCache? extendedConfigCache)
    {
        IFS fs = host.FS();
        Debug.Assert((json is null && sourceFile is not null) || (json is not null && sourceFile is null));

        RootedDirectoryPath baseDirectory = basePath;
        RootedDirectoryPath basePathForFileNames;
        if (!configFileName.IsEmpty)
        {
            basePathForFileNames = configFileName.Directory();
        }
        else
        {
            basePathForFileNames = baseDirectory;
        }

        (ParsedTsconfig parsedConfig, List<Diagnostic>? errors) = ParseConfig(json, sourceFile, fs, baseDirectory, configFileName, resolutionStack, extendedConfigCache);
        // Go wraps a possibly nil existingOptions; mergeParsedCompilerOptions only reads it through mergeCompilerOptions,
        // which returns early for nil.
        MergeParsedCompilerOptions(parsedConfig.Options, new ParsedCompilerOptions(existingOptions!, null), existingOptionsRaw);
        HandleOptionConfigDirTemplateSubstitution(parsedConfig.Options, basePathForFileNames);
        OrderedMap<string, object?> rawConfig = ParseJsonToStringKey(parsedConfig.Raw);
        if (!configFileName.IsEmpty && parsedConfig.Options is not null)
        {
            parsedConfig.Options.CompilerOptions.ConfigFilePath = configFileName;
        }
        PropOfRaw GetPropFromRaw(string prop, Func<object?, bool> validateElement, string elementTypeName)
        {
            (object? value, bool exists) = rawConfig.Get(prop);
            if (exists && value is not null)
            {
                if (value is Array)
                {
                    object? result = rawConfig.GetOrZero(prop);
                    if (result is object?[] resultSlice)
                    {
                        if (sourceFile is null && !CoreUtil.Every<object?>(resultSlice, validateElement))
                        {
                            AppendError(ref errors, AstUtil.NewCompilerDiagnostic(Diagnostics.Compiler_option_0_requires_a_value_of_type_1, prop, elementTypeName));
                        }
                    }
                    // Go: result.([]any) — panics for any other slice type.
                    return new PropOfRaw { SliceValue = (object?[])result!, WrongValue = "" };
                }
                else if (sourceFile is null)
                {
                    AppendError(ref errors, AstUtil.NewCompilerDiagnostic(Diagnostics.Compiler_option_0_requires_a_value_of_type_1, prop, "Array"));
                    return new PropOfRaw { SliceValue = null, WrongValue = "not-array" };
                }
            }
            return new PropOfRaw { SliceValue = null, WrongValue = "no-prop" };
        }
        PropOfRaw referencesOfRaw = GetPropFromRaw("references", static (object? element) => element is OrderedMap<string, object?>, "object");
        PropOfRaw fileSpecs = GetPropFromRaw("files", IsStringValue, "string");
        if (fileSpecs.SliceValue is not null || fileSpecs.WrongValue == "")
        {
            bool hasZeroOrNoReferences = false;
            if (referencesOfRaw.WrongValue == "no-prop" || referencesOfRaw.WrongValue == "not-array" || (referencesOfRaw.SliceValue?.Length ?? 0) == 0)
            {
                hasZeroOrNoReferences = true;
            }
            object? hasExtends = rawConfig.GetOrZero("extends");
            if (fileSpecs.SliceValue is not null && fileSpecs.SliceValue.Length == 0 && hasZeroOrNoReferences && hasExtends is null)
            {
                if (sourceFile is not null)
                {
                    string fileName;
                    if (!configFileName.IsEmpty)
                    {
                        fileName = configFileName.AsString();
                    }
                    else
                    {
                        fileName = "tsconfig.json";
                    }
                    Message diagnosticMessage = Diagnostics.The_files_list_in_config_file_0_is_empty;
                    Node? nodeValue = ForEachTsConfigPropArray(sourceFile.SourceFile, "files", static (PropertyAssignment property) => property.Initializer);
                    AppendError(ref errors, CreateDiagnosticForNodeInSourceFile(sourceFile.SourceFile, nodeValue!, diagnosticMessage, fileName));
                }
                else
                {
                    AppendError(ref errors, AstUtil.NewCompilerDiagnostic(Diagnostics.The_files_list_in_config_file_0_is_empty, configFileName));
                }
            }
        }
        PropOfRaw includeSpecs = GetPropFromRaw("include", IsStringValue, "string");
        PropOfRaw excludeSpecs = GetPropFromRaw("exclude", IsStringValue, "string");
        bool isDefaultIncludeSpec = false;
        if (excludeSpecs.WrongValue == "no-prop" && parsedConfig.Options is not null)
        {
            RootedDirectoryPath outDir = parsedConfig.Options.CompilerOptions.OutDir;
            RootedDirectoryPath declarationDir = parsedConfig.Options.CompilerOptions.DeclarationDir;
            if (!outDir.IsEmpty || !declarationDir.IsEmpty)
            {
                List<object?>? values = null;
                if (!outDir.IsEmpty)
                {
                    (values ??= []).Add(outDir.AsString());
                }
                if (!declarationDir.IsEmpty)
                {
                    (values ??= []).Add(declarationDir.AsString());
                }
                excludeSpecs = new PropOfRaw { SliceValue = values?.ToArray(), WrongValue = "" };
            }
        }
        if (fileSpecs.SliceValue is null && includeSpecs.SliceValue is null)
        {
            includeSpecs = new PropOfRaw { SliceValue = [DefaultIncludeSpec], WrongValue = "" };
            isDefaultIncludeSpec = true;
        }
        PathPattern[]? validatedIncludeSpecs = null;
        PathPattern[]? validatedIncludeSpecsBeforeSubstitution = null;
        PathPattern[]? validatedExcludeSpecs = null;
        FileSpec[]? validatedFilesSpec = null;
        FileSpec[]? validatedFilesSpecBeforeSubstitution = null;
        // The exclude spec list is converted into a regular expression, which allows us to quickly
        // test whether a file or directory should be excluded before recursively traversing the
        // file system.
        if (includeSpecs.SliceValue is not null)
        {
            List<Diagnostic>? err;
            (validatedIncludeSpecsBeforeSubstitution, err) = ValidateSpecs(includeSpecs.SliceValue, true /*disallowTrailingRecursion*/, basePathForFileNames, TsconfigToSourceFile(sourceFile), "include");
            AppendErrors(ref errors, err);
            if ((validatedIncludeSpecs = GetSubstitutedStringArrayWithConfigDirTemplate(validatedIncludeSpecsBeforeSubstitution, basePathForFileNames)) is null)
            {
                validatedIncludeSpecs = validatedIncludeSpecsBeforeSubstitution;
            }
        }
        if (excludeSpecs.SliceValue is not null)
        {
            List<Diagnostic>? err;
            (validatedExcludeSpecs, err) = ValidateSpecs(excludeSpecs.SliceValue, false /*disallowTrailingRecursion*/, basePathForFileNames, TsconfigToSourceFile(sourceFile), "exclude");
            AppendErrors(ref errors, err);
            if (GetSubstitutedStringArrayWithConfigDirTemplate(validatedExcludeSpecs, basePathForFileNames) is { } validatedExcludeSpecsWithSubstitution)
            {
                validatedExcludeSpecs = validatedExcludeSpecsWithSubstitution;
            }
        }
        if (fileSpecs.SliceValue is not null)
        {
            List<FileSpec>? beforeSubstitution = null;
            object?[]? stringFileSpecs = CoreUtil.Filter(fileSpecs.SliceValue, IsStringValue);
            foreach (object? specValue in stringFileSpecs.AsSpan())
            {
                if (specValue is string spec)
                {
                    if (IsNetworkPathValue(spec, basePathForFileNames))
                    {
                        AppendError(ref errors, CreateDiagnosticForSpec(TsconfigToSourceFile(sourceFile), "files", Diagnostics.Network_path_0_is_not_supported, spec));
                        continue;
                    }
                    (beforeSubstitution ??= []).Add(TsPathUtil.ToFileSpec(spec));
                }
            }
            validatedFilesSpecBeforeSubstitution = beforeSubstitution?.ToArray();
            if ((validatedFilesSpec = GetSubstitutedStringArrayWithConfigDirTemplate(validatedFilesSpecBeforeSubstitution, basePathForFileNames)) is null)
            {
                validatedFilesSpec = validatedFilesSpecBeforeSubstitution;
            }
        }
        CaseSensitivity caseSensitivity = fs.CaseSensitivity();
        int validatedFilesSpecLength = validatedFilesSpec?.Length ?? 0;
        var validatedFileNames = new RootedFilePath[validatedFilesSpecLength];
        var fileSpecByPath = new Dictionary<PathKey, FileSpec>(validatedFilesSpecLength);
        for (int i = 0; i < validatedFilesSpecLength; i++)
        {
            FileSpec spec = validatedFilesSpec![i];
            RootedFilePath fileName;
            if (spec.IsEmpty)
            {
                fileName = TsPathUtil.RootedFilePathFromPath(basePathForFileNames.AsPath());
            }
            else
            {
                fileName = TsPathUtil.ToRootedFilePath(spec.AsString(), basePathForFileNames);
            }
            validatedFileNames[i] = fileName;
            PathKey path = caseSensitivity.PathKey(fileName.AsPath());
            fileSpecByPath.TryAdd(path, validatedFilesSpecBeforeSubstitution![i]);
        }
        var configFileSpecs = new ConfigFileSpecs
        {
            FilesSpecs = fileSpecs.SliceValue,
            IncludeSpecs = includeSpecs.SliceValue,
            ExcludeSpecs = excludeSpecs.SliceValue,
            ValidatedFilesSpec = validatedFilesSpec,
            ValidatedFileNames = validatedFileNames,
            FileSpecByPath = fileSpecByPath,
            ValidatedIncludeSpecs = validatedIncludeSpecs,
            ValidatedExcludeSpecs = validatedExcludeSpecs,
            ValidatedFilesSpecBeforeSubstitution = validatedFilesSpecBeforeSubstitution,
            ValidatedIncludeSpecsBeforeSubstitution = validatedIncludeSpecsBeforeSubstitution,
            IsDefaultIncludeSpec = isDefaultIncludeSpec,
        };

        if (sourceFile is not null)
        {
            sourceFile.ConfigFileSpecs = configFileSpecs;
        }

        SourceFile? contentMapperSourceFile = parsedConfig.ContentMapperSourceFile;
        List<Mapper>? contentMappers = null;
        var contentMapperIndices = new Dictionary<Mapper, int>(ReferenceEqualityComparer.Instance);
        RootedFilePath containingFile = parsedConfig.ContentMappersConfigFile;
        if (containingFile.IsEmpty)
        {
            containingFile = configFileName;
            if (containingFile.IsEmpty)
            {
                containingFile = basePathForFileNames.ResolveFile("tsconfig.json");
            }
        }
        PropOfRaw contentMappersOfRaw = GetPropFromRaw("contentMappers", static (object? element) => element is OrderedMap<string, object?>, "object");
        object?[] contentMapperElements = contentMappersOfRaw.SliceValue ?? [];
        for (int i = 0; i < contentMapperElements.Length; i++)
        {
            object? element = contentMapperElements[i];
            (Mapper? mapper, List<Diagnostic>? mapperErrors) = ParseContentMapper(element);
            foreach (Diagnostic mapperError in AsSpan(mapperErrors))
            {
                AppendError(ref errors, SetContentMapperDiagnosticLocation(mapperError, contentMapperSourceFile, GetContentMapperSyntax(contentMapperSourceFile, i, "")));
            }
            if (mapper is not null)
            {
                var rawMapper = (OrderedMap<string, object?>)element!;
                (Manifest manifest, RootedDirectoryPath packageDirectory, Diagnostic? diagnostic) = ResolveContentMapperManifest(host, containingFile, mapper.Package);
                mapper.PackageDirectory = packageDirectory;
                if (diagnostic is not null)
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(diagnostic, contentMapperSourceFile, GetContentMapperSyntax(contentMapperSourceFile, i, "package")));
                }
                else
                {
                    mapper.Manifest = manifest;
                    if (mapper.Extensions is null)
                    {
                        mapper.Extensions = (string[]?)manifest.DefaultExtensions?.Clone();
                        if (mapper.Extensions is null)
                        {
                            AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(
                                Diagnostics.Content_mapper_0_must_specify_extensions_in_tsconfig_or_its_package_manifest, mapper.Package
                            ), contentMapperSourceFile, GetContentMapperSyntax(contentMapperSourceFile, i, "package")));
                            continue;
                        }
                    }
                    if (!rawMapper.Has("outputExtensions"))
                    {
                        mapper.Definition.OutputExtensions = manifest.DefaultOutputExtensions is null
                            ? null
                            : new Dictionary<string, string>(manifest.DefaultOutputExtensions, StringComparer.Ordinal);
                    }
                }
                foreach (string spec in mapper.Include.AsSpan())
                {
                    if (SpecToDiagnostic(spec, true, basePathForFileNames) is { } specDiagnostic)
                    {
                        AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(specDiagnostic, spec), contentMapperSourceFile, GetContentMapperSyntax(contentMapperSourceFile, i, "include")));
                    }
                }
                if (GetSubstitutedStringArrayWithConfigDirTemplate(mapper.Include, basePathForFileNames) is { } substituted)
                {
                    mapper.Include = substituted;
                }
                (contentMappers ??= []).Add(mapper);
                contentMapperIndices[mapper] = i;
            }
        }
        int totalContentMapperExtensions = 0;
        foreach (Mapper mapper in AsSpan(contentMappers))
        {
            totalContentMapperExtensions += mapper.Definition.Extensions?.Length ?? 0;
        }
        var seenContentMapperExtensions = new HashSet<string>(totalContentMapperExtensions, StringComparer.Ordinal);
        var contentMapperExtensions = new List<string>(totalContentMapperExtensions);
        string CanonicalExtension(string extension) => fs.CaseSensitivity().Canonicalize(extension);
        foreach (Mapper mapper in AsSpan(contentMappers))
        {
            int index = contentMapperIndices[mapper];
            var rawMapper = (OrderedMap<string, object?>)contentMappersOfRaw.SliceValue![index]!;
            var validExtensions = new List<string>(mapper.Definition.Extensions?.Length ?? 0);
            var seenMapperExtensions = new HashSet<string>(mapper.Definition.Extensions?.Length ?? 0, StringComparer.Ordinal);
            foreach (string ext in mapper.Definition.Extensions.AsSpan())
            {
                Node? extNode = GetContentMapperExtensionSyntax(contentMapperSourceFile, index, ext);
                if (!rawMapper.Has("extensions"))
                {
                    extNode = GetContentMapperSyntax(contentMapperSourceFile, index, "package");
                }
                string canonicalExt = CanonicalExtension(ext);
                if (!ext.StartsWith('.'))
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_file_extension_0_must_begin_with_a, ext), contentMapperSourceFile, extNode));
                }
                else if (ext.AsSpan().IndexOfAny('/', '\\') >= 0)
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators, ext), contentMapperSourceFile, extNode));
                }
                else if (ContentMapperUtil.HasReservedSourceExtension(ext))
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_file_extension_0_cannot_be_registered_because_it_ends_in_a_built_in_extension, ext), contentMapperSourceFile, extNode));
                }
                else
                {
                    bool seenByMapper = seenMapperExtensions.Contains(canonicalExt);
                    bool seenByFallback = seenContentMapperExtensions.Contains(canonicalExt);
                    if (seenByMapper || seenByFallback && mapper.Include is null)
                    {
                        AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_file_extension_0_is_registered_by_more_than_one_content_mapper, ext), contentMapperSourceFile, extNode));
                    }
                    else
                    {
                        seenMapperExtensions.Add(canonicalExt);
                        if (mapper.Include is null)
                        {
                            seenContentMapperExtensions.Add(canonicalExt);
                        }
                        contentMapperExtensions.Add(ext);
                        validExtensions.Add(ext);
                    }
                }
            }
            mapper.Definition.Extensions = validExtensions.ToArray();
            List<string> sortedSourceExtensions = mapper.Definition.OutputExtensions is null ? [] : new List<string>(mapper.Definition.OutputExtensions.Keys);
            GoSort.SortFunc(sortedSourceExtensions, StringUtil.CompareCodePoints);
            foreach (string sourceExtension in sortedSourceExtensions)
            {
                string outputExtension = mapper.Definition.OutputExtensions![sourceExtension];
                Node? outputExtensionsNode = GetContentMapperSyntax(contentMapperSourceFile, index, "outputExtensions");
                if (sourceExtension.AsSpan().IndexOfAny('/', '\\') >= 0)
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators, sourceExtension), contentMapperSourceFile, outputExtensionsNode));
                }
                else if (!ContentMapperUtil.IsValidExtension(sourceExtension))
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_output_extension_0_must_be_non_empty_and_begin_with_a, sourceExtension), contentMapperSourceFile, outputExtensionsNode));
                }
                if (outputExtension.AsSpan().IndexOfAny('/', '\\') >= 0)
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators, outputExtension), contentMapperSourceFile, outputExtensionsNode));
                }
                else if (!ContentMapperUtil.IsValidExtension(outputExtension))
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_output_extension_0_must_be_non_empty_and_begin_with_a, outputExtension), contentMapperSourceFile, outputExtensionsNode));
                }
                if (rawMapper.Has("outputExtensions") && !CoreUtil.Some<string>(validExtensions, (string extension) =>
                    CanonicalExtension(extension) == CanonicalExtension(sourceExtension)))
                {
                    AppendError(ref errors, SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_output_extension_mapping_source_0_is_not_registered_by_this_content_mapper, sourceExtension), contentMapperSourceFile, outputExtensionsNode));
                }
            }
        }
        string[]? contentMapperExtensionsArray = contentMapperExtensions.ToArray();
        if (contentMappers is not null && contentMappers.Count > 0)
        {
            var resolvedContentMappers = new List<Mapper>(contentMappers.Count);
            foreach (Mapper mapper in contentMappers)
            {
                if (mapper.Name == "")
                {
                    // Manifest resolution failed.
                    continue;
                }
                foreach (string sourceExtension in mapper.Definition.Extensions.AsSpan())
                {
                    (string outputExtension, bool ok) = GetContentMapperOutputExtension(mapper.Definition.OutputExtensions, sourceExtension, fs.CaseSensitivity().IsCaseInsensitive());
                    bool identity = sourceExtension == outputExtension || fs.CaseSensitivity().IsCaseInsensitive() && StringUtil.EqualFold(sourceExtension, outputExtension);
                    if (ok && !identity && !parsedConfig.Options!.CompilerOptions.RewriteRelativeImportExtensions.IsTrue())
                    {
                        AppendError(ref errors, SetContentMapperDiagnosticLocation(
                            AstUtil.NewCompilerDiagnostic(Diagnostics.Content_mapper_output_extension_mapping_from_0_to_1_requires_rewriteRelativeImportExtensions_to_be_enabled, sourceExtension, outputExtension),
                            contentMapperSourceFile,
                            GetContentMapperSyntax(contentMapperSourceFile, contentMapperIndices[mapper], "")));
                    }
                }
                resolvedContentMappers.Add(mapper);
            }
            contentMappers = resolvedContentMappers;
            contentMapperExtensionsArray = CoreUtil.FlatMap<Mapper, string>(AsSpan(contentMappers), static (Mapper mapper) => mapper.Definition.Extensions)?.ToArray();
        }
        var extensionOutputs = new List<(string extension, string output, Mapper mapper, bool mapped)>();
        foreach (Mapper mapper in AsSpan(contentMappers))
        {
            foreach (string extension in mapper.Extensions.AsSpan())
            {
                (string output, bool ok) = GetContentMapperOutputExtension(mapper.Definition.OutputExtensions, extension, fs.CaseSensitivity().IsCaseInsensitive());
                if (!ok)
                {
                    output = extension;
                }
                extensionOutputs.Add((CanonicalExtension(extension), CanonicalExtension(output), mapper, ok));
            }
        }
        for (int i = 0; i < extensionOutputs.Count; i++)
        {
            (string extension, string output, Mapper mapper, bool mapped) extension = extensionOutputs[i];
            for (int j = i + 1; j < extensionOutputs.Count; j++)
            {
                (string extension, string output, Mapper mapper, bool mapped) other = extensionOutputs[j];
                if (ReferenceEquals(extension.mapper, other.mapper))
                {
                    continue;
                }
                var (longer, shorter) = (extension, other);
                // UTF16: Go compares byte lengths; the swap only decides which can end with the other, and a proper
                // suffix is shorter in either encoding, so the outcome is the same.
                if (longer.extension.Length < shorter.extension.Length)
                {
                    (longer, shorter) = (shorter, longer);
                }
                if (!longer.extension.EndsWith(shorter.extension, StringComparison.Ordinal) || longer.mapper.Include is null && shorter.mapper.Include is null)
                {
                    continue;
                }
                // A runtime rewrite cannot select an include filter. Compare resulting names:
                // .part.vue -> .js and .vue -> .js remove different amounts of the source name.
                if (longer.output != TrimSuffix(longer.extension, shorter.extension) + shorter.output)
                {
                    Message message = Diagnostics.Content_mapper_0_is_also_registered_for_the_extension_1_but_has_a_conflicting_outputExtensions_mapping_Each_registration_for_this_extension_must_produce_the_same_output_file_name;
                    if (!extension.mapped)
                    {
                        message = Diagnostics.Content_mapper_0_is_also_registered_for_the_extension_1_but_has_no_outputExtensions_mapping_Each_registration_for_this_extension_must_produce_the_same_output_file_name;
                    }
                    int index = contentMapperIndices[extension.mapper];
                    var rawMapper = (OrderedMap<string, object?>)contentMappersOfRaw.SliceValue![index]!;
                    Message relatedMessage = Diagnostics.The_conflicting_mapper_registration_is_declared_here;
                    if (extension.mapped && !rawMapper.Has("outputExtensions"))
                    {
                        relatedMessage = Diagnostics.The_conflicting_mapper_registration_is_declared_here_Its_outputExtensions_setting_is_inherited_from_the_mapper_s_package_json;
                    }
                    Diagnostic diagnostic = SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(
                        message, extension.mapper.Package, extension.extension
                    ), contentMapperSourceFile, GetContentMapperSyntax(contentMapperSourceFile, contentMapperIndices[other.mapper], ""));
                    diagnostic.AddRelatedInfo(SetContentMapperDiagnosticLocation(AstUtil.NewCompilerDiagnostic(
                        relatedMessage
                    ), contentMapperSourceFile, GetContentMapperSyntax(contentMapperSourceFile, index, "")));
                    AppendError(ref errors, diagnostic);
                }
            }
        }

        contentMapperExtensionsArray = CoreUtil.Deduplicate(contentMapperExtensionsArray);
        Mapper[]? contentMappersArray = contentMappers?.ToArray();
        FileMatcher mapperMatcher = ContentMapperUtil.NewFileMatcher(contentMappersArray, basePathForFileNames, fs.CaseSensitivity());
        (RootedFilePath[] fileNames, int literalFileNamesLen) GetFileNames(RootedDirectoryPath basePath)
        {
            ParsedCompilerOptions parsedConfigOptions = parsedConfig.Options!;
            (RootedFilePath[] fileNames, int literalFileNamesLen) = GetFileNamesFromConfigSpecs(configFileSpecs, basePath, parsedConfigOptions.CompilerOptions, fs, contentMapperExtensionsArray, mapperMatcher);
            if (ShouldReportNoInputFiles(fileNames, CanJsonReportNoInputFiles(rawConfig), resolutionStack))
            {
                object includeSpecs = (object?)configFileSpecs.IncludeSpecs ?? Array.Empty<string>();
                object excludeSpecs = (object?)configFileSpecs.ExcludeSpecs ?? Array.Empty<string>();
                (string includeJson, Exception? includeErr) = CoreUtil.StringifyJson(includeSpecs, "", "");
                (string excludeJson, Exception? excludeErr) = CoreUtil.StringifyJson(excludeSpecs, "", "");
                AppendError(ref errors, AstUtil.NewCompilerDiagnostic(Diagnostics.No_inputs_were_found_in_config_file_0_Specified_include_paths_were_1_and_exclude_paths_were_2, configFileName, CoreUtil.Must(includeJson, includeErr), CoreUtil.Must(excludeJson, excludeErr)));
            }
            return (fileNames, literalFileNamesLen);
        }

        ProjectReference[]? GetProjectReferences(RootedDirectoryPath basePath)
        {
            List<ProjectReference>? projectReferences = null;
            PropOfRaw newReferencesOfRaw = GetPropFromRaw("references", static (object? element) => element is OrderedMap<string, object?>, "object");
            if (newReferencesOfRaw.SliceValue is not null)
            {
                projectReferences = [];
                for (int index = 0; index < newReferencesOfRaw.SliceValue.Length; index++)
                {
                    object? reference = newReferencesOfRaw.SliceValue[index];
                    ProjectReferenceParseResult? @ref = ParseProjectReference(reference);
                    if (@ref is null)
                    {
                        continue;
                    }
                    if (!@ref.HasPath || !@ref.PathValid)
                    {
                        AppendError(ref errors, CreateDiagnosticAtProjectReferenceProperty(sourceFile, index, "path", Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "reference.path", "string"));
                        continue;
                    }
                    if (@ref.Path == "")
                    {
                        AppendError(ref errors, CreateDiagnosticAtProjectReferenceProperty(sourceFile, index, "path", Diagnostics.Compiler_option_0_cannot_be_given_an_empty_string, "reference.path"));
                        continue;
                    }
                    if (IsNetworkPathValue(@ref.Path, basePath))
                    {
                        AppendError(ref errors, CreateDiagnosticAtProjectReferenceProperty(sourceFile, index, "path", Diagnostics.Network_path_0_is_not_supported, @ref.Path));
                        continue;
                    }
                    if (@ref.HasCircular && !@ref.CircularValid)
                    {
                        AppendError(ref errors, CreateDiagnosticAtProjectReferenceProperty(sourceFile, index, "circular", Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "reference.circular", "boolean"));
                    }
                    projectReferences.Add(new ProjectReference
                    {
                        Path = TsPathUtil.ToRootedPath(@ref.Path, basePath),
                        OriginalPath = @ref.Path,
                        Circular = @ref.Circular,
                    });
                }
            }
            return projectReferences?.ToArray();
        }

        (RootedFilePath[] fileNames, int literalFileNamesLen) = GetFileNames(basePathForFileNames);
        bool? compileOnSave = false;
        if (parsedConfig.Raw is OrderedMap<string, object?> raw)
        {
            if (raw.GetOrZero("compileOnSave") is bool value)
            {
                compileOnSave = value;
            }
        }
        // Go evaluates the composite literal in order: ProjectReferences (which may append errors) before Errors.
        var parsedOptions = new ParsedOptions
        {
            CompilerOptions = parsedConfig.Options!.CompilerOptions,
            TypeAcquisition = parsedConfig.TypeAcquisition,
            FileNames = fileNames,
            ProjectReferences = GetProjectReferences(basePathForFileNames),
            ContentMappers = contentMappersArray,
        };
        return new ParsedCommandLine
        {
            ParsedConfig = parsedOptions,
            ConfigFile = sourceFile,
            Raw = parsedConfig.Raw,
            Errors = errors ?? [],
            CompileOnSave = compileOnSave,

            ConfigFileSpecsField = configFileSpecs,
            BaseDirectoryField = basePathForFileNames,
            CaseSensitivityField = fs.CaseSensitivity(),
            LiteralFileNamesLen = literalFileNamesLen,
        };
    }

    /// <summary>Go: <c>strings.TrimSuffix</c>.</summary>
    private static string TrimSuffix(string s, string suffix) =>
        s.EndsWith(suffix, StringComparison.Ordinal) ? s[..^suffix.Length] : s;

    internal static bool CanJsonReportNoInputFiles(OrderedMap<string, object?> rawConfig)
    {
        bool filesExists = rawConfig.Has("files");
        bool referencesExists = rawConfig.Has("references");
        return !filesExists && !referencesExists;
    }

    internal static bool ShouldReportNoInputFiles(RootedFilePath[] fileNames, bool canJsonReportNoInputFiles, PathKey[]? resolutionStack) =>
        fileNames.Length == 0 && canJsonReportNoInputFiles && (resolutionStack?.Length ?? 0) == 0;

    internal static Diagnostic CreateDiagnosticForSpec(SourceFile? jsonSourceFile, string specKey, Message message, string spec)
    {
        StringLiteral? element = GetTsConfigPropArrayElementValue(jsonSourceFile, specKey, spec);
        Node? node = null;
        if (element is not null)
        {
            node = element;
        }
        return CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(jsonSourceFile, node, message, spec);
    }

    internal static (PathPattern[]? specs, List<Diagnostic>? errors) ValidateSpecs(object?[] specs, bool disallowTrailingRecursion, RootedDirectoryPath basePath, SourceFile? jsonSourceFile, string specKey)
    {
        List<Diagnostic>? errors = null;
        List<PathPattern>? finalSpecs = null;
        foreach (object? value in specs)
        {
            if (value is not string spec)
            {
                continue;
            }
            Message? diag = SpecToDiagnostic(spec, disallowTrailingRecursion, basePath);
            if (diag is not null)
            {
                AppendError(ref errors, CreateDiagnosticForSpec(jsonSourceFile, specKey, diag, spec));
            }
            else
            {
                (finalSpecs ??= []).Add(TsPathUtil.ToPathPattern(spec));
            }
        }
        return (finalSpecs?.ToArray(), errors);
    }

    internal static Message? SpecToDiagnostic(string spec, bool disallowTrailingRecursion, RootedDirectoryPath basePath)
    {
        // `?` is a wildcard in specs, so only UNC and device roots can name a
        // network path; a `/??/` spec matches local directories.
        if (TsPathUtil.GetNormalizedAbsolutePath(spec, basePath).StartsWith("//", StringComparison.Ordinal))
        {
            return Diagnostics.Network_path_0_is_not_supported;
        }
        if (disallowTrailingRecursion && InvalidTrailingRecursion(spec))
        {
            return Diagnostics.File_specification_cannot_end_in_a_recursive_directory_wildcard_Asterisk_Asterisk_Colon_0;
        }
        if (InvalidDotDotAfterRecursiveWildcard(spec))
        {
            return Diagnostics.File_specification_cannot_contain_a_parent_directory_that_appears_after_a_recursive_directory_wildcard_Asterisk_Asterisk_Colon_0;
        }
        return null;
    }

    internal static bool InvalidTrailingRecursion(string spec)
    {
        // Matches **, /**, **/, and /**/, but not a**b.
        // Strip optional trailing slash, then check if it ends with /** or is just **
        string s = TrimSuffix(spec, "/");
        return s == "**" || s.EndsWith("/**", StringComparison.Ordinal);
    }

    internal static bool InvalidDotDotAfterRecursiveWildcard(string s)
    {
        // We used to use the regex /(^|\/)\*\*\/(.*\/)?\.\.($|\/)/ to check for this case, but
        // in v8, that has polynomial performance because the recursive wildcard match - **/ -
        // can be matched in many arbitrary positions when multiple are present, resulting
        // in bad backtracking (and we don't care which is matched - just that some /.. segment
        // comes after some **/ segment).
        int wildcardIndex;
        if (s.StartsWith("**/", StringComparison.Ordinal))
        {
            wildcardIndex = 0;
        }
        else
        {
            wildcardIndex = s.IndexOf("/**/", StringComparison.Ordinal);
        }
        if (wildcardIndex == -1)
        {
            return false;
        }
        int lastDotIndex;
        if (s.EndsWith("/..", StringComparison.Ordinal))
        {
            lastDotIndex = s.Length;
        }
        else
        {
            lastDotIndex = s.LastIndexOf("/../", StringComparison.Ordinal);
        }
        return lastDotIndex > wildcardIndex;
    }

    /// <summary>Go: <c>GetTsConfigPropArrayElementValue</c>.</summary>
    public static StringLiteral? GetTsConfigPropArrayElementValue(SourceFile? tsConfigSourceFile, string propKey, string elementValue)
    {
        Func<PropertyAssignment, Node?> callback = GetCallbackForFindingPropertyAssignmentByValue(elementValue);
        return ForEachTsConfigPropArray(tsConfigSourceFile, propKey, (PropertyAssignment property) =>
        {
            if (callback(property) is { } value)
            {
                return value.AsStringLiteral();
            }
            return null;
        });
    }

    /// <summary>Go: <c>ForEachTsConfigPropArray</c>.</summary>
    public static T? ForEachTsConfigPropArray<T>(SourceFile? tsConfigSourceFile, string propKey, Func<PropertyAssignment, T?> callback)
        where T : class
    {
        if (tsConfigSourceFile is not null)
        {
            return ForEachPropertyAssignment(GetTsConfigObjectLiteralExpression(tsConfigSourceFile), propKey, callback);
        }
        return null;
    }

    /// <summary>Go: <c>CreateDiagnosticAtReferenceSyntax</c>.</summary>
    public static Diagnostic? CreateDiagnosticAtReferenceSyntax(ParsedCommandLine config, int index, Message message, params object[] args)
    {
        if (config.ConfigFile is null)
        {
            return null;
        }
        return ForEachTsConfigPropArray(config.ConfigFile.SourceFile, "references", (PropertyAssignment property) =>
        {
            if (AstUtil.IsArrayLiteralExpression(property.Initializer))
            {
                Node[] value = property.Initializer.Elements();
                if (value.Length > index)
                {
                    return CreateDiagnosticForNodeInSourceFile(config.ConfigFile.SourceFile, value[index], message, args);
                }
            }
            return null;
        });
    }

    internal static Diagnostic CreateDiagnosticAtProjectReferenceProperty(TsConfigSourceFile? sourceFile, int index, string propertyName, Message message, params object[] args)
    {
        Node? node = null;
        if (sourceFile is not null)
        {
            node = ForEachTsConfigPropArray(sourceFile.SourceFile, "references", (PropertyAssignment property) =>
            {
                if (AstUtil.IsArrayLiteralExpression(property.Initializer))
                {
                    Node[] elements = property.Initializer.Elements();
                    if (elements.Length > index && AstUtil.IsObjectLiteralExpression(elements[index]))
                    {
                        if (ForEachPropertyAssignment(elements[index].AsObjectLiteralExpression(), propertyName, static (PropertyAssignment property) =>
                            property.Initializer) is { } propertyNode)
                        {
                            return propertyNode;
                        }
                        return elements[index];
                    }
                }
                return null;
            });
        }
        return CreateDiagnosticForNodeInSourceFileOrCompilerDiagnostic(TsconfigToSourceFile(sourceFile), node, message, args);
    }

    /// <summary>Go: <c>GetCallbackForFindingPropertyAssignmentByValue</c>.</summary>
    public static Func<PropertyAssignment, Node?> GetCallbackForFindingPropertyAssignmentByValue(string value)
    {
        return (PropertyAssignment property) =>
        {
            if (AstUtil.IsArrayLiteralExpression(property.Initializer))
            {
                return CoreUtil.Find<Node>(property.Initializer.Elements(), (Node element) =>
                    AstUtil.IsStringLiteral(element) && element.Text() == value);
            }
            return null;
        };
    }

    /// <summary>Go: <c>GetOptionsSyntaxByArrayElementValue</c>.</summary>
    public static Node? GetOptionsSyntaxByArrayElementValue(ObjectLiteralExpression? objectLiteral, string propKey, string elementValue) =>
        ForEachPropertyAssignment(objectLiteral, propKey, GetCallbackForFindingPropertyAssignmentByValue(elementValue));

    /// <summary>
    /// Go: <c>getContentMapperSyntax</c> — returns the tsconfig JSON node to attribute a diagnostic about the content
    /// mapper at index to: the value of subKey within that mapper's object (when subKey is non-empty), falling back to
    /// the mapper element, then to the "contentMappers" array. An index outside the array (e.g. -1) yields the array
    /// itself. Returns nil when there is no source file (JSON API).
    /// </summary>
    internal static Node? GetContentMapperSyntax(SourceFile? sourceFile, int index, string subKey)
    {
        if (sourceFile is null)
        {
            return null;
        }
        return ForEachTsConfigPropArray(sourceFile, "contentMappers", (PropertyAssignment property) =>
        {
            if (!AstUtil.IsArrayLiteralExpression(property.Initializer))
            {
                return property.Initializer;
            }
            Node[] elements = property.Initializer.Elements();
            if (index < 0 || index >= elements.Length)
            {
                return property.Initializer;
            }
            Node element = elements[index];
            if (subKey != "" && AstUtil.IsObjectLiteralExpression(element))
            {
                if (ForEachPropertyAssignment(element.AsObjectLiteralExpression(), subKey, static (PropertyAssignment property) =>
                    property.Initializer) is { } node)
                {
                    return node;
                }
            }
            return element;
        });
    }

    /// <summary>Go: <c>slices.Index(mappers, mapper)</c> (pointer equality).</summary>
    private static int IndexOfMapper(Mapper[]? mappers, Mapper mapper)
    {
        ReadOnlySpan<Mapper> span = mappers;
        for (int i = 0; i < span.Length; i++)
        {
            if (ReferenceEquals(span[i], mapper))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// Go: <c>GetContentMapperDiagnosticLocation</c> — returns the location of the contentMappers key in config's own
    /// tsconfig, or nil when config does not declare mapper.
    /// </summary>
    public static (SourceFile? file, TextRange range) GetContentMapperDiagnosticLocation(ParsedCommandLine? config, Mapper mapper)
    {
        if (config is null || config.ConfigFile is null)
        {
            return (null, CoreUtil.UndefinedTextRange());
        }
        int index = IndexOfMapper(config.ContentMappers(), mapper);
        if (index < 0)
        {
            return (null, CoreUtil.UndefinedTextRange());
        }
        SourceFile file = config.ConfigFile.SourceFile;
        Node? node = ForEachTsConfigPropArray(file, "contentMappers", static (PropertyAssignment property) =>
            property.Name());
        if (node is null)
        {
            return (null, CoreUtil.UndefinedTextRange());
        }
        return (file, CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(file.Text(), node.Pos()), node.End()));
    }

    /// <summary>Go: <c>GetContentMapperOptionDiagnosticLocation</c>.</summary>
    public static (SourceFile? file, TextRange range) GetContentMapperOptionDiagnosticLocation(ParsedCommandLine? config, Mapper mapper, ReadOnlySpan<OptionPathSegment> path)
    {
        if (config is null || config.ConfigFile is null)
        {
            return (null, CoreUtil.UndefinedTextRange());
        }
        int index = IndexOfMapper(config.ContentMappers(), mapper);
        Node? mapperNode = GetContentMapperSyntax(config.ConfigFile.SourceFile, index, "");
        Node? node = GetContentMapperSyntax(config.ConfigFile.SourceFile, index, "options");
        node ??= mapperNode;
        // An entry inherited through "extends" has no syntax in this config file, so its diagnostic has
        // no location, like other program-time config errors.
        if (node is null)
        {
            return (null, CoreUtil.UndefinedTextRange());
        }
        foreach (OptionPathSegment segment in path)
        {
            Node? next = null;
            if (segment.IsIndex && AstUtil.IsArrayLiteralExpression(node))
            {
                Node[] elements = node.Elements();
                if (segment.Index < elements.Length)
                {
                    next = elements[segment.Index];
                }
            }
            else if (!segment.IsIndex && AstUtil.IsObjectLiteralExpression(node))
            {
                next = ForEachPropertyAssignment(node.AsObjectLiteralExpression(), segment.Property, static (PropertyAssignment property) =>
                    property.Initializer);
            }
            if (next is null)
            {
                break;
            }
            node = next;
        }
        SourceFile file = config.ConfigFile.SourceFile;
        return (file, CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(file.Text(), node.Pos()), node.End()));
    }

    /// <summary>
    /// Go: <c>getContentMapperExtensionSyntax</c> — returns the node for a specific extension string within the content
    /// mapper at index, falling back to the "extensions" array or the mapper element.
    /// </summary>
    internal static Node? GetContentMapperExtensionSyntax(SourceFile? sourceFile, int index, string ext)
    {
        Node? node = GetContentMapperSyntax(sourceFile, index, "extensions");
        if (node is not null && AstUtil.IsArrayLiteralExpression(node))
        {
            if (CoreUtil.Find<Node>(node.Elements(), (Node element) =>
                AstUtil.IsStringLiteral(element) && element.Text() == ext) is { } element)
            {
                return element;
            }
        }
        return node;
    }

    /// <summary>
    /// Go: <c>setContentMapperDiagnosticLocation</c> — attaches a source location to a content mapper diagnostic when a
    /// tsconfig source file and node are available (the jsonSourceFile API), leaving it as a location-less compiler
    /// diagnostic otherwise (the JSON API).
    /// </summary>
    internal static Diagnostic SetContentMapperDiagnosticLocation(Diagnostic diagnostic, SourceFile? sourceFile, Node? node)
    {
        if (sourceFile is not null && node is not null)
        {
            diagnostic.SetFile(sourceFile);
            diagnostic.SetLocation(CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), node.Pos()), node.End()));
        }
        return diagnostic;
    }

    /// <summary>Go: <c>ForEachPropertyAssignment</c>.</summary>
    public static T? ForEachPropertyAssignment<T>(ObjectLiteralExpression? objectLiteral, string key, Func<PropertyAssignment, T?> callback, string? key2 = null)
        where T : class
    {
        if (objectLiteral is not null)
        {
            foreach (Node property in objectLiteral.Properties.Nodes.AsSpan())
            {
                if (!AstUtil.IsPropertyAssignment(property))
                {
                    continue;
                }
                (string propName, bool ok) = AstUtil.TryGetTextOfPropertyName(property.Name());
                if (ok)
                {
                    if (propName == key || (key2 is not null && key2 == propName))
                    {
                        return callback(property.AsPropertyAssignment());
                    }
                }
            }
        }
        return null;
    }

    internal static ObjectLiteralExpression? GetTsConfigObjectLiteralExpression(SourceFile? tsConfigSourceFile)
    {
        if (tsConfigSourceFile is not null && tsConfigSourceFile.Statements is not null && tsConfigSourceFile.Statements.Nodes.Length > 0)
        {
            Node expression = tsConfigSourceFile.Statements.Nodes[0].Expression();
            if (AstUtil.IsObjectLiteralExpression(expression))
            {
                return expression.AsObjectLiteralExpression();
            }
        }
        return null;
    }

    internal static string GetSubstitutedPathWithConfigDirTemplate(string value, RootedDirectoryPath basePath)
    {
        // TODO: Match the case-insensitive prefix check; Replace currently only substitutes "${configDir}" with this exact casing.
        return TsPathUtil.GetNormalizedAbsolutePath(ReplaceFirst(value, ConfigDirTemplate, "./"), basePath);
    }

    /// <summary>Go: <c>strings.Replace(s, old, new, 1)</c>.</summary>
    private static string ReplaceFirst(string s, string oldValue, string newValue)
    {
        int index = s.IndexOf(oldValue, StringComparison.Ordinal);
        return index < 0 ? s : string.Concat(s.AsSpan(0, index), newValue, s.AsSpan(index + oldValue.Length));
    }

    /// <summary>Go: <c>getSubstitutedStringArrayWithConfigDirTemplate[string]</c>.</summary>
    internal static string[]? GetSubstitutedStringArrayWithConfigDirTemplate(string[]? list, RootedDirectoryPath basePath) =>
        GetSubstitutedStringArrayWithConfigDirTemplate(list, basePath, static (string s) => s, static (string s) => s);

    /// <summary>Go: <c>getSubstitutedStringArrayWithConfigDirTemplate[tspath.PathPattern]</c>.</summary>
    internal static PathPattern[]? GetSubstitutedStringArrayWithConfigDirTemplate(PathPattern[]? list, RootedDirectoryPath basePath) =>
        GetSubstitutedStringArrayWithConfigDirTemplate(list, basePath, static (PathPattern p) => p.AsString(), TsPathUtil.ToPathPattern);

    /// <summary>Go: <c>getSubstitutedStringArrayWithConfigDirTemplate[tspath.FileSpec]</c>.</summary>
    internal static FileSpec[]? GetSubstitutedStringArrayWithConfigDirTemplate(FileSpec[]? list, RootedDirectoryPath basePath) =>
        GetSubstitutedStringArrayWithConfigDirTemplate(list, basePath, static (FileSpec s) => s.AsString(), TsPathUtil.ToFileSpec);

    private static T[]? GetSubstitutedStringArrayWithConfigDirTemplate<T>(T[]? list, RootedDirectoryPath basePath, Func<T, string> toString, Func<string, T> fromString)
    {
        T[]? result = null;
        for (int i = 0; i < (list?.Length ?? 0); i++)
        {
            T element = list![i];
            if (StartsWithConfigDirTemplate(toString(element)))
            {
                result ??= (T[])list.Clone();
                result[i] = fromString(GetSubstitutedPathWithConfigDirTemplate(toString(element), basePath));
            }
        }
        if (result is not null)
        {
            return result;
        }
        return null;
    }

    internal static ExtensionSiblings NewExtensionSiblings(RootedFilePath file, PathKey key, Func<RootedFilePath, PathKey> keyMapper)
    {
        string ext = file.Extension();
        if (ext == "" || TsPathUtil.IsEncodedDynamicFileName(file.AsString()) || !key.AsString().EndsWith(ext, StringComparison.Ordinal))
        {
            return new ExtensionSiblings { File = file, Ext = "", KeyMapper = keyMapper };
        }
        return new ExtensionSiblings { File = file, Key = key, Ext = ext };
    }

    /// <summary>
    /// Go: <c>hasFileWithHigherPriorityExtension</c> — determines whether a literal or wildcard file has already been
    /// included that has a higher extension priority.
    /// </summary>
    internal static bool HasFileWithHigherPriorityExtension(in ExtensionSiblings siblings, string[][] extensions, Func<PathKey, bool> hasFile)
    {
        RootedFilePath file = siblings.File;
        foreach (string[] group in extensions)
        {
            if (!file.ExtensionIsOneOf(group))
            {
                continue;
            }
            foreach (string ext in group)
            {
                // d.ts files match with .ts extension and with case sensitive sorting the file order for same files with ts tsx and dts extension is
                // d.ts, .ts, .tsx in that order so we need to handle tsx and dts of same same name case here and in remove files with same extensions
                // So dont match .d.ts files with .ts extension
                if (file.ExtensionIs(ext) && (ext != TsPathUtil.ExtensionTs || !file.ExtensionIs(TsPathUtil.ExtensionDts)))
                {
                    return false;
                }
                if (hasFile(siblings.SiblingKey(ext)))
                {
                    if (ext == TsPathUtil.ExtensionDts && (file.ExtensionIs(TsPathUtil.ExtensionJs) || file.ExtensionIs(TsPathUtil.ExtensionJsx)))
                    {
                        // LEGACY BEHAVIOR: An off-by-one bug somewhere in the extension priority system for wildcard module loading allowed declaration
                        // files to be loaded alongside their js(x) counterparts. We regard this as generally undesirable, but retain the behavior to
                        // prevent breakage.
                        continue;
                    }
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Go: <c>removeWildcardFilesWithLowerPriorityExtension</c> — removes files included via wildcard expansion with a
    /// lower extension priority that have already been included.
    /// </summary>
    internal static void RemoveWildcardFilesWithLowerPriorityExtension<V>(in ExtensionSiblings siblings, OrderedMap<PathKey, V> wildcardFiles, string[][] extensions)
    {
        RootedFilePath file = siblings.File;
        for (int g = extensions.Length - 1; g >= 0; g--)
        {
            string[] group = extensions[g];
            if (!file.ExtensionIsOneOf(group))
            {
                continue;
            }
            for (int e = group.Length - 1; e >= 0; e--)
            {
                string ext = group[e];
                if (file.ExtensionIs(ext))
                {
                    return;
                }
                wildcardFiles.Delete(siblings.SiblingKey(ext));
            }
        }
    }

    /// <summary>
    /// Go: <c>getFileNamesFromConfigSpecs</c> — gets the file names from the provided config file specs that contain,
    /// files, include, exclude and other properties needed to resolve the file names. configFileSpecs is the config
    /// file specs extracted with file names to include, wildcards to include/exclude and other details; basePath is the
    /// base path for any relative file specifications; options is the Compiler options; host is the host used to
    /// resolve files and directories; extraExtensions are additional file extensions (e.g. from content mappers) to
    /// treat as supported.
    /// </summary>
    internal static (RootedFilePath[] fileNames, int literalFileNamesLen) GetFileNamesFromConfigSpecs(
        ConfigFileSpecs configFileSpecs,
        RootedDirectoryPath basePath, // considering this is the current directory
        CompilerOptions options,
        IFS host,
        string[]? extraExtensions,
        FileMatcher? mapperMatcher)
    {
        PathKey KeyMapper(RootedFilePath fileName) => host.CaseSensitivity().PathKey(fileName.AsPath());
        // Literal file names (provided via the "files" array in tsconfig.json) are stored in a
        // file map with a possibly case insensitive key. We use this map later when when including
        // wildcard paths.
        var literalFileMap = new OrderedMap<PathKey, RootedFilePath>();
        // Wildcard paths (provided via the "includes" array in tsconfig.json) are stored in a
        // file map with a possibly case insensitive key. We use this map to store paths matched
        // via wildcard, and to handle extension priority.
        var wildcardFileMap = new OrderedMap<PathKey, RootedFilePath>();
        // Wildcard paths of json files (provided via the "includes" array in tsconfig.json) are stored in a
        // file map with a possibly case insensitive key. We use this map to store paths matched
        // via wildcard of *.json kind
        var wildCardJsonFileMap = new OrderedMap<PathKey, RootedFilePath>();
        FileSpec[]? validatedFilesSpec = configFileSpecs.ValidatedFilesSpec;
        RootedFilePath[]? validatedFileNames = configFileSpecs.ValidatedFileNames;
        PathPattern[]? validatedIncludeSpecs = configFileSpecs.ValidatedIncludeSpecs;
        PathPattern[]? validatedExcludeSpecs = configFileSpecs.ValidatedExcludeSpecs;
        // Rather than re-query this for each file and filespec, we query the supported extensions
        // once and store it on the expansion context.
        string[][] supportedExtensions = GetSupportedExtensions(options, extraExtensions);
        string[][] supportedExtensionsWithJsonIfResolveJsonModule = GetSupportedExtensionsWithJsonIfResolveJsonModule(options, supportedExtensions);
        // Literal files are always included verbatim. An "include" or "exclude" specification cannot
        // remove a literal file.
        for (int i = 0; i < (validatedFilesSpec?.Length ?? 0); i++)
        {
            if (mapperMatcher.IsUnclaimed(validatedFileNames![i]))
            {
                continue;
            }
            literalFileMap.Set(KeyMapper(validatedFileNames[i]), validatedFileNames[i]);
        }

        bool HasFile(PathKey key) => literalFileMap.Has(key) || wildcardFileMap.Has(key);

        SpecMatcher? jsonOnlyIncludeMatchers = null;
        if (validatedIncludeSpecs is not null && validatedIncludeSpecs.Length > 0)
        {
            string[] flattenedExtensions = CoreUtil.Flatten<string>(supportedExtensionsWithJsonIfResolveJsonModule)?.ToArray() ?? [];
            RootedFilePath[] files = options.SingleThreaded.IsTrue()
                ? VfsMatchUtil.ReadDirectorySingleThreaded(host, basePath, flattenedExtensions, validatedExcludeSpecs, validatedIncludeSpecs, VfsMatchUtil.UnlimitedDepth)
                : VfsMatchUtil.ReadDirectory(host, basePath, flattenedExtensions, validatedExcludeSpecs, validatedIncludeSpecs, VfsMatchUtil.UnlimitedDepth);
            foreach (RootedFilePath file in files)
            {
                if (mapperMatcher.IsUnclaimed(file))
                {
                    continue;
                }
                if (file.ExtensionIs(TsPathUtil.ExtensionJson))
                {
                    if (jsonOnlyIncludeMatchers is null)
                    {
                        PathPattern[]? includes = CoreUtil.Filter(validatedIncludeSpecs, static (PathPattern include) =>
                            include.AsString().EndsWith(TsPathUtil.ExtensionJson, StringComparison.Ordinal));
                        jsonOnlyIncludeMatchers = VfsMatchUtil.NewSpecMatcher(includes, basePath, Usage.UsageFiles, host.CaseSensitivity());
                    }
                    int includeIndex = -1;
                    if (jsonOnlyIncludeMatchers is not null)
                    {
                        includeIndex = jsonOnlyIncludeMatchers.MatchFileNameIndex(file);
                    }
                    if (includeIndex != -1)
                    {
                        PathKey jsonKey = KeyMapper(file);
                        if (!literalFileMap.Has(jsonKey) && !wildCardJsonFileMap.Has(jsonKey))
                        {
                            wildCardJsonFileMap.Set(jsonKey, file);
                        }
                    }
                    continue;
                }
                // If we have already included a literal or wildcard path with a
                // higher priority extension, we should skip this file.
                //
                // This handles cases where we may encounter both <file>.ts and
                // <file>.d.ts (or <file>.js if "allowJs" is enabled) in the same
                // directory when they are compilation outputs.
                PathKey key = KeyMapper(file);
                ExtensionSiblings siblings = NewExtensionSiblings(file, key, KeyMapper);
                if (HasFileWithHigherPriorityExtension(siblings, supportedExtensions, HasFile))
                {
                    continue;
                }
                // We may have included a wildcard path with a lower priority
                // extension due to the user-defined order of entries in the
                // "include" array. If there is a lower priority extension in the
                // same directory, we should remove it.
                RemoveWildcardFilesWithLowerPriorityExtension(siblings, wildcardFileMap, supportedExtensions);
                if (!literalFileMap.Has(key) && !wildcardFileMap.Has(key))
                {
                    wildcardFileMap.Set(key, file);
                }
            }
        }
        var result = new List<RootedFilePath>(literalFileMap.Size() + wildcardFileMap.Size() + wildCardJsonFileMap.Size());
        foreach (RootedFilePath file in literalFileMap.Values())
        {
            result.Add(file);
        }
        foreach (RootedFilePath file in wildcardFileMap.Values())
        {
            result.Add(file);
        }
        foreach (RootedFilePath file in wildCardJsonFileMap.Values())
        {
            result.Add(file);
        }
        return (result.ToArray(), literalFileMap.Size());
    }

    /// <summary>Go: <c>GetSupportedExtensions</c>.</summary>
    public static string[][] GetSupportedExtensions(CompilerOptions compilerOptions, string[]? extraExtensions)
    {
        bool needJSExtensions = compilerOptions.GetAllowJS();
        string[][] builtins;
        if (needJSExtensions)
        {
            builtins = TsPathUtil.AllSupportedExtensions;
        }
        else
        {
            builtins = TsPathUtil.SupportedTSExtensions;
        }
        if (extraExtensions is null || extraExtensions.Length == 0)
        {
            return builtins;
        }
        List<string>? flatBuiltins = CoreUtil.Flatten<string>(builtins);
        List<string[]>? result = null;
        foreach (string ext in extraExtensions)
        {
            if (flatBuiltins is null || !flatBuiltins.Contains(ext))
            {
                (result ??= []).Add([ext]);
            }
        }
        if (result is null || result.Count == 0)
        {
            return builtins;
        }
        return [.. builtins, .. result];
    }

    /// <summary>Go: <c>GetSupportedExtensionsWithJsonIfResolveJsonModule</c>.</summary>
    public static string[][] GetSupportedExtensionsWithJsonIfResolveJsonModule(CompilerOptions? compilerOptions, string[][] supportedExtensions)
    {
        if (compilerOptions is null || !compilerOptions.GetResolveJsonModule())
        {
            return supportedExtensions;
        }
        if (CoreUtil.Same<string[]>(supportedExtensions, TsPathUtil.AllSupportedExtensions))
        {
            return TsPathUtil.AllSupportedExtensionsWithJson;
        }
        if (CoreUtil.Same<string[]>(supportedExtensions, TsPathUtil.SupportedTSExtensions))
        {
            return TsPathUtil.SupportedTSExtensionsWithJson;
        }
        return [.. supportedExtensions, [TsPathUtil.ExtensionJson]];
    }

    /// <summary>Go: <c>GetParsedCommandLineOfConfigFile</c> — reads the config file and reports errors.</summary>
    public static (ParsedCommandLine? commandLine, List<Diagnostic>? errors) GetParsedCommandLineOfConfigFile(
        RootedFilePath configFileName,
        CompilerOptions? options,
        OrderedMap<string, object?>? optionsRaw,
        ParseConfigHost host,
        ExtendedConfigCache? extendedConfigCache) =>
        GetParsedCommandLineOfConfigFilePath(configFileName, host.FS().CaseSensitivity().PathKey(configFileName.AsPath()), options, optionsRaw, host, extendedConfigCache);

    /// <summary>Go: <c>GetParsedCommandLineOfConfigFilePath</c>.</summary>
    public static (ParsedCommandLine? commandLine, List<Diagnostic>? errors) GetParsedCommandLineOfConfigFilePath(
        RootedFilePath configFileName,
        PathKey path,
        CompilerOptions? options,
        OrderedMap<string, object?>? optionsRaw,
        ParseConfigHost host,
        ExtendedConfigCache? extendedConfigCache)
    {
        List<Diagnostic> errors = [];
        string configFileText = TryReadFile(configFileName, host.FS().ReadFile, errors);
        if (errors.Count > 0)
        {
            // these are unrecoverable errors--exit to report them as diagnostics
            return (null, errors);
        }

        TsConfigSourceFile tsConfigSourceFile = NewTsconfigSourceFileFromFilePath(configFileName, path, configFileText);
        // tsConfigSourceFile.resolvedPath = tsConfigSourceFile.FileName()
        // tsConfigSourceFile.originalFileName = tsConfigSourceFile.FileName()
        return (ParseJsonSourceFileConfigFileContent(
            tsConfigSourceFile,
            host,
            configFileName.Directory(),
            options,
            optionsRaw,
            null,
            extendedConfigCache), null);
    }
}
