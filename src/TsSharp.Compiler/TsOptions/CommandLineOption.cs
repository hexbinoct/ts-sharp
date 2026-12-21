// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/commandlineoption.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Collections;
using TsSharp.DiagnosticMessages;
using TsSharp.TsPath;

namespace TsSharp.TsOptions;

/// <summary>
/// Go: <c>CommandLineOptionKind</c> (a string type). The Go string value of each kind is available through
/// <see cref="CommandLineOptionKindExtensions.AsString"/> (it is user-visible in diagnostics).
/// </summary>
public enum CommandLineOptionKind : byte
{
    String,
    Number,
    Boolean,
    Object,
    List,
    ListOrElement,
    Enum, // map
}

public static class CommandLineOptionKindExtensions
{
    /// <summary>Go: <c>string(kind)</c>.</summary>
    public static string AsString(this CommandLineOptionKind kind) => kind switch
    {
        CommandLineOptionKind.String => "string",
        CommandLineOptionKind.Number => "number",
        CommandLineOptionKind.Boolean => "boolean",
        CommandLineOptionKind.Object => "object",
        CommandLineOptionKind.List => "list",
        CommandLineOptionKind.ListOrElement => "listOrElement",
        CommandLineOptionKind.Enum => "enum",
        _ => throw new InvalidOperationException("unknown CommandLineOptionKind " + (int)kind),
    };
}

/// <summary>Go: <c>CommandLineOptionPathKind</c> (uint8, iota).</summary>
public enum CommandLineOptionPathKind : byte
{
    None = 0,
    File = 1,
    Directory = 2,
    FileOrDirectory = 3,
    SourceMapLocation = 4,
    FileSpec = 5,
    PathPattern = 6,
    ResolvedPathPattern = 7,
    ConfigLocator = 8,
}

public static class CommandLineOptionPathKindExtensions
{
    /// <summary>Go: <c>CommandLineOptionPathKind.IsRooted</c>.</summary>
    public static bool IsRooted(this CommandLineOptionPathKind k) => k switch
    {
        CommandLineOptionPathKind.File or
        CommandLineOptionPathKind.Directory or
        CommandLineOptionPathKind.FileOrDirectory or
        CommandLineOptionPathKind.ResolvedPathPattern => true,
        _ => false,
    };

    /// <summary>Go: <c>CommandLineOptionPathKind.IsFileSystemPath</c>.</summary>
    public static bool IsFileSystemPath(this CommandLineOptionPathKind k) => k switch
    {
        CommandLineOptionPathKind.File or
        CommandLineOptionPathKind.Directory or
        CommandLineOptionPathKind.FileOrDirectory => true,
        _ => false,
    };
}

/// <summary>Go: <c>extraValidation</c> (a string type with the single value "locale").</summary>
internal enum ExtraValidation : byte
{
    None,
    Locale, // Go: extraValidationLocale = "locale"
}

/// <summary>Go: <c>type CommandLineOption struct</c>.</summary>
public sealed class CommandLineOption
{
    public string Name = "";
    public string ShortName = "";
    public CommandLineOptionKind Kind;

    // used in parsing
    public CommandLineOptionPathKind PathKind;
    public bool IsFilePath;
    public bool IsTSConfigOnly;
    public bool IsCommandLineOnly;

    // used in output
    public Message? Description;
    public object? DefaultValueDescription;
    public bool ShowInSimplifiedHelpView;

    // used in output in serializing and generate tsconfig
    public Message? Category;

    // What kind of extra validation `validateJsonOptionValue` should do
    internal ExtraValidation ExtraValidation;

    // checks that option with number type has value >= minValue
    internal int MinValue;

    // used for CommandLineOptionTypeList
    internal bool ListPreserveFalsyValues;

    // used for compilerOptionsDeclaration
    public CommandLineOptionNameMap? ElementOptions;

    /// <summary>Go: <c>(*CommandLineOption).DeprecatedKeys</c>.</summary>
    public Set<string>? DeprecatedKeys()
    {
        if (Kind != CommandLineOptionKind.Enum)
        {
            return null;
        }
        return TsOptionsUtil.CommandLineOptionDeprecated.TryGetValue(Name, out Set<string>? keys) ? keys : null;
    }

    /// <summary>Go: <c>(*CommandLineOption).EnumMap</c>.</summary>
    public OrderedMap<string, object?>? EnumMap()
    {
        if (Kind != CommandLineOptionKind.Enum)
        {
            return null;
        }
        return TsOptionsUtil.CommandLineOptionEnumMap.TryGetValue(Name, out OrderedMap<string, object?>? map) ? map : null;
    }

    /// <summary>Go: <c>(*CommandLineOption).Elements</c>.</summary>
    public CommandLineOption? Elements()
    {
        if (Kind != CommandLineOptionKind.List && Kind != CommandLineOptionKind.ListOrElement)
        {
            return null;
        }
        return TsOptionsUtil.CommandLineOptionElements.TryGetValue(Name, out CommandLineOption? element) ? element : null;
    }

    /// <summary>Go: <c>(*CommandLineOption).DisallowNullOrUndefined</c>.</summary>
    public bool DisallowNullOrUndefined() => Name == "extends";

    public override string ToString() => "--" + Name;
}

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>PathValueAsString</c>.</summary>
    public static (string value, bool ok) PathValueAsString(object? value) => value switch
    {
        RootedFilePath p => (p.AsString(), true),
        RootedDirectoryPath p => (p.AsString(), true),
        RootedPath p => (p.AsString(), true),
        SourceMapLocation p => (p.AsString(), true),
        _ => ("", false),
    };

    /// <summary>Go: <c>PathValuesAsStrings</c>.</summary>
    public static (string[]? values, bool ok) PathValuesAsStrings(object? value)
    {
        switch (value)
        {
            case RootedFilePath[] files:
            {
                var result = new string[files.Length];
                for (int i = 0; i < files.Length; i++)
                {
                    result[i] = files[i].AsString();
                }
                return (result, true);
            }
            case RootedDirectoryPath[] directories:
            {
                var result = new string[directories.Length];
                for (int i = 0; i < directories.Length; i++)
                {
                    result[i] = directories[i].AsString();
                }
                return (result, true);
            }
            default:
                return (null, false);
        }
    }
}
