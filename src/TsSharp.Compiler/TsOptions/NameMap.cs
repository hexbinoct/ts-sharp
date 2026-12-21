// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/namemap.go
//   (plus the CommandLineOptionNameMap type and commandLineOptionsToMap from tsconfigparsing.go)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>type NameMap struct</c>.</summary>
public sealed class NameMap
{
    private readonly OrderedMap<string, CommandLineOption> _optionsNames;
    private readonly Dictionary<string, string> _shortOptionNames;

    internal NameMap(OrderedMap<string, CommandLineOption> optionsNames, Dictionary<string, string> shortOptionNames)
    {
        _optionsNames = optionsNames;
        _shortOptionNames = shortOptionNames;
    }

    /// <summary>Go: <c>(*NameMap).Get</c>.</summary>
    public CommandLineOption? Get(string name) => _optionsNames.GetOrZero(StringUtil.GoToLower(name));

    /// <summary>Go: <c>(*NameMap).GetFromShort</c> — returns the option only if shortName is a valid short option.</summary>
    public CommandLineOption? GetFromShort(string shortName)
    {
        if (!_shortOptionNames.TryGetValue(shortName, out string? name))
        {
            return null;
        }
        return Get(name);
    }

    /// <summary>Go: <c>(*NameMap).GetOptionDeclarationFromName</c>.</summary>
    public CommandLineOption? GetOptionDeclarationFromName(string optionName, bool allowShort)
    {
        optionName = StringUtil.GoToLower(optionName);
        // Try to translate short option names to their full equivalents.
        if (allowShort)
        {
            if (_shortOptionNames.TryGetValue(optionName, out string? full) && full != "")
            {
                optionName = full;
            }
        }
        return Get(optionName);
    }
}

/// <summary>
/// Go: <c>type CommandLineOptionNameMap map[string]*CommandLineOption</c> (tsconfigparsing.go). Each option is stored
/// under its name and its lowercased name.
/// </summary>
public sealed class CommandLineOptionNameMap
{
    internal readonly Dictionary<string, CommandLineOption> M;

    internal CommandLineOptionNameMap(Dictionary<string, CommandLineOption> m) => M = m;

    /// <summary>Go: <c>CommandLineOptionNameMap.Get</c> — exact name first, then the lowercased name.</summary>
    public CommandLineOption? Get(string name)
    {
        if (M.TryGetValue(name, out CommandLineOption? opt))
        {
            return opt;
        }
        return M.TryGetValue(StringUtil.GoToLower(name), out opt) ? opt : null;
    }

    /// <summary>Go: <c>CommandLineOptionNameMap.GetSpellingSuggestion</c>.</summary>
    public CommandLineOption? GetSpellingSuggestion(string name) =>
        // Go iterates map values in random order; the comparison tie-break makes the result order-independent.
        CoreUtil.GetSpellingSuggestion(
            name,
            M.Values,
            static (CommandLineOption option) => option.Name,
            static (CommandLineOption a, CommandLineOption b) => StringUtil.CompareCodePoints(a.Name, b.Name));
}

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>CompilerNameMap</c>.</summary>
    public static NameMap CompilerNameMap => NameMapHolder.CompilerNameMap;

    /// <summary>Go: <c>BuildNameMap</c>.</summary>
    public static NameMap BuildNameMap => NameMapHolder.BuildNameMap;

    private static class NameMapHolder
    {
        internal static readonly NameMap CompilerNameMap = GetNameMapFromList(OptionsDeclarations);
        internal static readonly NameMap BuildNameMap = GetNameMapFromList(BuildOpts);
    }

    /// <summary>Go: <c>GetNameMapFromList</c>.</summary>
    public static NameMap GetNameMapFromList(ReadOnlySpan<CommandLineOption> optDecls)
    {
        var optionsNames = CollectionsUtil.NewOrderedMapWithSizeHint<string, CommandLineOption>(optDecls.Length);
        var shortOptionNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (CommandLineOption option in optDecls)
        {
            optionsNames.Set(StringUtil.GoToLower(option.Name), option);
            if (option.ShortName != "")
            {
                shortOptionNames[option.ShortName] = option.Name;
            }
        }
        return new NameMap(optionsNames, shortOptionNames);
    }

    /// <summary>Go: <c>commandLineOptionsToMap</c> (tsconfigparsing.go).</summary>
    internal static CommandLineOptionNameMap CommandLineOptionsToMap(ReadOnlySpan<CommandLineOption> compilerOptions)
    {
        var result = new Dictionary<string, CommandLineOption>(compilerOptions.Length * 2, StringComparer.Ordinal);
        foreach (CommandLineOption option in compilerOptions)
        {
            result[option.Name] = option;
            result[StringUtil.GoToLower(option.Name)] = option;
        }
        return new CommandLineOptionNameMap(result);
    }

    /// <summary>Go: <c>CommandLineCompilerOptionsMap</c> (tsconfigparsing.go).</summary>
    public static CommandLineOptionNameMap CommandLineCompilerOptionsMap => CompilerOptionsMapHolder.Value;

    private static class CompilerOptionsMapHolder
    {
        internal static readonly CommandLineOptionNameMap Value = CommandLineOptionsToMap(OptionsDeclarations);
    }
}
