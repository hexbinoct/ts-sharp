// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/showconfig_test.go
// reflectedSerializeCompilerOptions walks the C# CompilerOptions fields (GoReflect) as the Go version walks the struct.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Tests.TestUtil;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.TsOptions;

public class ShowConfigTests
{
    /// <summary>Preserve the reflection-based serializer as an independent check of generated serialization.</summary>
    private static OrderedMap<string, object?> ReflectedSerializeCompilerOptions(CompilerOptions options, RootedFilePath configFilePath, CaseSensitivity caseSensitivity)
    {
        var result = CollectionsUtil.NewOrderedMapWithSizeHint<string, object?>(32);
        RootedDirectoryPath configDir = configFilePath.Directory();
        foreach (GoField field in GoReflect.CompilerOptionFields)
        {
            CommandLineOption? option = TsOptionsUtil.CommandLineCompilerOptionsMap.Get(field.Name);
            if (option is null || option.Category == Diagnostics.Command_line_Options || option.Category == Diagnostics.Output_Formatting)
            {
                continue;
            }
            object? value = field.Get(options);
            if (field.IsZero(options))
            {
                continue;
            }
            if (option.EnumMap() is { } enumMap)
            {
                long fieldInt = Convert.ToInt64(value);
                foreach (KeyValuePair<string, object?> entry in enumMap.Entries())
                {
                    if (Convert.ToInt64(entry.Value) == fieldInt)
                    {
                        result.Set(option.Name, entry.Key);
                        break;
                    }
                }
                continue;
            }
            switch (option.Kind)
            {
                case CommandLineOptionKind.ListOrElement:
                    Debug.Assert(false, "listOrElement option should not reach serialization");
                    break;
                case CommandLineOptionKind.List:
                {
                    CommandLineOption? element = option.Elements();
                    if (element is not null)
                    {
                        if (element.PathKind.IsRooted())
                        {
                            (string[]? values, bool ok) = TsOptionsUtil.PathValuesAsStrings(value);
                            if (ok)
                            {
                                var relative = new string[values!.Length];
                                for (int j = 0; j < values.Length; j++)
                                {
                                    relative[j] = "";
                                    if (values[j] != "")
                                    {
                                        relative[j] = TsOptionsUtil.SerializeCompilerOptionPath(TsPathUtil.ToRootedFilePath(values[j], configDir).AsPath(), configFilePath, caseSensitivity);
                                    }
                                }
                                result.Set(option.Name, relative);
                                continue;
                            }
                        }
                        if (element.EnumMap() is { } elementEnumMap)
                        {
                            if (value is not string[] items)
                            {
                                result.Set(option.Name, value);
                                continue;
                            }
                            var serialized = new List<string>(items.Length);
                            foreach (string item in items)
                            {
                                string serializedItem = item;
                                foreach (KeyValuePair<string, object?> entry in elementEnumMap.Entries())
                                {
                                    if (entry.Value is string enumValue && enumValue == item)
                                    {
                                        serializedItem = entry.Key;
                                        break;
                                    }
                                }
                                serialized.Add(serializedItem);
                            }
                            result.Set(option.Name, serialized.ToArray());
                            continue;
                        }
                    }
                    result.Set(option.Name, value);
                    break;
                }
                case CommandLineOptionKind.String:
                    if (option.PathKind.IsRooted())
                    {
                        (string path, bool ok) = TsOptionsUtil.PathValueAsString(value);
                        if (ok)
                        {
                            value = TsOptionsUtil.SerializeCompilerOptionPath(TsPathUtil.ToRootedFilePath(path, configDir).AsPath(), configFilePath, caseSensitivity);
                        }
                    }
                    result.Set(option.Name, value);
                    break;
                case CommandLineOptionKind.Boolean:
                {
                    var tristate = (Tristate)value!;
                    if (tristate.IsTrue())
                    {
                        result.Set(option.Name, true);
                    }
                    else if (tristate.IsFalse())
                    {
                        result.Set(option.Name, false);
                    }
                    break;
                }
                default:
                    result.Set(option.Name, value);
                    break;
            }
        }
        return result;
    }

    private static readonly RootedFilePath s_configFilePath = (RootedFilePath)"/project/tsconfig.json";

