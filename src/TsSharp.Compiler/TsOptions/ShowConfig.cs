// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/showconfig.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.TsPath;

namespace TsSharp.TsOptions;

/// <summary>
/// Go: <c>impliedOption</c> — a compiler option whose effective value can be derived from other options. This mirrors
/// TypeScript's computedOptions concept used in convertToTSConfig.
/// </summary>
/// <param name="Name">The Go struct field name of the CompilerOptions field (e.g., "Module").</param>
/// <param name="Dependencies">The Go struct field names that this option depends on.</param>
/// <param name="Compute">Returns the effective value of this option given compiler options.</param>
internal sealed record ImpliedOption(string Name, string[] Dependencies, Func<CompilerOptions, object> Compute);

/// <summary>Go: <c>TSConfig</c> — the output structure for --showConfig.</summary>
public sealed class TSConfig : MarshalerTo
{
    public OrderedMap<string, object?>? CompilerOptions; // json:"compilerOptions"
    public object?[]? References; // json:"references,omitzero"
    public string[]? Files; // json:"files,omitzero"
    public string[]? Include; // json:"include,omitzero"
    public string[]? Exclude; // json:"exclude,omitzero"
    public bool? CompileOnSave; // json:"compileOnSave,omitzero"

    /// <summary>Go: json.Marshal of the struct (reflection; fields in order, omitzero).</summary>
    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("compilerOptions"));
        JsonUtil.MarshalValue(enc, CompilerOptions);
        if (References is not null)
        {
            enc.WriteToken(Token.String("references"));
            JsonUtil.MarshalValue(enc, References);
        }
        if (Files is not null)
        {
            enc.WriteToken(Token.String("files"));
            JsonUtil.MarshalValue(enc, Files);
        }
        if (Include is not null)
        {
            enc.WriteToken(Token.String("include"));
            JsonUtil.MarshalValue(enc, Include);
        }
        if (Exclude is not null)
        {
            enc.WriteToken(Token.String("exclude"));
            JsonUtil.MarshalValue(enc, Exclude);
        }
        if (CompileOnSave is not null)
        {
            enc.WriteToken(Token.String("compileOnSave"));
            enc.WriteToken(Token.Bool(CompileOnSave.Value));
        }
        enc.WriteToken(Token.EndObject);
    }
}

public static partial class TsOptionsUtil
{
    /// <summary>
    /// Go: <c>impliedOptions</c> — the compiler options that may be implied by other options, mirroring TypeScript's
    /// computedOptions used in convertToTSConfig. Each compute function delegates directly to a CompilerOptions getter.
    /// </summary>
    private static readonly ImpliedOption[] s_impliedOptions =
    [
        new("Module", ["Target"], static o => o.GetEmitModuleKind()),
        new("ModuleResolution", ["Module", "Target"], static o => o.GetModuleResolutionKind()),
        new("ModuleDetection", ["Module", "Target"], static o => o.GetEmitModuleDetectionKind()),
        new("IsolatedModules", ["VerbatimModuleSyntax"], static o => o.GetIsolatedModules()),
        new("PreserveConstEnums", ["IsolatedModules", "VerbatimModuleSyntax"], static o => o.ShouldPreserveConstEnums()),
        new("Declaration", ["Composite"], static o => o.GetEmitDeclarations()),
        new("DeclarationMap", ["Declaration", "Composite"], static o => o.GetAreDeclarationMapsEnabled()),
        new("Incremental", ["Composite"], static o => o.IsIncremental()),
        new("UseDefineForClassFields", ["Target", "Module"], static o => o.GetUseDefineForClassFields()),
        new("ResolvePackageJsonExports", ["ModuleResolution", "Module", "Target"], static o => o.GetResolvePackageJsonExports()),
        new("ResolvePackageJsonImports", ["ModuleResolution", "ResolvePackageJsonExports", "Module", "Target"], static o => o.GetResolvePackageJsonImports()),
        new("ResolveJsonModule", ["ModuleResolution", "Module", "Target"], static o => o.GetResolveJsonModule()),
        new("AllowJs", ["CheckJs"], static o => o.GetAllowJS()),
        new("AllowImportingTsExtensions", ["RewriteRelativeImportExtensions"], static o => o.GetAllowImportingTsExtensions()),
    ];

