// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/parsinghelpers.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go `any` option values are boxed C# values: Go []any is object?[], *collections.OrderedMap[string, any] is
// OrderedMap<string, object?>, float64 is double, int is int (see TsSharp.Json for the full value model).
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Json;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>type unresolvedCompilerOptionPaths map[string]any</c>.</summary>
internal sealed class UnresolvedCompilerOptionPaths : Dictionary<string, object?>
{
    public UnresolvedCompilerOptionPaths()
        : base(StringComparer.Ordinal)
    {
    }
}

/// <summary>Go: <c>type optionParser interface</c>.</summary>
internal interface OptionParser
{
    void ParseOption(string key, object? value);

    Message UnknownOptionDiagnostic();

    Message UnknownDidYouMeanDiagnostic();
}

/// <summary>Go: <c>type compilerOptionsParser struct { *core.CompilerOptions; unresolvedPaths }</c>.</summary>
internal sealed class CompilerOptionsParser(CompilerOptions compilerOptions, UnresolvedCompilerOptionPaths? unresolvedPaths = null) : OptionParser
{
    public CompilerOptions CompilerOptions = compilerOptions;
    public UnresolvedCompilerOptionPaths? UnresolvedPaths = unresolvedPaths;

    public void ParseOption(string key, object? value)
    {
        if (UnresolvedPaths is not null && TsOptionsUtil.CompilerOptionContainsConfigDirTemplate(key, value))
        {
            UnresolvedPaths[key] = value;
            return;
        }
        TsOptionsUtil.ParseCompilerOptions(key, value, CompilerOptions);
    }

    public Message UnknownOptionDiagnostic() => TsOptionsUtil.ExtraKeyDiagnostics("compilerOptions")!;

    public Message UnknownDidYouMeanDiagnostic() => TsOptionsUtil.ExtraKeyDidYouMeanDiagnostics("compilerOptions")!;
}

/// <summary>Go: <c>type typeAcquisitionParser struct { *core.TypeAcquisition }</c>.</summary>
internal sealed class TypeAcquisitionParser(TypeAcquisition typeAcquisition) : OptionParser
{
    public TypeAcquisition TypeAcquisition = typeAcquisition;

    public void ParseOption(string key, object? value) => TsOptionsUtil.ParseTypeAcquisition(key, value, TypeAcquisition);

    public Message UnknownOptionDiagnostic() => TsOptionsUtil.ExtraKeyDiagnostics("typeAcquisition")!;

    public Message UnknownDidYouMeanDiagnostic() => TsOptionsUtil.ExtraKeyDidYouMeanDiagnostics("typeAcquisition")!;
}

/// <summary>Go: <c>type buildOptionsParser struct { *core.BuildOptions }</c>.</summary>
internal sealed class BuildOptionsParser(BuildOptions buildOptions) : OptionParser
{
    public BuildOptions BuildOptions = buildOptions;

    public void ParseOption(string key, object? value) => TsOptionsUtil.ParseBuildOptions(key, value, BuildOptions);

    public Message UnknownOptionDiagnostic() => TsOptionsUtil.ExtraKeyDiagnostics("buildOptions")!;

    public Message UnknownDidYouMeanDiagnostic() => TsOptionsUtil.ExtraKeyDidYouMeanDiagnostics("buildOptions")!;
}