    private static void Check(CompilerOptions options)
    {
        OrderedMap<string, object?> got = TsOptionsUtil.SerializeCompilerOptions(options, s_configFilePath, CaseSensitivity.CaseSensitive);
        OrderedMap<string, object?> want = ReflectedSerializeCompilerOptions(options, s_configFilePath, CaseSensitivity.CaseSensitive);
        want.Delete("listFiles");
        want.Delete("listEmittedFiles");
        if (!GoReflect.DeepEqual(got, want))
        {
            var errors = new List<string> { $"Serialization differs:\ngot keys: {string.Join(",", got.KeysSpan.ToArray())}\nwant keys: {string.Join(",", want.KeysSpan.ToArray())}" };
            foreach (KeyValuePair<string, object?> entry in want.Entries())
            {
                object? actual = got.GetOrZero(entry.Key);
                if (!GoReflect.DeepEqual(actual, entry.Value))
                {
                    errors.Add($"{entry.Key}: got {actual}, want {entry.Value}");
                }
            }
            Assert.Fail(string.Join("\n", errors));
        }
    }

    private static List<object?> ShowConfigValues(GoField field)
    {
        List<object?> values = CompilerOptionsTests.CompilerOptionTestValues(field);
        if (TsOptionsUtil.CommandLineCompilerOptionsMap.Get(field.Name) is { } option && option.EnumMap() is { } enumMap)
        {
            foreach (object? value in enumMap.Values())
            {
                values.Add(value);
            }
        }
        switch (field.Kind)
        {
            case GoKind.Int32:
                values.Add(Enum.ToObject(field.Type, -1));
                break;
            case GoKind.Uint8:
                values.Add((Tristate)255);
                break;
            case GoKind.String:
                foreach (string value in new[] { "/project/src", "../other", "./local" })
                {
                    values.Add(GoReflect.ConvertString(value, field.Type));
                }
                break;
        }
        if (field.Kind == GoKind.Slice && GoReflect.KindOf(field.Type.GetElementType()!) == GoKind.String)
        {
            string[] items = ["lib.es2015.d.ts", "lib.es2016.d.ts", "unknown", "/project/types"];
            Array value = GoReflect.MakeSlice(field.Type, items.Length);
            for (int i = 0; i < items.Length; i++)
            {
                value.SetValue(GoReflect.ConvertString(items[i], field.Type.GetElementType()!), i);
            }
            values.Add(value);
        }
        return values;
    }

    [Theory]
    [MemberData(nameof(CompilerOptionsTests.CompilerOptionFieldNames), MemberType = typeof(CompilerOptionsTests))]
    public void TestShowConfigSerialization(string fieldName)
    {
        GoField field = GoReflect.CompilerOptionField(fieldName);
        foreach (object? value in ShowConfigValues(field))
        {
            var options = new CompilerOptions();
            field.Set(options, value);
            Check(options);
        }
    }

    [Fact]
    public void TestShowConfigSerializationAllOptions()
    {
        Check(new CompilerOptions());
        var allOptions = new CompilerOptions();
        foreach (GoField field in GoReflect.CompilerOptionFields)
        {
            List<object?> values = ShowConfigValues(field);
            field.Set(allOptions, values[^1]);
        }
        Check(allOptions);
        var paths = new OrderedMap<string, string[]?>();
        paths.Set("@/*", ["./src/*", "../shared/*"]);
        paths.Set("empty", []);
        Check(new CompilerOptions
        {
            Paths = paths,
            Plugins = [new PluginImport("plugin")],
            MaxNodeModuleJsDepth = 0,
        });
    }

    public static TheoryData<string> EnumOptionNames()
    {
        var data = new TheoryData<string>();
        foreach (CommandLineOption option in TsOptionsUtil.OptionsDeclarations)
        {
            if (option.EnumMap() is not null)
            {
                data.Add(option.Name);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(EnumOptionNames))]
    public void TestShowConfigEnumSerialization(string optionName)
    {
        CommandLineOption option = TsOptionsUtil.CommandLineCompilerOptionsMap.Get(optionName)!;
        var seen = new Dictionary<object, string>();
        foreach (KeyValuePair<string, object?> entry in option.EnumMap()!.Entries())
        {
            seen.TryAdd(entry.Value!, entry.Key);
            string got = TsOptionsUtil.SerializeCompilerOptionEnum(entry.Value);
            Assert.True(got == seen[entry.Value!], $"{entry.Value}: got \"{got}\", want first alias \"{seen[entry.Value!]}\"");
        }
    }
}
