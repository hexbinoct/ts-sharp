// Ported (partially) from TypeScript v7.1.2: tsc/internal/testutil/harnessutil/harnessutil.go
//   (SetOptionsFromTestConfig, getOptionValue, parseHarnessOption, SkipUnsupportedCompilerOptions,
//    failOnUnsupportedCompilerOptions)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace TsSharp.Baselines.Harness;

/// <summary>
/// The compiler and harness option values of one configured test, as far as the runner needs them before a
/// compiler exists: to reproduce tsgo's Fatal/Skip decisions and to know which baseline kinds apply.
/// Values: enum → token ("enum:&lt;go value&gt;"), boolean → bool, number → int, string → string, list → string[].
/// Keys are the declared option names (e.g. "sourceMap").
/// </summary>
public sealed class EffectiveOptions
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    public bool NoTypesAndSymbols { get; private set; }
    public string CheckOrder { get; private set; } = "";
    public bool NoImplicitReferences { get; private set; }
    public IReadOnlyList<string> LibFiles { get; private set; } = [];

    public void Set(string name, object value) => _values[name] = value;

    public object? Get(string name) => _values.GetValueOrDefault(name);

    /// <summary>Tristate IsTrue().</summary>
    public bool IsTrue(string name) => _values.TryGetValue(name, out object? v) && v is true;

    /// <summary>Tristate IsFalse() (explicitly false).</summary>
    public bool IsFalse(string name) => _values.TryGetValue(name, out object? v) && v is false;

    public string GetString(string name) => _values.TryGetValue(name, out object? v) && v is string s ? s : "";

    /// <summary>True if the enum option <paramref name="name"/> is set to the same value as key <paramref name="key"/>.</summary>
    public bool EnumIs(string name, string key)
    {
        if (!_values.TryGetValue(name, out object? v) || v is not string token) return false;
        OptionDecl? decl = OptionTables.GetCommandLineOption(name);
        return decl is not null && decl.TryGetEnumValue(key, out string value) && token == "enum:" + value;
    }

    // core.CompilerOptions helpers used by the baseline functions
    public bool GetEmitDeclarations() => IsTrue("declaration") || IsTrue("composite");
    public bool GetAreDeclarationMapsEnabled() => IsTrue("declarationMap") && GetEmitDeclarations();

    /// <summary>harnessutil.go: SetOptionsFromTestConfig (allowUnknownOptions = false). Throws
    /// <see cref="HarnessFatalException"/> where Go calls t.Fatalf.</summary>
    public void SetFromTestConfig(IReadOnlyDictionary<string, string> testConfig, string currentDirectory)
    {
        foreach ((string name, string value) in testConfig)
        {
            if (name == "typescriptversion") continue;
            OptionDecl? commandLineOption = OptionTables.GetCommandLineOption(name);
            if (commandLineOption is not null)
            {
                Set(commandLineOption.Name, GetOptionValue(commandLineOption, value, currentDirectory));
                continue;
            }
            OptionDecl? harnessOption = OptionTables.GetHarnessOption(name);
            if (harnessOption is not null)
            {
                ParseHarnessOption(harnessOption.Name, GetOptionValue(harnessOption, value, currentDirectory));
                continue;
            }
            throw new HarnessFatalException($"Unknown compiler option '{name}'.");
        }
    }

    private void ParseHarnessOption(string key, object value)
    {
        switch (key)
        {
            case "noTypesAndSymbols": NoTypesAndSymbols = (bool)value; break;
            case "noImplicitReferences": NoImplicitReferences = (bool)value; break;
            case "libFiles": LibFiles = (string[])value; break;
            case "checkOrder":
                string order = ((string)value).ToLowerInvariant();
                if (Array.IndexOf(OptionTables.CheckOrders, order) < 0) throw new HarnessFatalException($"Unknown check order '{value}'.");
                CheckOrder = order;
                break;
        }
    }

    /// <summary>harnessutil.go: getOptionValue.</summary>
    private static object GetOptionValue(OptionDecl option, string value, string cwd)
    {
        switch (option.Kind)
        {
            case OptionKind.String:
                return option.RootedPath ? Infrastructure.HarnessPath.GetNormalizedAbsolutePath(value, cwd) : value;
            case OptionKind.Number:
                if (!TryGoAtoi(value, out int n)) throw new HarnessFatalException($"Value for option '{option.Name}' must be a number, got: {value}");
                return n;
            case OptionKind.Boolean:
                return value.ToLowerInvariant() switch
                {
                    "true" => true,
                    "false" => false,
                    _ => throw new HarnessFatalException($"Value for option '{option.Name}' must be a boolean, got: {value}"),
                };
            case OptionKind.Enum:
                if (!option.TryGetEnumValue(value.ToLowerInvariant(), out string token)) throw new HarnessFatalException($"Value for option '{option.Name}' must be one of the enum keys, got: {value}");
                return "enum:" + token;
            case OptionKind.List:
            case OptionKind.ListOrElement:
                return ParseListTypeOption(option, value);
            default:
                throw new HarnessFatalException($"Object type options like '{option.Name}' are not supported");
        }
    }

    /// <summary>strconv.Atoi: optional sign followed by ASCII digits, no surrounding space.</summary>
    private static bool TryGoAtoi(string s, out int n) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n);

    /// <summary>
    /// tsoptions.ParseListTypeOption, reduced to what decides success: string lists never fail; enum lists fail on an
    /// element that is not a key of the element enum. (Errors are ignored when the elements are rooted paths, as in
    /// getOptionValue.) TODO(port): replace with TsSharp.Options once tsoptions is ported.
    /// </summary>
    private static string[] ParseListTypeOption(OptionDecl option, string value)
    {
        value = value.Trim();
        if (value.StartsWith('-')) return [];
        if (option.Kind == OptionKind.ListOrElement && !value.Contains(',')) return [value];
        if (value.Length == 0) return [];
        var result = new List<string>();
        bool hasError = false;
        foreach (string raw in value.Split(','))
        {
            if (option.ElementKind == OptionKind.Enum)
            {
                string v = raw.Trim(); // stringutil.IsWhiteSpaceLike
                if (v.Length == 0) continue;
                if (option.TryGetElementEnumValue(v.ToLowerInvariant(), out string token)) result.Add(token);
                else hasError = true;
            }
            else
            {
                if (raw.Length != 0) result.Add(raw);
            }
        }
        if (hasError && !option.ElementRootedPath) throw new HarnessFatalException($"Unknown value '{value}' for compiler option '{option.Name}'");
        return result.ToArray();
    }

    /// <summary>Reads compilerOptions from a tsconfig.json object (best effort, used only for the harness decisions
    /// above; tsgo's real parser lives in tsoptions). Unknown options and invalid values are ignored, like tsconfig
    /// errors are reported as diagnostics rather than failing the test.</summary>
    public void SetFromTsConfigCompilerOptions(JsonElement compilerOptions)
    {
        if (compilerOptions.ValueKind != JsonValueKind.Object) return;
        foreach (JsonProperty p in compilerOptions.EnumerateObject())
        {
            OptionDecl? decl = OptionTables.GetCommandLineOption(p.Name);
            if (decl is null) continue;
            JsonElement v = p.Value;
            switch (decl.Kind)
            {
                case OptionKind.Boolean when v.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    Set(decl.Name, v.GetBoolean());
                    break;
                case OptionKind.String when v.ValueKind == JsonValueKind.String:
                    Set(decl.Name, v.GetString()!);
                    break;
                case OptionKind.Number when v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n):
                    Set(decl.Name, n);
                    break;
                case OptionKind.Enum when v.ValueKind == JsonValueKind.String:
                    if (decl.TryGetEnumValue(v.GetString()!.ToLowerInvariant(), out string token)) Set(decl.Name, "enum:" + token);
                    break;
                case OptionKind.Boolean when v.ValueKind == JsonValueKind.Null:
                case OptionKind.String when v.ValueKind == JsonValueKind.Null:
                case OptionKind.Enum when v.ValueKind == JsonValueKind.Null:
                    _values.Remove(decl.Name);
                    break;
            }
        }
    }

    /// <summary>harnessutil.go: failOnUnsupportedCompilerOptions + SkipUnsupportedCompilerOptions. Returns null when
    /// the configuration runs; otherwise "fatal: ..." or "skip: ...".</summary>
    public string? GetUnsupportedReason()
    {
        if (EnumIs("module", "amd")) return "fatal: unsupported module kind AMD";
        if (GetString("outFile").Length != 0) return "fatal: unsupported outFile";
        if (EnumIs("module", "umd") || EnumIs("module", "system")) return "skip: unsupported module kind";
        if (EnumIs("moduleResolution", "node10") || EnumIs("moduleResolution", "classic")) return "skip: unsupported module resolution kind";
        if (IsFalse("esModuleInterop")) return "skip: esModuleInterop=false is unsupported";
        if (IsFalse("allowSyntheticDefaultImports")) return "skip: allowSyntheticDefaultImports=false is unsupported";
        if (GetString("baseUrl").Length != 0) return "skip: unsupported baseUrl";
        if (EnumIs("target", "es5")) return "skip: unsupported target ES5";
        if (IsFalse("alwaysStrict")) return "skip: alwaysStrict=false is unsupported";
        return null;
    }
}