    private static readonly string[] s_showConfigRemovedOptions =
    [
        "showConfig", "configFile", "configFilePath", "help", "init",
        "listFilesOnly", "listEmittedFiles", "project", "build", "version",
    ];

    /// <summary>
    /// Go: <c>ConvertToTSConfig</c> — generates a complete tsconfig representation for --showConfig output, matching
    /// the behavior of TypeScript's convertToTSConfig function.
    /// </summary>
    public static TSConfig ConvertToTSConfig(ParsedCommandLine configParseResult, RootedFilePath configFileName)
    {
        if (configFileName.IsEmpty)
        {
            configFileName = configParseResult.BaseDirectory().ResolveFile("tsconfig.json");
        }
        CaseSensitivity caseSensitivity = configParseResult.CaseSensitivity();

        // Build the list of all resolved files as relative paths from the config file.
        List<string>? files = null;
        foreach (RootedFilePath f in configParseResult.FileNames())
        {
            (RelativePath relativePath, bool ok) = caseSensitivity.RelativePathFromFile(configFileName, f);
            (files ??= []).Add(ok ? relativePath.AsModuleSpecifier().AsString() : f.AsString());
        }

        // Serialize compiler options
        OrderedMap<string, object?> optionMap = SerializeCompilerOptions(configParseResult.CompilerOptions()!, configFileName, caseSensitivity);

        foreach (string name in s_showConfigRemovedOptions)
        {
            optionMap.Delete(name);
        }

        // Add implied compiler options (options that are derived from explicitly set options,
        // such as moduleResolution implied by module, or useDefineForClassFields implied by target).
        // This mirrors TypeScript's convertToTSConfig computedOptions logic.
        AddImpliedOptions(optionMap, configParseResult.CompilerOptions()!);

        var config = new TSConfig
        {
            CompilerOptions = optionMap,
        };

        // Add references
        ProjectReference[]? refs = configParseResult.ProjectReferences();
        if (refs is not null && refs.Length > 0)
        {
            var references = new object?[refs.Length];
            for (int i = 0; i < refs.Length; i++)
            {
                var r = new OrderedMap<string, object?>();
                r.Set("path", refs[i].OriginalPath);
                if (refs[i].Circular)
                {
                    r.Set("circular", true);
                }
                references[i] = r;
            }
            config.References = references;
        }

        // Add files
        if (files is not null && files.Count > 0)
        {
            config.Files = files.ToArray();
        }

        // Add include/exclude from configFileSpecs
        if (configParseResult.GetConfigFileSpecs() is { } specs)
        {
            string[]? include = FilterSameAsDefaultInclude(CoreUtil.Map(specs.ValidatedIncludeSpecs, static (PathPattern p) => p.AsString()));
            if (include is not null && include.Length > 0)
            {
                config.Include = include;
            }
            config.Exclude = CoreUtil.Map(specs.ValidatedExcludeSpecs, static (PathPattern p) => p.AsString());
        }

        // Add compileOnSave
        if (configParseResult.CompileOnSave is true)
        {
            config.CompileOnSave = true;
        }

        return config;
    }

    /// <summary>Go: <c>filterSameAsDefaultInclude</c> — returns null if specs is the default include spec ["**/*"].</summary>
    internal static string[]? FilterSameAsDefaultInclude(string[]? specs)
    {
        if (specs is null || specs.Length == 0)
        {
            return null;
        }
        if (specs.Length == 1 && specs[0] == DefaultIncludeSpec)
        {
            return null;
        }
        return specs;
    }

    /// <summary>Go: <c>getNameOfCompilerOptionValue</c> — the key for a given enum value, searching the option's enum map.</summary>
    internal static string GetNameOfCompilerOptionValue(object? value, OrderedMap<string, object?> enumMap)
    {
        foreach (KeyValuePair<string, object?> entry in enumMap.Entries())
        {
            // Go interface equality: same dynamic type and value.
            if (Equals(entry.Value, value))
            {
                return entry.Key;
            }
        }
        return "";
    }