/// <summary>Go: <c>projectReferenceParseResult</c>.</summary>
internal sealed class ProjectReferenceParseResult
{
    public bool Circular; // Go: reference core.ProjectReference (only Circular is set)
    public string Path = "";
    public bool HasPath;
    public bool PathValid;
    public bool HasCircular;
    public bool CircularValid;
}

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>ParseTristate</c>.</summary>
    public static Tristate ParseTristate(object? value)
    {
        if (value is null)
        {
            return Tristate.TSUnknown;
        }
        if (value is Tristate v)
        {
            return v;
        }
        // Go: `value == true` compares the dynamic type too, so only a bool true is TSTrue.
        return value is true ? Tristate.TSTrue : Tristate.TSFalse;
    }

    /// <summary>Go: <c>ParseStringArray</c>.</summary>
    public static string[]? ParseStringArray(object? value)
    {
        if (value is string[] arr)
        {
            return arr;
        }
        if (value is object?[] anyArr)
        {
            var result = new List<string>(anyArr.Length);
            foreach (object? v in anyArr)
            {
                if (v is string str)
                {
                    result.Add(str);
                }
            }
            return result.ToArray();
        }
        return null;
    }

    internal static OrderedMap<string, string[]?>? ParseStringMap(object? value)
    {
        if (value is OrderedMap<string, string[]?> m)
        {
            return m;
        }
        if (value is OrderedMap<string, object?> anyMap)
        {
            var result = CollectionsUtil.NewOrderedMapWithSizeHint<string, string[]?>(anyMap.Size());
            foreach (KeyValuePair<string, object?> entry in anyMap.Entries())
            {
                result.Set(entry.Key, ParseStringArray(entry.Value));
            }
            return result;
        }
        return null;
    }

    /// <summary>Go: <c>ParseString</c>.</summary>
    public static string ParseString(object? value) => value as string ?? "";

    internal static RootedFilePath ParseFileName(object? value)
    {
        string path = ParseString(value);
        if (path == "")
        {
            return default;
        }
        return TsPathUtil.RootedFilePathFromNormalized(path);
    }

    internal static RootedDirectoryPath ParseDirectoryName(object? value)
    {
        string path = ParseString(value);
        if (path == "")
        {
            return default;
        }
        return TsPathUtil.RootedDirectoryPathFromNormalized(path);
    }

    internal static RootedPath ParseFileOrDirectoryName(object? value)
    {
        string path = ParseString(value);
        if (path == "")
        {
            return default;
        }
        return TsPathUtil.RootedPathFromNormalized(path);
    }

    internal static RootedDirectoryPath[]? ParseDirectoryNames(object? value) =>
        CoreUtil.Map(ParseStringArray(value), static (string path) =>
            path == "" ? default : TsPathUtil.RootedDirectoryPathFromNormalized(path));

    internal static int? ParseNumber(object? value)
    {
        if (value is int num)
        {
            return num;
        }
        if (value is double d)
        {
            return (int)d; // Go: int(num)
        }
        return null;
    }

    internal static ProjectReferenceParseResult? ParseProjectReference(object? json)
    {
        if (json is OrderedMap<string, object?> v)
        {
            var result = new ProjectReferenceParseResult();
            (object? path, bool hasPath) = v.Get("path");
            if (hasPath)
            {
                result.HasPath = true;
                if (path is string p)
                {
                    result.Path = p;
                    result.PathValid = true;
                }
            }
            (object? circular, bool hasCircular) = v.Get("circular");
            if (hasCircular)
            {
                result.HasCircular = true;
                if (circular is bool c)
                {
                    result.Circular = c;
                    result.CircularValid = true;
                }
            }
            return result;
        }
        return null;
    }

    internal static (Mapper? mapper, List<Diagnostic>? errors) ParseContentMapper(object? value)
    {
        if (value is not OrderedMap<string, object?> v)
        {
            return (null, null);
        }
        List<Diagnostic>? errors = null;
        var mapper = new Mapper();
        (object? pkg, bool hasPkg) = v.Get("package");
        if (hasPkg && pkg is string str && str != "")
        {
            mapper.Package = str;
        }
        else
        {
            (errors ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "contentMapper.package", "string"));
        }
        (object? extensions, bool hasExtensions) = v.Get("extensions");
        if (hasExtensions)
        {
            (string[]? strs, bool isStringArray) = ParseStringArrayStrict(extensions);
            if (isStringArray)
            {
                mapper.Definition.Extensions = strs;
            }
            else
            {
                (errors ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "contentMapper.extensions", "string[]"));
            }
        }
        (object? include, bool hasInclude) = v.Get("include");
        if (hasInclude)
        {
            (string[]? strs, bool isStringArray) = ParseStringArrayStrict(include);
            if (isStringArray)
            {
                mapper.Include = strs;
            }
            else
            {
                (errors ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "contentMapper.include", "string[]"));
            }
        }
        (object? outputExtensions, bool hasOutputExtensions) = v.Get("outputExtensions");
        if (hasOutputExtensions && outputExtensions is not null)
        {
            (Dictionary<string, string>? values, bool isStringMap) = ParseStringStringMapStrict(outputExtensions);
            if (isStringMap)
            {
                mapper.Definition.OutputExtensions = values;
            }
            else
            {
                (errors ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "contentMapper.outputExtensions", "object or null"));
            }
        }
        (object? options, bool hasOptions) = v.Get("options");
        if (hasOptions)
        {
            if (options is not OrderedMap<string, object?>)
            {
                (errors ??= []).Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "contentMapper.options", "object"));
            }
            else
            {
                (string marshaled, Exception? err) = JsonUtil.Marshal(options);
                mapper.Options = err is null ? marshaled : null;
            }
        }
        if (errors is not null && errors.Count != 0)
        {
            return (null, errors);
        }
        return (mapper, errors);
    }

    internal static (Dictionary<string, string>? values, bool ok) ParseStringStringMapStrict(object? value)
    {
        if (value is not OrderedMap<string, object?> obj)
        {
            return (null, false);
        }
        var result = new Dictionary<string, string>(obj.Size(), StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> entry in obj.Entries())
        {
            if (entry.Value is not string str)
            {
                return (null, false);
            }
            result[entry.Key] = str;
        }
        return (result, true);
    }

    /// <summary>
    /// Go: <c>parseStringArrayStrict</c> — returns the strings and true only if value is an array whose elements are all
    /// strings. A missing element or wrong element type yields false.
    /// </summary>
    internal static (string[]? values, bool ok) ParseStringArrayStrict(object? value)
    {
        if (value is not object?[] arr)
        {
            return (null, false);
        }
        var result = new string[arr.Length];
        for (int i = 0; i < arr.Length; i++)
        {
            if (arr[i] is not string str)
            {
                return (null, false);
            }
            result[i] = str;
        }
        return (result, true);
    }

    internal static OrderedMap<string, object?> ParseJsonToStringKey(object? json)
    {
        var result = CollectionsUtil.NewOrderedMapWithSizeHint<string, object?>(6);
        if (json is OrderedMap<string, object?> m)
        {
            CopyIfPresent(m, result, "include");
            CopyIfPresent(m, result, "exclude");
            CopyIfPresent(m, result, "files");
            CopyIfPresent(m, result, "references");
            CopyIfPresent(m, result, "contentMappers");
            (object? extends, bool hasExtends) = m.Get("extends");
            if (hasExtends)
            {
                if (extends is string str)
                {
                    result.Set("extends", new object?[] { str });
                }
                result.Set("extends", extends);
            }
            CopyIfPresent(m, result, "compilerOptions");
            CopyIfPresent(m, result, "excludes");
            CopyIfPresent(m, result, "typeAcquisition");
        }
        return result;

        static void CopyIfPresent(OrderedMap<string, object?> from, OrderedMap<string, object?> to, string key)
        {
            (object? v, bool ok) = from.Get(key);
            if (ok)
            {
                to.Set(key, v);
            }
        }
    }

    internal static bool CompilerOptionContainsConfigDirTemplate(string key, object? value)
    {
        CommandLineOption? option = CommandLineCompilerOptionsMap.Get(key);
        if (option is null)
        {
            return false;
        }
        CommandLineOptionPathKind pathKind = option.PathKind;
        if (option.Kind == CommandLineOptionKind.List)
        {
            CommandLineOption? element = option.Elements();
            if (element is null)
            {
                return false;
            }
            pathKind = element.PathKind;
        }
        if (!pathKind.IsRooted())
        {
            return false;
        }
        if (option.Kind == CommandLineOptionKind.List)
        {
            return CoreUtil.Some<string>(ParseStringArray(value), StartsWithConfigDirTemplate);
        }
        return value is string path && StartsWithConfigDirTemplate(path);
    }

    /// <summary>Go: <c>ParseCompilerOptions</c>.</summary>
    public static void ParseCompilerOptions(string key, object? value, CompilerOptions? allOptions)
    {
        if (value is null)
        {
            return;
        }
        if (allOptions is null)
        {
            return;
        }
        ParseCompilerOptionsInternal(key, value, allOptions);
    }

    internal static T FloatOrInt32ToFlag<T>(object? value)
        where T : struct, Enum
    {
        if (value is T v)
        {
            return v;
        }
        // Go: T(value.(float64)) — the option enums are int32 kinds.
        return Unsafe.BitCast<int, T>((int)(double)value!);
    }

    /// <summary>
    /// Go: <c>mergeCompilerOptions</c> — merges the source compiler options into the target compiler options with
    /// optional awareness of explicitly set null values in the raw JSON. Fields in the source options overwrite the
    /// corresponding fields in the target options, including when they are explicitly set to null in the raw
    /// configuration (if rawSource is provided).
    /// </summary>
    internal static CompilerOptions MergeCompilerOptions(CompilerOptions targetOptions, CompilerOptions? sourceOptions, object? rawSource)
    {
        if (sourceOptions is null)
        {
            return targetOptions;
        }

        // Collect explicitly null field names from raw JSON
        Set<string>? explicitNullFields = null;
        if (rawSource is OrderedMap<string, object?> rawMap)
        {
            // Options are nested under "compilerOptions" in both tsconfig.json and wrapped command line options
            (object? compilerOptionsRaw, bool exists) = rawMap.Get("compilerOptions");
            if (exists && compilerOptionsRaw is OrderedMap<string, object?> compilerOptionsMap)
            {
                foreach (KeyValuePair<string, object?> entry in compilerOptionsMap.Entries())
                {
                    if (entry.Value is null)
                    {
                        (explicitNullFields ??= new Set<string>()).Add(entry.Key);
                    }
                }
            }
        }

        MergeCompilerOptionFields(targetOptions, sourceOptions, explicitNullFields);
        return targetOptions;
    }

    internal static ParsedCompilerOptions MergeParsedCompilerOptions(ParsedCompilerOptions? targetOptions, ParsedCompilerOptions? sourceOptions, object? rawSource)
    {
        if (sourceOptions is null)
        {
            return targetOptions!;
        }
        targetOptions ??= new ParsedCompilerOptions(new CompilerOptions(), new UnresolvedCompilerOptionPaths());
        MergeCompilerOptions(targetOptions.CompilerOptions, sourceOptions.CompilerOptions, rawSource);
        if (rawSource is OrderedMap<string, object?> rawMap)
        {
            (object? compilerOptionsRaw, bool ok) = rawMap.Get("compilerOptions");
            if (ok && compilerOptionsRaw is OrderedMap<string, object?> compilerOptionsMap)
            {
                foreach (string key in compilerOptionsMap.Keys())
                {
                    targetOptions.UnresolvedPaths?.Remove(key);
                }
            }
        }
        if (sourceOptions.UnresolvedPaths is not null)
        {
            // Go: maps.Copy into a nil map panics only when the source is non-empty; target maps are always made here.
            foreach (KeyValuePair<string, object?> entry in sourceOptions.UnresolvedPaths)
            {
                targetOptions.UnresolvedPaths![entry.Key] = entry.Value;
            }
        }
        return targetOptions;
    }

    internal static OrderedMap<string, object?>? ConvertToOptionsWithAbsolutePaths(OrderedMap<string, object?>? optionsBase, CommandLineOptionNameMap optionMap, RootedDirectoryPath cwd)
    {
        // !!! convert to options with absolute paths was previously done with `CompilerOptions` object, but for ease of implementation, we do it pre-conversion.
        // !!! Revisit this choice if/when refactoring when conversion is done in tsconfig parsing
        if (optionsBase is null)
        {
            return null;
        }
        foreach (KeyValuePair<string, object?> entry in optionsBase.Entries())
        {
            (object? result, bool ok) = ConvertOptionToAbsolutePath(entry.Key, entry.Value, optionMap, cwd);
            if (ok)
            {
                optionsBase.Set(entry.Key, result);
            }
        }
        return optionsBase;
    }

    /// <summary>Go: <c>ConvertOptionToAbsolutePath</c>.</summary>
    public static (object? value, bool ok) ConvertOptionToAbsolutePath(string o, object? v, CommandLineOptionNameMap optionMap, RootedDirectoryPath cwd)
    {
        CommandLineOption? option = optionMap.Get(o);
        if (option is null)
        {
            return (null, false);
        }
        if (option.Kind == CommandLineOptionKind.List)
        {
            if (option.Elements()!.IsFilePath)
            {
                if (v is string[] arr)
                {
                    return (CoreUtil.Map(arr, (string item) => TsPathUtil.GetNormalizedAbsolutePath(item, cwd)), true);
                }
                if (v is object?[] anyArr)
                {
                    return (CoreUtil.Map(anyArr, (object? item) => item is string s ? TsPathUtil.GetNormalizedAbsolutePath(s, cwd) : item), true);
                }
            }
        }
        else if (option.IsFilePath)
        {
            if (v is string value)
            {
                return (TsPathUtil.GetNormalizedAbsolutePath(value, cwd), true);
            }
        }
        return (null, false);
    }
}
