// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/userpreferences.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.ModuleSpecifiers;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;

namespace TsSharp.LanguageServices.LsUtil;

/// <summary>Go: a string type; the empty string is <see cref="Unknown"/>.</summary>
public enum QuotePreference : byte
{
    Unknown = 0,
    Auto,
    Double,
    Single,
}

/// <summary>Go: a string type; the empty string is <see cref="Unset"/>.</summary>
public enum WorkspaceSymbolsScope : byte
{
    Unset = 0,
    AllOpenProjects,
    CurrentProject,
}

/// <summary>Go: a string type; the empty string is <see cref="Unknown"/>.</summary>
public enum JsxAttributeCompletionStyle : byte
{
    Unknown = 0,
    Auto,
    Braces,
    None,
}

/// <summary>Go: a string type; <see cref="None"/> is the empty string.</summary>
public enum IncludeInlayParameterNameHints : byte
{
    None = 0,
    All,
    Literals,
}

public enum OrganizeImportsSort : byte
{
    Auto = 0,
    Ordinal,
    OrdinalIgnoreCase,
    Natural,
    NaturalIgnoreCase,
}

/// <summary>Go: a bool type.</summary>
public enum OrganizeImportsCollation : byte
{
    Ordinal = 0,
    Unicode = 1,
}

public enum OrganizeImportsCaseFirst : byte
{
    Default = 0,
    Lower = 1,
    Upper = 2,
}

public enum OrganizeImportsTypeOrder : byte
{
    Auto = 0,
    Last = 1,
    Inline = 2,
    First = 3,
}

/// <summary>
/// Go copies the UserPreferences struct wherever it goes; here it is an immutable object, like
/// <see cref="LsUtil.FormatCodeSettings"/>. <c>new UserPreferences()</c> is Go's zero value, not the defaults. The
/// structs that Go embeds are properties, and what they hold is only reachable through them.
/// </summary>
public sealed partial record UserPreferences
{
    /// <summary>Go: <c>NewDefaultUserPreferences()</c>.</summary>
    public static readonly UserPreferences Default = new()
    {
        FormatCodeSettings = LsUtilities.GetDefaultFormatCodeSettings(),

        AutoClosingTags = Tristate.TSTrue,
        CompleteJSDocs = Tristate.TSTrue,
        GenerateReturnInDocTemplate = Tristate.TSTrue,

        AllowRenameOfImportPath = Tristate.TSTrue,
        ProvideRefactorNotApplicableReason = Tristate.TSTrue,
        FormatEnabled = Tristate.TSTrue,
        ValidateEnabled = Tristate.TSTrue,
        DisplayPartsForJSDoc = Tristate.TSTrue,
        DisableLineTextInReferences = Tristate.TSTrue,
        ReportStyleChecksAsWarnings = Tristate.TSTrue,

        ExcludeLibrarySymbolsInNavTo = Tristate.TSTrue,
        WorkspaceSymbolsScope = WorkspaceSymbolsScope.AllOpenProjects,

        CompletionPreferences = new CompletionPreferences
        {
            IncludeCompletionsForModuleExports = Tristate.TSTrue,
            IncludeCompletionsForImportStatements = Tristate.TSTrue,
        },
    };

    /// <summary>
    /// These preferences with those of <paramref name="config"/> on top: the client's nested settings by their paths,
    /// and any preference by its own name, at the top level or under "unstable".
    /// </summary>
    internal UserPreferences withConfig(Dictionary<string, object?> config)
    {
        UserPreferences p = read(new PreferenceReader(config, raw: true));
        if (config.TryGetValue("unstable", out object? value) && value is Dictionary<string, object?> unstable)
        {
            p = p.read(new PreferenceReader(unstable, raw: true));
        }
        p = p.read(new PreferenceReader(config, raw: false));
        return p with { CustomConfigFileName = normalizeCustomConfigFileName(p.CustomConfigFileName) };
    }

    private static string normalizeCustomConfigFileName(string name)
    {
        name = name.Trim();
        return name.AsSpan().ContainsAny('/', '\\') || name is ".." or "." ? "" : name;
    }

    /// <summary>Go: <c>UnmarshalJSONFrom</c>, after its first step (the client's preferences come parsed).</summary>
    public static UserPreferences FromConfig(Dictionary<string, object?> config) => Default.withConfig(config);