    internal static string SerializeCompilerOptionPath(RootedPath value, RootedFilePath configFilePath, CaseSensitivity caseSensitivity)
    {
        (RelativePath relativePath, bool ok) = caseSensitivity.RelativePathFromFileToPath(configFilePath, value);
        if (ok)
        {
            return relativePath.AsModuleSpecifier().AsString();
        }
        return value.AsString();
    }

    internal static string[] SerializeCompilerOptionEnumList(string[] values, OrderedMap<string, object?> enumMap)
    {
        var result = new string[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            string name = GetNameOfCompilerOptionValue(values[i], enumMap);
            result[i] = name != "" ? name : values[i];
        }
        return result;
    }

    /// <summary>
    /// Go: <c>addImpliedOptions</c> — adds compiler options that are implied by other explicitly-set options, mirroring
    /// TypeScript's convertToTSConfig behavior for computedOptions. For example, when module: nodenext is set,
    /// moduleResolution: nodenext is implied.
    /// </summary>
    internal static void AddImpliedOptions(OrderedMap<string, object?> optionMap, CompilerOptions options)
    {
        // Build the set of explicitly provided option JSON names (e.g., "module", "target").
        var provided = new HashSet<string>(optionMap.Size(), StringComparer.Ordinal);
        foreach (string k in optionMap.Keys())
        {
            provided.Add(k);
        }

        var defaultOpts = new CompilerOptions();

        foreach (ImpliedOption entry in s_impliedOptions)
        {
            // Get the option declaration for this implied option (using case-insensitive lookup).
            CommandLineOption? optionDecl = CommandLineCompilerOptionsMap.Get(entry.Name);
            if (optionDecl is null)
            {
                continue;
            }

            // Skip if this option is already explicitly provided.
            if (provided.Contains(optionDecl.Name))
            {
                continue;
            }

            // Check if any direct dependency is in the provided set.
            // This mirrors TypeScript's optionDependsOn check.
            if (!AnyDependencyProvided(entry.Dependencies, provided))
            {
                continue;
            }

            // Compute the effective value with current options and the default value with empty options.
            object implied = entry.Compute(options);
            object defaultVal = entry.Compute(defaultOpts);

            // If the implied value equals the default, this option doesn't add useful information.
            if (Equals(implied, defaultVal))
            {
                continue;
            }

            // Serialize the implied value and add it to the option map.
            object? serialized = SerializeImpliedOptionValue(optionDecl, implied);
            if (serialized is null)
            {
                continue;
            }
            optionMap.Set(optionDecl.Name, serialized);
        }
    }

    /// <summary>
    /// Go: <c>anyDependencyProvided</c> — true if any of the given dependency names (Go field names like "Target")
    /// corresponds to an option in the provided set.
    /// </summary>
    internal static bool AnyDependencyProvided(string[] dependencies, HashSet<string> provided)
    {
        foreach (string dep in dependencies)
        {
            CommandLineOption? depDecl = CommandLineCompilerOptionsMap.Get(dep);
            if (depDecl is not null && provided.Contains(depDecl.Name))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Go: <c>serializeImpliedOptionValue</c> — converts a computed implied option value to its serializable form.
    /// For enum options, it converts numeric values to their string names. For boolean options, it returns the bool.
    /// </summary>
    internal static object? SerializeImpliedOptionValue(CommandLineOption optionDecl, object? value)
    {
        if (value is null)
        {
            return null;
        }
        OrderedMap<string, object?>? enumMap = optionDecl.EnumMap();
        if (enumMap is not null)
        {
            string s = SerializeCompilerOptionEnum(value);
            if (s != "")
            {
                return s;
            }
            return null;
        }
        switch (value)
        {
            case bool v:
                return v;
            case Tristate t:
                if (t.IsTrue())
                {
                    return true;
                }
                else if (t.IsFalse())
                {
                    return false;
                }
                return null;
        }
        return value;
    }
}
