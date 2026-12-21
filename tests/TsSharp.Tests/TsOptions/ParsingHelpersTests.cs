// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/parsinghelpers_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// TestMergeCompilerOptions (a reflection sweep over every CompilerOptions field with generated test values) is not
// ported yet.
using System;
using System.Collections.Generic;
using System.Reflection;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Json;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Tests.TsOptions;

[CollectionDefinition(nameof(TsOptionsGlobalStateCollection), DisableParallelization = true)]
public sealed class TsOptionsGlobalStateCollection;

/// <summary>Go: TestConvertJsonOptionNumericList — modifies the element declaration map, so it runs alone.</summary>
[Collection(nameof(TsOptionsGlobalStateCollection))]
public class ParsingHelpersGlobalStateTests
{
    [Fact]
    public void TestConvertJsonOptionNumericList()
    {
        const string name = "testNumericList";
        TsOptionsUtil.CommandLineOptionElements[name] = new CommandLineOption { Name = name, Kind = CommandLineOptionKind.Number };
        try
        {
            foreach (bool preserve in new[] { false, true })
            {
                var option = new CommandLineOption { Name = name, Kind = CommandLineOptionKind.List, ListPreserveFalsyValues = preserve };
                object?[] values = [0.0, 1.0, -1.0, Math.CopySign(0.0, -1.0), null];
                (object?[]? got, List<Diagnostic>? errors) = TsOptionsUtil.ConvertJsonOptionOfListType(option, values, (RootedDirectoryPath)"/project", null, null, null);
                Assert.Equal(0, errors?.Count ?? 0);
                object?[] expected = [1.0, -1.0];
                if (preserve)
                {
                    expected = values;
                }
                Assert.NotNull(got);
                Assert.Equal(expected.Length, got.Length);
                for (int i = 0; i < expected.Length; i++)
                {
                    // Go: reflect.DeepEqual on float64 (-0 equals 0, and NaN never occurs here).
                    Assert.Equal(expected[i], got[i]);
                }
            }
        }
        finally
        {
            TsOptionsUtil.CommandLineOptionElements.Remove(name);
        }
    }
}

public class ParsingHelpersTests
{
    [Theory]
    [InlineData("{}", false)]
    [InlineData("{}", true)]
    [InlineData("{\"customSetting\":true,\"files\":[\"index.ts\"]}", false)]
    [InlineData("{\"customSetting\":true,\"files\":[\"index.ts\"]}", true)]
    public void TestParseConfigCircularityPreservesRaw(string text, bool fromSource)
    {
        var fileName = (RootedFilePath)"/project/tsconfig.json";
        var path = (PathKey)"/project/tsconfig.json";
        IFS fs = TsOptionsTestUtil.NewVFS([], CaseSensitivity.CaseSensitive);
        (object? value, List<Diagnostic>? errors) = TsOptionsUtil.ParseConfigFileTextToJson(fileName, path, text);
        Assert.Equal(0, errors?.Count ?? 0);
        var raw = (OrderedMap<string, object?>)value!;
        TsConfigSourceFile? source = null;
        OrderedMap<string, object?>? input = raw;
        if (fromSource)
        {
            input = null;
            source = TsOptionsUtil.NewTsconfigSourceFileFromFilePath(fileName, path, text);
        }
        (ParsedTsconfig got, List<Diagnostic>? parseErrors) = TsOptionsUtil.ParseConfig(input, source, fs, (RootedDirectoryPath)"/project", fileName, [path], null);
        Assert.NotNull(parseErrors);
        Assert.Single(parseErrors);
        Assert.Equal(Diagnostics.Circularity_detected_while_resolving_configuration_Colon_0.Code(), parseErrors[0].Code());
        Assert.Equal(["/project/tsconfig.json -> /project/tsconfig.json"], parseErrors[0].MessageArgs());
        Assert.NotNull(got.Raw);
        // Go: reflect.DeepEqual(got.raw, raw); compared through the JSON encoding of both values.
        Assert.Equal(JsonUtil.Marshal(raw).output, JsonUtil.Marshal(got.Raw).output);
    }

    [Theory]
    [InlineData("moduleDetection")]
    [InlineData("ModuleDetection")]
    [InlineData("moduleDetectionKind")]
    [InlineData("unknownOption")]
    public void TestMergeCompilerOptionsRawNulls(string name)
    {
        var rawOptions = new OrderedMap<string, object?>();
        rawOptions.Set(name, null);
        var raw = new OrderedMap<string, object?>();
        raw.Set("compilerOptions", rawOptions);
        var target = new CompilerOptions { ModuleDetection = ModuleDetectionKind.Force };
        var source = new CompilerOptions { ModuleDetection = ModuleDetectionKind.Auto };
        TsOptionsUtil.MergeCompilerOptions(target, source, raw);
        ModuleDetectionKind expected = ModuleDetectionKind.Auto;
        if (name == "moduleDetection")
        {
            expected = ModuleDetectionKind.None;
        }
        Assert.Equal(expected, target.ModuleDetection);
        TsOptionsUtil.MergeCompilerOptions(source, source, raw);
        Assert.Equal(expected, source.ModuleDetection); // Merging an object with itself must still apply explicit nulls
    }

    [Fact]
    public void TestMergeCompilerOptionsNilArguments()
    {
        // The first two checks of Go's TestMergeCompilerOptions.
        var unchanged = new CompilerOptions { Strict = Tristate.TSTrue };
        Assert.Same(unchanged, TsOptionsUtil.MergeCompilerOptions(unchanged, null, null));
        Assert.Equal(Tristate.TSTrue, unchanged.Strict); // A nil source must leave the target unchanged
    }

    [Fact]
    public void TestParseCompilerOptionNoMissingFields()
    {
        var missingKeys = new List<string>();
        foreach (FieldInfo field in typeof(CompilerOptions).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            // use the JSON key (Go: from the json tag): the lowerCamel field name, except ESModuleInterop.
            string keyName = field.Name == "ESModuleInterop" ? "esModuleInterop" : char.ToLowerInvariant(field.Name[0]) + field.Name[1..];
            object? val = field.FieldType.IsValueType ? Activator.CreateInstance(field.FieldType) : null;
            var co = new CompilerOptions();
            bool found = TsOptionsUtil.ParseCompilerOptionsInternal(keyName, val, co);
            if (!found)
            {
                missingKeys.Add(keyName);
            }
        }
        Assert.True(missingKeys.Count == 0, "The following keys are missing entries in the ParseCompilerOptions switch statement:\n" + string.Join(", ", missingKeys));
    }
}