    /// <summary>Go: <c>MarshalJSONTo</c>, before its last step: the settings as a client would send them.</summary>
    public Dictionary<string, object?> ToConfig()
    {
        var config = new Dictionary<string, object?>();
        write(new PreferenceWriter(config));
        return config;
    }

    /// <summary>
    /// IsATADisabled returns whether Automatic Type Acquisition is disabled based on user preferences.
    /// It checks the unified setting (tsserver.automaticTypeAcquisition.enabled) first,
    /// then falls back to the deprecated setting (disableAutomaticTypeAcquisition).
    /// </summary>
    public bool IsATADisabled() => AutomaticTypeAcquisitionEnabled.IsUnknown()
        ? DisableAutomaticTypeAcquisition.IsTrue()
        : !AutomaticTypeAcquisitionEnabled.IsTrue();

    public ModuleSpecifiers.UserPreferences ModuleSpecifierPreferences() => new()
    {
        ImportModuleSpecifierPreference = ImportModuleSpecifierPreference,
        ImportModuleSpecifierEnding = ImportModuleSpecifierEnding,
        AutoImportSpecifierExcludeRegexes = AutoImportSpecifierExcludeRegexes,
    };

    public SpecMatcher? ParsedAutoImportFileExcludePatterns(CaseSensitivity caseSensitivity) =>
        VfsMatchUtil.NewSpecMatcher<string>(AutoImportFileExcludePatterns, default, Usage.UsageExclude, caseSensitivity);

    public bool IsModuleSpecifierExcluded(string moduleSpecifier) =>
        ModuleSpecifiersUtil.IsExcludedByRegex(moduleSpecifier, AutoImportSpecifierExcludeRegexes);

    /// <summary>
    /// The preferences from the client's configuration: a section name ("editor", "js/ts", ...) to its settings.
    /// </summary>
    public static UserPreferences ParseUserPreferences(Dictionary<string, object?> items)
    {
        UserPreferences prefs = Default;
        // Apply editor settings first (tabSize, indentSize, etc.) as raw-name defaults,
        // then overlay language-specific settings with increasing precedence:
        // editor < javascript < typescript < js/ts
        if (items.GetValueOrDefault("editor") is Dictionary<string, object?> editorSettings)
        {
            var normalizedSettings = new Dictionary<string, object?>(editorSettings);
            if (normalizedSettings.TryGetValue("tabSize", out object? tabSize))
            {
                normalizedSettings.TryAdd("indentSize", tabSize);
            }
            if (normalizedSettings.TryGetValue("insertSpaces", out object? insertSpaces))
            {
                normalizedSettings.TryAdd("convertTabsToSpaces", insertSpaces);
            }
            prefs = prefs.withConfig(new Dictionary<string, object?> { ["unstable"] = normalizedSettings });
        }
        // Apply javascript, then typescript, then js/ts (highest precedence).
        foreach (string section in (ReadOnlySpan<string>)["javascript", "typescript", "js/ts"])
        {
            if (items.GetValueOrDefault(section) is Dictionary<string, object?> settings)
            {
                prefs = prefs.withConfig(settings);
            }
        }
        return prefs;
    }
}

/// <summary>The names of an enum's values in the settings, and what an unknown one means.</summary>
internal sealed class PreferenceEnum<T>((string name, T value)[] values, T fallback)
{
    public T Parse(object? value)
    {
        if (value is string s)
        {
            s = StringUtil.GoToLower(s);
            foreach ((string name, T result) in values)
            {
                if (name.Equals(s, StringComparison.OrdinalIgnoreCase))
                {
                    return result;
                }
            }
        }
        return fallback;
    }

    public string? NameOf(T value)
    {
        foreach ((string name, T candidate) in values)
        {
            if (EqualityComparer<T>.Default.Equals(candidate, value))
            {
                return name;
            }
        }
        return null;
    }
}

