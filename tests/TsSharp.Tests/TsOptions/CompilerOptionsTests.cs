// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/compileroptions_test.go
// The reflection over core.CompilerOptions is reimplemented over the C# fields (GoReflect.CompilerOptionFields, json
// names from the generated marshaler); Go pointer identity checks apply to reference-typed fields (arrays, OrderedMap),
// not to *int, which is the value type int? here.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Tests.TestUtil;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.TsOptions;

public class CompilerOptionsTests
{
    [Fact]
    public void TestOptionEnumStrings()
    {
        (Func<string> value, string want)[] tests =
        [
            (() => ModuleResolutionKind.Classic.String(), "Classic"),
            (() => ModuleResolutionKind.Node10.String(), "Node10"),
            (() => ModuleResolutionKind.Node16.String(), "Node16"),
            (() => ModuleResolutionKind.NodeNext.String(), "NodeNext"),
            (() => ModuleResolutionKind.Bundler.String(), "Bundler"),
            (() => JsxEmit.Preserve.String(), "preserve"),
            (() => JsxEmit.ReactNative.String(), "react-native"),
            (() => JsxEmit.React.String(), "react"),
            (() => JsxEmit.ReactJSX.String(), "react-jsx"),
            (() => JsxEmit.ReactJSXDev.String(), "react-jsxdev"),
        ];
        foreach ((Func<string> value, string want) in tests)
        {
            Assert.Equal(want, value());
        }
        (Func<string> value, string want)[] panics =
        [
            (() => ModuleResolutionKind.Unknown.String(), "should not use zero value of ModuleResolutionKind"),
            (() => ((ModuleResolutionKind)(-1)).String(), "unhandled case in ModuleResolutionKind.String"),
            (() => ((ModuleResolutionKind)4).String(), "unhandled case in ModuleResolutionKind.String"),
            (() => JsxEmit.None.String(), "should not use zero value of JsxEmit"),
            (() => ((JsxEmit)(-1)).String(), "unhandled case in JsxEmit.String"),
            (() => ((JsxEmit)6).String(), "unhandled case in JsxEmit.String"),
        ];
        foreach ((Func<string> value, string want) in panics)
        {
            var e = Assert.Throws<InvalidOperationException>(() => value());
            Assert.Equal(want, e.Message);
        }
    }

