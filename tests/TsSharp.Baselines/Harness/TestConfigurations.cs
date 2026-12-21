// Ported from TypeScript v7.1.2: tsc/internal/testutil/harnessutil/harnessutil.go
//   (GetFileBasedTestConfigurations, splitOptionValues, getFileBasedTestConfigurationDescription,
//    computeFileBasedTestConfigurationVariations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;

namespace TsSharp.Baselines.Harness;

/// <summary>Raised where the Go harness calls t.Fatal / t.Fatalf: the test (or configuration) produces no baselines.</summary>
public sealed class HarnessFatalException(string message) : Exception(message);

/// <summary>One configuration of a test: option name (lower case) → value as written. <see cref="Name"/> is the
/// description used in baseline names ("module=commonjs,target=es2015"), empty when nothing varies.</summary>
public sealed record NamedTestConfiguration(string Name, Dictionary<string, string> Config);

public static class TestConfigurations
{
    private const int MaxVariations = 25;

    /// <summary>harnessutil.go: GetFileBasedTestConfigurations. Unlike Go (map iteration order) the result is
    /// sorted by name, so callers see a deterministic order.</summary>
    public static List<NamedTestConfiguration> GetFileBasedTestConfigurations(
        IReadOnlyDictionary<string, string> settings, IReadOnlySet<string> varyByOptions)
    {
        var optionEntries = new List<(string Option, List<string> Entries)>();
        int variationCount = 1;
        var nonVaryingOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string option, string value) in settings)
        {
            if (varyByOptions.Contains(option))
            {
                List<string> entries = SplitOptionValues(value, option);
                if (entries.Count > 1)
                {
                    variationCount *= entries.Count;
                    if (variationCount > MaxVariations) throw new HarnessFatalException("Provided test options exceeded the maximum number of variations");
                    optionEntries.Add((option, entries));
                }
                else if (entries.Count == 1)
                {
                    nonVaryingOptions[option] = entries[0];
                }
            }
            else
            {
                // Variation is not supported for the option
                nonVaryingOptions[option] = value;
            }
        }

        var configurations = new List<NamedTestConfiguration>();
        if (optionEntries.Count > 0)
        {
            foreach (Dictionary<string, string> varyingConfig in ComputeVariations(optionEntries))
            {
                string description = GetDescription(varyingConfig);
                foreach ((string k, string v) in nonVaryingOptions) varyingConfig[k] = v;
                configurations.Add(new NamedTestConfiguration(description, varyingConfig));
            }
        }
        else if (nonVaryingOptions.Count > 0)
        {
            configurations.Add(new NamedTestConfiguration("", nonVaryingOptions));
        }
        configurations.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return configurations;
    }

    /// <summary>harnessutil.go: getFileBasedTestConfigurationDescription — keys sorted, "key=lower(value)" joined by ','.</summary>
    public static string GetDescription(Dictionary<string, string> config)
    {
        var keys = new List<string>(config.Keys);
        keys.Sort(string.CompareOrdinal);
        var sb = new StringBuilder();
        for (int i = 0; i < keys.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(keys[i]).Append('=').Append(config[keys[i]].ToLowerInvariant());
        }
        return sb.ToString();
    }

    /// <summary>harnessutil.go: splitOptionValues. Handles "*" (all values of an enum/boolean option) and exclusions
    /// ("-x" / "!x"), deduplicating by normalized value (the first spelling seen is kept).</summary>
    public static List<string> SplitOptionValues(string value, string option)
    {
        if (value.Length == 0) return [];
        bool star = false;
        var includes = new List<string>();
        var excludes = new List<string>();
        foreach (string raw in value.Split(','))
        {
            string s = raw.Trim();
            if (s.Length == 0) continue;
            if (s == "*") star = true;
            else if (s.StartsWith('-') || s.StartsWith('!')) excludes.Add(s[1..]);
            else includes.Add(s);
        }
        if (includes.Count == 0 && !star && excludes.Count == 0) return [];

        // Dedupe the variations by their normalized values (insertion-ordered; Go's order is random and irrelevant).
        var variationKeys = new List<string>();
        var variations = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string include)
        {
            string token = GetValueOfOptionString(option, include);
            if (variations.TryAdd(token, include)) variationKeys.Add(token);
        }
        foreach (string include in includes) Add(include);

        IReadOnlyList<string> allValues = OptionTables.GetAllValuesForOption(option);
        if (star && allValues.Count > 0)
        {
            foreach (string include in allValues) Add(include);
        }

        foreach (string exclude in excludes)
        {
            // An unrecognized excluded value (e.g. a removed option value like "es3") is skipped.
            if (!OptionTables.TryGetValueOfOptionString(option, exclude, out string token)) continue;
            variations.Remove(token);
        }

        if (variations.Count == 0) throw new InvalidOperationException($"Variations in test option '@{option}' resulted in an empty set.");
        var result = new List<string>(variations.Count);
        foreach (string key in variationKeys)
        {
            if (variations.TryGetValue(key, out string? kept)) result.Add(kept);
        }
        return result;
    }

    private static string GetValueOfOptionString(string option, string value)
    {
        if (!OptionTables.TryGetValueOfOptionString(option, value, out string token))
        {
            throw new HarnessFatalException($"Unknown value '{value}' for option '{option}'");
        }
        return token;
    }

    /// <summary>harnessutil.go: computeFileBasedTestConfigurationVariations (cartesian product).</summary>
    private static List<Dictionary<string, string>> ComputeVariations(List<(string Option, List<string> Entries)> optionEntries)
    {
        var configurations = new List<Dictionary<string, string>>();
        var state = new Dictionary<string, string>(StringComparer.Ordinal);
        void Worker(int index)
        {
            if (index >= optionEntries.Count)
            {
                configurations.Add(new Dictionary<string, string>(state, StringComparer.Ordinal));
                return;
            }
            (string key, List<string> entries) = optionEntries[index];
            foreach (string entry in entries)
            {
                state[key] = entry;
                Worker(index + 1);
            }
        }
        Worker(0);
        return configurations;
    }
}