/// <summary>
/// Reads preferences from the client's settings: by their own names (<paramref name="raw"/>; Go: applyRawPreferences), or
/// by their paths in the editor's configuration (the rest of Go's withConfig). A setting that is missing or null leaves
/// the preference as it is.
/// </summary>
internal readonly ref struct PreferenceReader(Dictionary<string, object?> config, bool raw)
{
    private bool TryGet(string name, string? path, string? fallbackPath, out object? value)
    {
        if (raw)
        {
            return config.TryGetValue(name, out value);
        }
        value = null;
        return path is not null && TryGetPath(path, out value) || fallbackPath is not null && TryGetPath(fallbackPath, out value);
    }

    private bool TryGetPath(ReadOnlySpan<char> path, out object? value)
    {
        const string Invert = ",invert";
        bool invert = path.EndsWith(Invert);
        if (invert)
        {
            path = path[..^Invert.Length];
        }
        value = config;
        foreach (Range part in path.Split('.'))
        {
            if (value is not Dictionary<string, object?> settings || !settings.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path[part], out value))
            {
                value = null;
                return false;
            }
        }
        if (invert && value is bool b)
        {
            value = !b;
        }
        return true;
    }

    public Tristate Tristate(string name, string? path, string? fallbackPath, Tristate current) =>
        TryGet(name, path, fallbackPath, out object? value) && value is not null ? parsePreferenceTristate(value) : current;

    private static Tristate parsePreferenceTristate(object? value) => value is bool b ? CoreUtil.BoolToTristate(b) : Core.Tristate.TSUnknown;

    public Tristate OrganizeImportsCaseSensitivity(string name, string? path, string? fallbackPath, Tristate current)
    {
        if (raw)
        {
            return Tristate(name, path, fallbackPath, current);
        }
        // As in Go, null is not skipped here: it makes the preference unknown.
        return TryGet(name, path, fallbackPath, out object? value) ? parseOrganizeImportsCaseSensitivity(value) : current;
    }

    private static Tristate parseOrganizeImportsCaseSensitivity(object? value)
    {
        if (value is string s)
        {
            switch (StringUtil.GoToLower(s))
            {
                case "caseinsensitive":
                    return Core.Tristate.TSTrue;
                case "casesensitive":
                    return Core.Tristate.TSFalse;
            }
        }
        return parsePreferenceTristate(value);
    }

    public bool Boolean(string name, string? path, string? fallbackPath, bool current) =>
        TryGet(name, path, fallbackPath, out object? value) && value is bool b ? b : current;

    public int Integer(string name, string? path, string? fallbackPath, int current)
    {
        TryGet(name, path, fallbackPath, out object? value);
        return value switch
        {
            int i => i,
            double d => (int)d,
            _ => current,
        };
    }

    public string String(string name, string? path, string? fallbackPath, string current) =>
        TryGet(name, path, fallbackPath, out object? value) && value is string s ? s : current;

    public string[]? Strings(string name, string? path, string? fallbackPath, string[]? current)
    {
        if (!TryGet(name, path, fallbackPath, out object? value) || value is not object?[] values)
        {
            return current;
        }
        var result = new List<string>(values.Length);
        foreach (object? item in values)
        {
            if (item is string s)
            {
                result.Add(s);
            }
        }
        return [.. result];
    }

    public T Enum<T>(string name, string? path, string? fallbackPath, PreferenceEnum<T> values, T current) =>
        TryGet(name, path, fallbackPath, out object? value) && value is not null ? values.Parse(value) : current;
}

/// <summary>Writes preferences to where <see cref="PreferenceReader"/> finds them. Those that are not set are left out.</summary>
internal readonly ref struct PreferenceWriter(Dictionary<string, object?> config)
{
    private void Set(string path, object value)
    {
        Dictionary<string, object?> current = config;
        int start = 0;
        for (int dot; (dot = path.IndexOf('.', start)) >= 0; start = dot + 1)
        {
            string part = path[start..dot];
            if (current.GetValueOrDefault(part) is not Dictionary<string, object?> next)
            {
                next = [];
                current[part] = next;
            }
            current = next;
        }
        current[path[start..]] = value;
    }

    public void Tristate(string path, Tristate value, bool invert = false)
    {
        if (value.IsTrue() || value.IsFalse())
        {
            Set(path, value.IsTrue() != invert);
        }
    }

    public void Boolean(string path, bool value) => Set(path, value);

    public void Integer(string path, int value)
    {
        if (value != 0)
        {
            Set(path, value);
        }
    }

    public void String(string path, string value)
    {
        if (value != "")
        {
            Set(path, value);
        }
    }

    public void Strings(string path, string[]? value)
    {
        if (value is not null)
        {
            Set(path, value.Clone());
        }
    }

    public void Enum<T>(string path, PreferenceEnum<T> values, T value, bool always = false)
    {
        if (values.NameOf(value) is { } name && (always || !EqualityComparer<T>.Default.Equals(value, default)))
        {
            Set(path, name);
        }
    }
}