    public static TheoryData<string> CompilerOptionFieldNames()
    {
        var data = new TheoryData<string>();
        foreach (GoField field in GoReflect.CompilerOptionFields)
        {
            data.Add(field.Name);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CompilerOptionFieldNames))]
    public void TestGeneratedCompilerOptionParsingAndClone(string fieldName)
    {
        GoField field = GoReflect.CompilerOptionField(fieldName);
        string name = field.JsonName;
        var options = new CompilerOptions();
        object? input;
        object? expected;
        if (field.Type == typeof(Tristate))
        {
            (input, expected) = (true, Tristate.TSTrue);
        }
        else if (field.Kind == GoKind.String)
        {
            input = "/value";
            expected = GoReflect.ConvertString("/value", field.Type);
        }
        else if (field.Type == typeof(int?))
        {
            (input, expected) = (2.0, 2);
        }
        else if (field.Kind == GoKind.Slice && GoReflect.KindOf(field.Type.GetElementType()!) == GoKind.String)
        {
            input = new object?[] { "/first", "/second" };
            Array value = GoReflect.MakeSlice(field.Type, 2);
            value.SetValue(GoReflect.ConvertString("/first", field.Type.GetElementType()!), 0);
            value.SetValue(GoReflect.ConvertString("/second", field.Type.GetElementType()!), 1);
            expected = value;
        }
        else if (field.Type == typeof(PluginImport[]))
        {
            var plugin = new OrderedMap<string, object?>();
            plugin.Set("name", "plugin");
            (input, expected) = (new object?[] { plugin }, new PluginImport[] { new("plugin") });
        }
        else if (field.Type == typeof(OrderedMap<string, string[]?>))
        {
            var paths = new OrderedMap<string, object?>();
            paths.Set("@/*", new object?[] { "src/*" });
            var expectedPaths = new OrderedMap<string, string[]?>();
            expectedPaths.Set("@/*", ["src/*"]);
            (input, expected) = (paths, expectedPaths);
        }
        else
        {
            Assert.True(field.Kind == GoKind.Int32, $"Unhandled compiler option type: {field.Type}");
            object value = Enum.ToObject(field.Type, 1);
            (input, expected) = (value, value);
        }
        TsOptionsUtil.ParseCompilerOptions(name, input, options);
        object? actual = field.Get(options);
        Assert.True(GoReflect.DeepEqual(actual, expected), $"{name}: got {actual}, want {expected}");
        if (field.Kind == GoKind.Int32)
        {
            var numeric = new CompilerOptions();
            TsOptionsUtil.ParseCompilerOptions(name, 1.0, numeric);
            object? numericActual = field.Get(numeric);
            Assert.True(GoReflect.DeepEqual(numericActual, expected), $"{name} as a JSON number: got {numericActual}, want {expected}");
        }
        CompilerOptions clone = options.Clone();
        Assert.False(ReferenceEquals(clone, options) || !GoReflect.DeepEqual(clone, options), "Clone must return a distinct object with every field copied");
        object? clonedValue = field.Get(clone);
        object? sourceValue = field.Get(options);
        if (!field.Type.IsValueType && !ReferenceEquals(clonedValue, sourceValue))
        {
            Assert.Fail("Clone must remain shallow");
        }
    }

    [Fact]
    public void TestGeneratedCompilerOptionCloneZero()
    {
        Assert.True(GoReflect.DeepEqual(new CompilerOptions().Clone(), new CompilerOptions()), "Clone must preserve zero values");
    }

    [Fact]
    public void TestGeneratedCompilerOptionParserCompatibility()
    {
        var options = new CompilerOptions();
        TsOptionsUtil.ParseCompilerOptions("STRICT", true, options);
        TsOptionsUtil.ParseCompilerOptions("moduleDetectionKind", ModuleDetectionKind.Force, options);
        TsOptionsUtil.ParseCompilerOptions("lib", new[] { "lib.es2025.d.ts" }, options);
        TsOptionsUtil.ParseCompilerOptions("strict", null, options);
        Assert.False(options.Strict != Tristate.TSTrue || options.ModuleDetection != ModuleDetectionKind.Force ||
            !GoReflect.DeepEqual(options.Lib, new[] { "lib.es2025.d.ts" }),
            "Parser did not preserve aliases, typed lib values, or null handling");
        CompilerOptions before = options.Clone();
        TsOptionsUtil.ParseCompilerOptions("unknownOption", true, options);
        Assert.True(GoReflect.DeepEqual(options, before), "Unknown options must not change parsed options");
    }

    private static void CheckEquality(CompilerOptions? a, CompilerOptions? b)
    {
        bool want = GoReflect.DeepEqual(a, b);
        if (a is not null && b is not null)
        {
            static List<(string key, string[]? value)>? Entries(OrderedMap<string, string[]?>? paths)
            {
                List<(string key, string[]? value)>? result = null;
                foreach (KeyValuePair<string, string[]?> entry in paths.Entries())
                {
                    (result ??= []).Add((entry.Key, entry.Value));
                }
                return result;
            }
            // Compare observable paths contents, not allocation details of the ordered map.
            var entriesA = Entries(a.Paths);
            var entriesB = Entries(b.Paths);
            bool entriesEqual = (entriesA is null) == (entriesB is null);
            if (entriesEqual && entriesA is not null)
            {
                entriesEqual = entriesA.Count == entriesB!.Count;
                for (int i = 0; entriesEqual && i < entriesA.Count; i++)
                {
                    entriesEqual = entriesA[i].key == entriesB[i].key && GoReflect.DeepEqual(entriesA[i].value, entriesB[i].value);
                }
            }
            bool pathsEqual = (a.Paths is null) == (b.Paths is null) && entriesEqual;
            CompilerOptions aFields = a.Clone(), bFields = b.Clone();
            aFields.Paths = null;
            bFields.Paths = null;
            want = pathsEqual && GoReflect.DeepEqual(aFields, bFields);
        }
        bool got = CompilerOptions.AreEqual(a, b);
        Assert.True(got == want, $"Got {got}, want {want}");
    }

    /// <summary>Go: <c>compilerOptionTestValues</c>.</summary>
    internal static List<object?> CompilerOptionTestValues(GoField field)
    {
        var values = new List<object?> { GoReflect.Zero(field.Type) };
        foreach (int n in new[] { 1, 2 })
        {
            object? value;
            switch (field.Kind)
            {
                case GoKind.Int32:
                case GoKind.Uint8:
                    value = Enum.ToObject(field.Type, n);
                    break;
                case GoKind.String:
                    value = GoReflect.ConvertString(((char)('a' + n)).ToString(), field.Type);
                    break;
                case GoKind.Pointer:
                    value = GoReflect.New(field.Type);
                    break;
                case GoKind.Slice:
                    value = GoReflect.MakeSlice(field.Type, n - 1);
                    break;
                default:
                    Assert.Fail($"Unhandled compiler option type: {field.Type}");
                    return values;
            }
            values.Add(value);
        }
        return values;
    }

    [Fact]
    public void TestCompilerOptionsEquality()
    {
        CheckEquality(null, null);
        CheckEquality(null, new CompilerOptions());
        CheckEquality(new CompilerOptions(), null);
        CheckEquality(new CompilerOptions(), new CompilerOptions());
        CheckEquality(new CompilerOptions(), new CompilerOptions { Strict = Tristate.TSTrue });

        var allOptions = new CompilerOptions();
        foreach (GoField field in GoReflect.CompilerOptionFields)
        {
            List<object?> values = CompilerOptionTestValues(field);
            if (field.Type == typeof(int?))
            {
                values.AddRange([1, 1, 2]);
            }
            else if (field.Type == typeof(string[]))
            {
                values.AddRange([new[] { "a", "b" }, new[] { "a", "b" }, new[] { "b", "a" }]);
            }
            else if (field.Type == typeof(PluginImport[]))
            {
                values.AddRange([new PluginImport[] { new("a") }, new PluginImport[] { new("a") }, new PluginImport[] { new("b") }]);
            }
            field.Set(allOptions, values[^1]);
            foreach (object? aValue in values)
            {
                foreach (object? bValue in values)
                {
                    CompilerOptions a = new(), b = new();
                    field.Set(a, aValue);
                    field.Set(b, bValue);
                    CheckEquality(a, b);
                    CheckEquality(a, a);
                    CheckEquality(a, a.Clone());
                }
            }
        }
        CheckEquality(allOptions, allOptions.Clone());
        CheckEquality(allOptions, new CompilerOptions());

        var paths = new List<OrderedMap<string, string[]?>?>
        {
            null,
            new(),
            CollectionsUtil.NewOrderedMapWithSizeHint<string, string[]?>(0),
        };
        foreach (string[]? values in new string[]?[] { null, [], ["a"], ["b"], ["a", "b"], ["b", "a"] })
        {
            foreach (string[] keys in new[] { new[] { "x", "y" }, new[] { "y", "x" } })
            {
                var m = new OrderedMap<string, string[]?>();
                foreach (string key in keys)
                {
                    m.Set(key, values);
                }
                paths.Add(m);
                paths.Add(m.Clone());
            }
        }
        OrderedMap<string, string[]?> cleared = paths[^1].Clone()!;
        cleared.Clear();
        paths.Add(cleared);
        foreach (OrderedMap<string, string[]?>? a in paths)
        {
            foreach (OrderedMap<string, string[]?>? b in paths)
            {
                CheckEquality(new CompilerOptions { Paths = a }, new CompilerOptions { Paths = b });
            }
        }
    }

    [Theory]
    [InlineData("CustomConditions")]
    [InlineData("Paths")]
    [InlineData("RootDirs")]
    [InlineData("TypeRoots")]
    [InlineData("Types")]
    public void TestCompilerOptionInvalidationComparisons(string name)
    {
        GoField field = GoReflect.CompilerOptionField(name);
        List<object?> values = CompilerOptionTestValues(field);
        if (field.Kind == GoKind.Slice)
        {
            foreach (string[] entries in new[] { new[] { "/first", "/second" }, new[] { "/first", "/second" }, new[] { "/second", "/first" } })
            {
                Array value = GoReflect.MakeSlice(field.Type, entries.Length);
                for (int i = 0; i < entries.Length; i++)
                {
                    value.SetValue(GoReflect.ConvertString(entries[i], field.Type.GetElementType()!), i);
                }
                values.Add(value);
            }
        }
        else
        {
            foreach (string[]? entries in new string[]?[] { null, [], ["first", "second"], ["second", "first"] })
            {
                foreach (string[] keys in new[] { new[] { "a", "b" }, new[] { "b", "a" } })
                {
                    var paths = new OrderedMap<string, string[]?>();
                    foreach (string key in keys)
                    {
                        paths.Set(key, entries);
                    }
                    values.Add(paths);
                    values.Add(paths.Clone());
                }
            }
            values.Add(CollectionsUtil.NewOrderedMapWithSizeHint<string, string[]?>(0));
        }
        foreach (object? aValue in values)
        {
            foreach (object? bValue in values)
            {
                CompilerOptions a = new(), b = new();
                field.Set(a, aValue);
                field.Set(b, bValue);
                bool want = !a.Equals(b);
                Assert.True(TsOptionsUtil.CompilerOptionsAffectEmit(a, b) == want, $"Emit comparison got {!want}, want {want} for {aValue} and {bValue}");
                Assert.True(TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(a, b) == want, $"Diagnostics comparison got {!want}, want {want} for {aValue} and {bValue}");
            }
        }
    }

    [Fact]
    public void TestCompilerOptionInvalidationPathsBasePath()
    {
        var emptyPaths = new OrderedMap<string, string[]?>();
        var shortPaths = new OrderedMap<string, string[]?>();
        shortPaths.Set("short", ["./thing.ts"]);
        foreach (OrderedMap<string, string[]?>? paths in new[] { null, emptyPaths, shortPaths })
        {
            var a = new CompilerOptions { Paths = paths, PathsBasePath = (RootedDirectoryPath)"/first" };
            var b = new CompilerOptions { Paths = paths, PathsBasePath = (RootedDirectoryPath)"/second" };
            bool want = paths.Size() != 0;
            Assert.Equal(want, TsOptionsUtil.CompilerOptionsAffectEmit(a, b));
            Assert.Equal(want, TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(a, b));
            Assert.False(TsOptionsUtil.CompilerOptionsAffectEmit(a, a.Clone()) || TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(a, a.Clone()),
                "Equal paths and base directories must not invalidate cached results");
        }
    }

    [Fact]
    public void TestDisableDynamicImportExtensionRewritingInvalidation()
    {
        var before = new CompilerOptions { DisableDynamicImportExtensionRewriting = Tristate.TSFalse };
        var after = new CompilerOptions { DisableDynamicImportExtensionRewriting = Tristate.TSTrue };
        Assert.True(TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(before, after), "Changing dynamic import extension rewriting must invalidate cached diagnostics");
        Assert.False(TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(after, after.Clone()), "Unchanged dynamic import extension rewriting must not invalidate cached diagnostics");
    }

    [Fact]
    public void TestCompilerOptionInvalidationStrictDefaults()
    {
        var a = new CompilerOptions();
        var b = new CompilerOptions { Strict = Tristate.TSTrue };
        Assert.False(TsOptionsUtil.CompilerOptionsAffectEmit(a, b) || TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(a, b),
            "Explicitly enabling the default strict mode must not invalidate cached results");
        b.Strict = Tristate.TSFalse;
        Assert.False(!TsOptionsUtil.CompilerOptionsAffectEmit(a, b) || !TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(a, b),
            "Disabling implied strict options must invalidate cached results");
        a = new CompilerOptions
        {
            Strict = Tristate.TSFalse, NoImplicitAny = Tristate.TSFalse, NoImplicitThis = Tristate.TSFalse,
            StrictBindCallApply = Tristate.TSFalse, StrictBuiltinIteratorReturn = Tristate.TSFalse,
            StrictFunctionTypes = Tristate.TSFalse, StrictNullChecks = Tristate.TSTrue,
            StrictPropertyInitialization = Tristate.TSFalse, UseUnknownInCatchVariables = Tristate.TSFalse,
        };
        b = a.Clone();
        b.Strict = Tristate.TSTrue;
        Assert.False(TsOptionsUtil.CompilerOptionsAffectEmit(a, b) || TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(a, b),
            "Changing strict must respect explicit overrides of its suboptions");
    }

    [Theory]
    [InlineData("generateCpuProfile", "GenerateCpuProfile")]
    [InlineData("generateTrace", "GenerateTrace")]
    [InlineData("outFile", "OutFile")]
    [InlineData("outDir", "OutDir")]
    [InlineData("rootDir", "RootDir")]
    [InlineData("tsBuildInfoFile", "TsBuildInfoFile")]
    [InlineData("baseUrl", "BaseUrl")]
    [InlineData("declarationDir", "DeclarationDir")]
    public void TestCompilerOptionConfigDirSubstitution(string option, string fieldName)
    {
        TsOptionsUtil.HandleOptionConfigDirTemplateSubstitution(null, (RootedDirectoryPath)"/config");
        var options = new ParsedCompilerOptions(new CompilerOptions(), new UnresolvedCompilerOptionPaths { [option] = "${configDir}/output" });
        TsOptionsUtil.HandleOptionConfigDirTemplateSubstitution(options, (RootedDirectoryPath)"/config");
        (string actual, bool ok) = TsOptionsUtil.PathValueAsString(GoReflect.CompilerOptionField(fieldName).Get(options.CompilerOptions));
        Assert.True(ok && actual == "/config/output", $"Got \"{actual}\", want \"/config/output\"");
    }

    [Theory]
    [InlineData("RootDirs")]
    [InlineData("TypeRoots")]
    public void TestCompilerOptionConfigDirSubstitutionCopyOnWrite(string fieldName)
    {
        string optionName = fieldName == "TypeRoots" ? "typeRoots" : "rootDirs";
        var options = new ParsedCompilerOptions(new CompilerOptions(), new UnresolvedCompilerOptionPaths { [optionName] = new object?[] { "${configDir}/types", "unchanged" } });
        TsOptionsUtil.HandleOptionConfigDirTemplateSubstitution(options, (RootedDirectoryPath)"/config");
        (string[]? values, bool ok) = TsOptionsUtil.PathValuesAsStrings(GoReflect.CompilerOptionField(fieldName).Get(options.CompilerOptions));
        Assert.True(ok && values is not null && values.AsSpan().SequenceEqual(["/config/types", "/config/unchanged"]), $"Got {string.Join(",", values ?? [])}, want substituted paths");
    }

    [Fact]
    public void TestCompilerOptionConfigDirSubstitutionPathsCopyOnWrite()
    {
        var original = new OrderedMap<string, string[]?>();
        string[] unchanged = ["unchanged"];
        string[] changed = ["${configDir}/src", "other"];
        original.Set("unchanged", unchanged);
        original.Set("changed", changed);
        var options = new ParsedCompilerOptions(new CompilerOptions { Paths = original }, null);
        TsOptionsUtil.HandleOptionConfigDirTemplateSubstitution(options, (RootedDirectoryPath)"/config");
        Assert.False(ReferenceEquals(options.CompilerOptions.Paths, original) || !options.CompilerOptions.Paths!.GetOrZero("changed").AsSpan().SequenceEqual(["/config/src", "other"]),
            "Substitution must clone paths before changing them");
        Assert.False(changed[0] != "${configDir}/src" || !ReferenceEquals(options.CompilerOptions.Paths!.GetOrZero("unchanged"), unchanged),
            "Substitution must preserve the original map and unchanged slices");
        var keys = new List<string>();
        foreach (string key in options.CompilerOptions.Paths.Keys())
        {
            keys.Add(key);
        }
        Assert.Equal(["unchanged", "changed"], keys);
        OrderedMap<string, string[]?>? substituted = options.CompilerOptions.Paths;
        TsOptionsUtil.HandleOptionConfigDirTemplateSubstitution(options, (RootedDirectoryPath)"/config");
        Assert.True(ReferenceEquals(options.CompilerOptions.Paths, substituted), "Unchanged paths must retain their identity");
    }
}
