// Ported from TypeScript v7.1.2: tsc/internal/testutil/harnessutil/harnessutil.go (option lookup helpers)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;

namespace TsSharp.Baselines.Harness;

public enum OptionKind
{
    String,
    Number,
    Boolean,
    Object,
    List,
    ListOrElement,
    Enum,
}

/// <summary>One enum map entry: the key as written, and an opaque token that is equal for equal Go values.</summary>
public readonly record struct EnumEntry(string Key, string Value);

/// <summary>A command-line option declaration, as far as the test harness needs it. The data for compiler options is
/// generated from tsgo's tables (Generated/HarnessOptionData.g.cs, produced by scripts/gen_harness_options.py).</summary>
public sealed class OptionDecl
{
    public OptionDecl(string name, OptionKind kind, bool rootedPath = false, EnumEntry[]? enumMap = null,
        OptionKind? elementKind = null, EnumEntry[]? elementEnum = null, bool elementRootedPath = false)
    {
        Name = name;
        Kind = kind;
        RootedPath = rootedPath;
        EnumMap = enumMap ?? [];
        ElementKind = elementKind;
        ElementEnum = elementEnum ?? [];
        ElementRootedPath = elementRootedPath;
        foreach (EnumEntry e in EnumMap) _enumLookup.TryAdd(e.Key, e.Value);
        foreach (EnumEntry e in ElementEnum) _elementLookup.TryAdd(e.Key, e.Value);
    }

    public string Name { get; }
    public OptionKind Kind { get; }
    public bool RootedPath { get; }
    /// <summary>Ordered like tsgo's OrderedMap (insertion order).</summary>
    public EnumEntry[] EnumMap { get; }
    public OptionKind? ElementKind { get; }
    public EnumEntry[] ElementEnum { get; }
    public bool ElementRootedPath { get; }

    private readonly Dictionary<string, string> _enumLookup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _elementLookup = new(StringComparer.Ordinal);

    /// <summary>EnumMap().Get(key) — keys are lower case in the table; callers lower-case first, like tsgo.</summary>
    public bool TryGetEnumValue(string key, out string value) => _enumLookup.TryGetValue(key, out value!);

    public bool TryGetElementEnumValue(string key, out string value) => _elementLookup.TryGetValue(key, out value!);
}

public static partial class OptionTables
{
    /// <summary>harnessutil.go: compilerOptions = tsoptions.OptionsDeclarations + the harness extras.</summary>
    public static IReadOnlyList<OptionDecl> CompilerOptions => HarnessOptionData.CompilerOptions;

    /// <summary>harnessutil.go: harnessCommandLineOptions.</summary>
    public static readonly OptionDecl[] HarnessOptions =
    [
        new("useCaseSensitiveFileNames", OptionKind.Boolean),
        new("baselineFile", OptionKind.String),
        new("includeBuiltFile", OptionKind.String),
        new("fileName", OptionKind.String),
        new("libFiles", OptionKind.List, elementKind: OptionKind.String),
        new("noImplicitReferences", OptionKind.Boolean),
        new("currentDirectory", OptionKind.String),
        new("symlink", OptionKind.String),
        new("link", OptionKind.String),
        new("noTypesAndSymbols", OptionKind.Boolean),
        new("fullEmitPaths", OptionKind.Boolean),
        new("reportDiagnostics", OptionKind.Boolean),
        new("captureSuggestions", OptionKind.Boolean),
        new("checkOrder", OptionKind.String),
    ];

    /// <summary>harnessutil.go: checkOrders.</summary>
    public static readonly string[] CheckOrders = ["default", "reverse", "isolated", "typesfirst", "editorfirst"];

    /// <summary>compiler_runner.go: compilerTestVaryBy (generated compilerVaryBy + "checkorder" + "runexternalcode").</summary>
    public static readonly HashSet<string> CompilerTestVaryBy = BuildVaryBy();

    private static HashSet<string> BuildVaryBy()
    {
        var set = new HashSet<string>(HarnessOptionData.VaryBy, StringComparer.Ordinal) { "checkorder", "runexternalcode" };
        return set;
    }

    private static readonly Dictionary<string, OptionDecl> s_compilerByName = BuildIndex(HarnessOptionData.CompilerOptions);
    private static readonly Dictionary<string, OptionDecl> s_harnessByName = BuildIndex(HarnessOptions);

    private static Dictionary<string, OptionDecl> BuildIndex(IReadOnlyList<OptionDecl> decls)
    {
        // core.Find(..., strings.EqualFold(decl.Name, option)) returns the first match; names are ASCII.
        var d = new Dictionary<string, OptionDecl>(StringComparer.OrdinalIgnoreCase);
        foreach (OptionDecl decl in decls) d.TryAdd(decl.Name, decl);
        return d;
    }

    /// <summary>harnessutil.go: getCommandLineOption.</summary>
    public static OptionDecl? GetCommandLineOption(string option) => s_compilerByName.GetValueOrDefault(option);

    /// <summary>harnessutil.go: getHarnessOption.</summary>
    public static OptionDecl? GetHarnessOption(string option) => s_harnessByName.GetValueOrDefault(option);

    /// <summary>harnessutil.go: tryGetValueOfOptionString. Returns an opaque token: equal tokens mean equal Go values.</summary>
    public static bool TryGetValueOfOptionString(string option, string value, out string token)
    {
        OptionDecl? decl = GetCommandLineOption(option) ?? GetHarnessOption(option);
        token = "";
        if (decl is null) return false;
        switch (decl.Kind)
        {
            case OptionKind.Enum:
                if (!decl.TryGetEnumValue(value.ToLowerInvariant(), out string v)) return false;
                token = "enum:" + v;
                return true;
            case OptionKind.Boolean:
                switch (value.ToLowerInvariant())
                {
                    case "true": token = "bool:true"; return true;
                    case "false": token = "bool:false"; return true;
                }
                return false;
        }
        token = "string:" + value;
        return true;
    }

    /// <summary>harnessutil.go: getAllValuesForOption.</summary>
    public static IReadOnlyList<string> GetAllValuesForOption(string option)
    {
        OptionDecl? decl = GetCommandLineOption(option);
        if (decl is null) return [];
        switch (decl.Kind)
        {
            case OptionKind.Enum:
                var keys = new string[decl.EnumMap.Length];
                for (int i = 0; i < keys.Length; i++) keys[i] = decl.EnumMap[i].Key;
                return keys;
            case OptionKind.Boolean:
                return ["true", "false"];
        }
        return [];
    }
}
