// Ported from TypeScript v7.1.2: tsc/internal/packagejson/{packagejson_test.go, jsonvalue_test.go, expected_test.go,
// exportsorimports_test.go, cache_test.go (parts that do not need the module resolver)}
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using TsSharp.Collections;
using TsSharp.DiagnosticMessages;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.PackageJson;

public class PackageJsonTests
{
    [Fact]
    public void TestPackageDirectory()
    {
        PackageDirectory directory = PackageJsonUtil.NewPackageDirectory(TsPathUtil.RootedDirectoryPathFromAbsolute("/package/"), CaseSensitivity.CaseSensitive);
        Assert.Equal("/package", directory.ToString());
        Assert.Equal("/package", directory.AsDirectoryPath().AsString());
        Assert.Equal("/package", directory.PathKey().AsString());
        Assert.Equal("/", directory.Parent().ToString());
        Assert.Equal("/", directory.Parent().PathKey().AsString());
    }

    [Fact]
    public void TestPackageDirectoryCacheIdentityPreservesPresentation()
    {
        InfoCache cache = PackageJsonUtil.NewInfoCache(CaseSensitivity.CaseInsensitive);
        PackageDirectory upper = cache.PackageDirectory((RootedDirectoryPath)"/Repo/Package");
        PackageDirectory lower = cache.PackageDirectory((RootedDirectoryPath)"/repo/package");
        Assert.Equal(upper.PathKey(), lower.PathKey());

        var entry = new InfoCacheEntry { PackageDirectory = upper, DirectoryExists = true, Contents = new PackageJsonParsing.PackageJson() };
        Assert.Same(entry, cache.Set(upper, entry));
        Assert.Same(entry, cache.Get(lower));

        InfoCacheEntry corrected = entry.WithPackageDirectory(lower);
        Assert.Equal(lower.AsDirectoryPath(), corrected.PackageDirectory.AsDirectoryPath());
        Assert.Equal(upper.PathKey(), corrected.PackageDirectory.PathKey());
        Assert.Equal(upper.AsDirectoryPath(), entry.PackageDirectory.AsDirectoryPath());
    }

    [Fact]
    public void TestForEachAncestorDirectoryStoppingAtGlobalCache()
    {
        InfoCache cache = PackageJsonUtil.NewInfoCache(CaseSensitivity.CaseInsensitive);
        PackageDirectory start = cache.PackageDirectory((RootedDirectoryPath)"/Repo/Project/src");
        var names = new List<string>();
        var keys = new List<string>();
        PackageJsonUtil.ForEachAncestorDirectoryStoppingAtGlobalCache<object?>((RootedDirectoryPath)"/Repo", start, directory =>
        {
            names.Add(directory.ToString());
            keys.Add(directory.PathKey().AsString());
            return (null, false);
        });
        Assert.Equal(["/Repo/Project/src", "/Repo/Project", "/Repo"], names);
        Assert.Equal(["/repo/project/src", "/repo/project", "/repo"], keys);
    }

    [Fact]
    public void TestParseDuplicateNames()
    {
        (Fields got, Exception? err) = PackageJsonUtil.Parse("""
            {
                "name": "test-package",
                "name": "test-package",
                "version": "1.0.0"
            }
            """);
        Assert.Null(err);
        AssertExpected(PackageJsonUtil.ExpectedOf("test-package"), got.Name);
        AssertExpected(PackageJsonUtil.ExpectedOf("1.0.0"), got.Version);
        Assert.False(got.Type.IsPresent());
        Assert.False(got.ContentMapper.IsPresent());
    }

    [Fact]
    public void TestParseContentMapper()
    {
        (Fields got, Exception? err) = PackageJsonUtil.Parse("""
            {
                "name": "test-package",
                "typescript": {
                    "contentMapper": { "exec": ["mapper"], "dynamicConfig": true, "outputExtensions": { ".astro": ".js" } }
                }
            }
            """);
        Assert.Null(err);
        AssertExpected(PackageJsonUtil.ExpectedOf("test-package"), got.Name);
        Assert.True(got.ContentMapper.Valid);
        Assert.Equal("unknown", got.ContentMapper.ActualJSONType() == "object" ? "unknown" : "?"); // Go ExpectedOf(struct) -> "unknown"
        ContentMapperFields cm = got.ContentMapper.Value;
        Assert.True(cm.Exec.Valid);
        Assert.Equal(["mapper"], cm.Exec.Value);
        Assert.Equal("array", cm.Exec.ActualJSONType());
        Assert.True(cm.DynamicConfig.Valid);
        Assert.True(cm.DynamicConfig.Value);
        Assert.True(cm.OutputExtensions.Valid);
        Assert.Equal(new Dictionary<string, string> { [".astro"] = ".js" }, cm.OutputExtensions.Value);
        Assert.False(cm.Extensions.IsPresent());
        Assert.False(cm.CompilerOptions.IsPresent());
    }

    [Fact]
    public void TestParseInvalidTypescriptFieldIsIgnored()
    {
        (Fields got, Exception? err) = PackageJsonUtil.Parse("""{ "name": "test-package", "typescript": "invalid" }""");
        Assert.Null(err);
        AssertExpected(PackageJsonUtil.ExpectedOf("test-package"), got.Name);
        Assert.False(got.ContentMapper.IsPresent());
        Assert.False(got.ContentMapper.Valid);
    }

    private static void AssertExpected(Expected<string> want, Expected<string> got)
    {
        // Go: DeepEqual with IgnoreUnexported (actualJSONType is not compared).
        Assert.Equal(want.Null, got.Null);
        Assert.Equal(want.Valid, got.Valid);
        Assert.Equal(want.Value, got.Value);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("-0", true)]
    [InlineData("0.0", true)]
    [InlineData("1", false)]
    [InlineData("-0.5", false)]
    [InlineData("null", true)]
    [InlineData("false", true)]
    [InlineData("\"\"", true)]
    [InlineData("\"0\"", false)]
    [InlineData("[]", false)]
    [InlineData("{}", false)]
    public void TestJSONValueIsFalsy(string text, bool falsy)
    {
        (JSONValue value, Exception? err) = PackageJsonUtil.UnmarshalJSONValue(text);
        Assert.Null(err);
        Assert.Equal(falsy, value.IsFalsy());
    }

    private const string JsonValueText = """
        {
            "private": true,
            "false": false,
            "name": "test",
            "version": 2,
            "exports": {
                ".": {
                    "import": "./test.ts",
                    "default": "./test.ts"
                },
                "./test": [
                    "./test1.ts",
                    "./test2.ts",
                    null
                ],
                "./null": null
            },
            "imports": null
        }
        """;

    [Fact]
    public void TestJSONValue()
    {
        // Go unmarshals into an ad-hoc struct of JSONValue fields; we decode each member the same way.
        (JSONValue root, Exception? err) = PackageJsonUtil.UnmarshalJSONValue(JsonValueText);
        Assert.Null(err);
        OrderedMap<string, JSONValue> p = root.AsObject();

        Assert.Equal(JSONValueType.Boolean, p.GetOrZero("private").Type);
        Assert.Equal(true, p.GetOrZero("private").Value);

        Assert.Equal(JSONValueType.String, p.GetOrZero("name").Type);
        Assert.Equal("test", p.GetOrZero("name").Value);

        Assert.Equal(JSONValueType.Number, p.GetOrZero("version").Type);
        Assert.Equal(2.0, p.GetOrZero("version").Value);

        JSONValue exports = p.GetOrZero("exports");
        Assert.Equal(JSONValueType.Object, exports.Type);
        Assert.Equal(3, exports.AsObject().Size());
        Assert.Equal(JSONValueType.Object, exports.AsObject().GetOrZero(".").Type);
        Assert.Equal("./test.ts", exports.AsObject().GetOrZero(".").AsObject().GetOrZero("import").Value);

        Assert.Equal(JSONValueType.Array, exports.AsObject().GetOrZero("./test").Type);
        Assert.Equal(3, exports.AsObject().GetOrZero("./test").AsArray().Length);
        Assert.Equal("./test1.ts", exports.AsObject().GetOrZero("./test").AsArray()[0].Value);
        Assert.Equal("./test2.ts", exports.AsObject().GetOrZero("./test").AsArray()[1].Value);
        Assert.Equal(JSONValueType.Null, exports.AsObject().GetOrZero("./test").AsArray()[2].Type);

        Assert.Equal(JSONValueType.Null, exports.AsObject().GetOrZero("./null").Type);

        Assert.Equal(JSONValueType.Null, p.GetOrZero("imports").Type);
        Assert.Null(p.GetOrZero("imports").Value);

        Assert.Equal(JSONValueType.NotPresent, p.GetOrZero("notPresent").Type);
        Assert.Null(p.GetOrZero("notPresent").Value);
    }

    [Fact]
    public void TestExpected()
    {
        (Fields p, Exception? err) = PackageJsonUtil.Parse("""
            {
                "name": "test",
                "version": 2,
                "typings": null
            }
            """);
        Assert.Null(err);

        Assert.True(p.Name.Valid);
        Assert.Equal("test", p.Name.Value);

        Assert.False(p.Version.Valid);
        Assert.Equal("", p.Version.Value);
        Assert.True(p.Version.IsPresent());
        Assert.Equal("number", p.Version.ActualJSONType());
        Assert.Equal("string", p.Version.ExpectedJSONType());

        // Go's test uses an Expected[any] "exports": null; "typings": null exercises the same path.
        Assert.True(p.Typings.Null);
        Assert.False(p.Typings.Valid);

        Assert.False(p.Main.Valid);
        Assert.False(p.Main.Null);
        Assert.Equal("", p.Main.Value);
        Assert.False(p.Main.IsPresent());
    }

    [Fact]
    public void TestExports()
    {
        (Fields e, Exception? err) = PackageJsonUtil.Parse("""
            {
                "imports": {
                    "#foo": {
                        "import": "./foo.ts"
                    }
                },
                "exports": {
                    ".": {
                        "import": "./test.ts",
                        "default": "./test.ts"
                    },
                    "./test": [
                        "./test1.ts",
                        "./test2.ts",
                        null
                    ],
                    "./null": null
                }
            }
            """);
        Assert.Null(err);

        Assert.True(e.Exports.IsSubpaths());
        Assert.Equal(3, e.Exports.AsObject().Size());
        Assert.True(e.Exports.AsObject().GetOrZero(".").IsConditions());
        Assert.Equal(JSONValueType.String, e.Exports.AsObject().GetOrZero(".").AsObject().GetOrZero("import").Type);
        Assert.Equal(JSONValueType.Null, e.Exports.AsObject().GetOrZero("./test").AsArray()[2].Type);
        Assert.Equal(JSONValueType.Null, e.Exports.AsObject().GetOrZero("./null").Type);

        Assert.True(e.Imports.IsImports());
        Assert.Equal(1, e.Imports.AsObject().Size());
        Assert.True(e.Imports.AsObject().GetOrZero("#foo").IsConditions());
        Assert.Equal(JSONValueType.String, e.Imports.AsObject().GetOrZero("#foo").AsObject().GetOrZero("import").Type);
    }

    // C#-specific checks of the Go json v2 semantics the port relies on.

    [Theory]
    [InlineData("{ \"name\": \"a\", }")] // trailing comma
    [InlineData("{ // comment\n \"name\": \"a\" }")]
    [InlineData("{ \"name\": 'a' }")]
    [InlineData("{} {}")]
    [InlineData("")]
    [InlineData("[1, 2]")] // not an object
    [InlineData("\"str\"")]
    [InlineData("{ \"typesVersions\": 1e400 }")] // float64 overflow
    public void TestParseErrors(string text)
    {
        (Fields fields, Exception? err) = PackageJsonUtil.Parse(text);
        Assert.NotNull(err);
        Assert.False(fields.Name.IsPresent());
    }

    [Fact]
    public void TestParseNull()
    {
        (Fields fields, Exception? err) = PackageJsonUtil.Parse("null");
        Assert.Null(err);
        Assert.False(fields.Name.IsPresent());
    }

    [Fact]
    public void TestParseNestedDuplicatesAreInvalidInStrictFields()
    {
        // Expected[T] decodes with a fresh strict json.Unmarshal, so duplicates inside are an error (Valid = false);
        // JSONValue/ExportsOrImports inherit AllowDuplicateNames(true) from Parse (the later value wins, first position kept).
        (Fields fields, Exception? err) = PackageJsonUtil.Parse("""
            {
                "dependencies": { "a": "1", "a": "2" },
                "devDependencies": { "b": "1" },
                "exports": { "./x": "1", "./y": "2", "./x": "3" }
            }
            """);
        Assert.Null(err);
        Assert.True(fields.Dependencies.IsPresent());
        Assert.False(fields.Dependencies.Valid);
        Assert.True(fields.DevDependencies.Valid);
        Assert.True(fields.HasDependency("b"));
        Assert.False(fields.HasDependency("a"));
        OrderedMap<string, ExportsOrImports> exports = fields.Exports.AsObject();
        Assert.Equal(["./x", "./y"], exports.KeysSpan.ToArray());
        Assert.Equal("3", exports.GetOrZero("./x").AsString());
    }

    [Fact]
    public void TestParseWrongTypes()
    {
        (Fields fields, Exception? err) = PackageJsonUtil.Parse("""
            { "main": ["x"], "types": true, "dependencies": { "a": 1 }, "typesVersions": "x", "name": null }
            """);
        Assert.Null(err);
        Assert.False(fields.Main.Valid);
        Assert.Equal("array", fields.Main.ActualJSONType());
        Assert.False(fields.Types.Valid);
        Assert.Equal("boolean", fields.Types.ActualJSONType());
        Assert.False(fields.Dependencies.Valid);
        Assert.Equal(JSONValueType.String, fields.TypesVersions.Type);
        Assert.True(fields.Name.Null);
        Assert.Equal("null", fields.Name.ActualJSONType());
    }

    [Fact]
    public void TestGetVersionPaths()
    {
        PackageJsonParsing.PackageJson Make(string text) => new() { Fields = PackageJsonUtil.Parse(text).fields, Parseable = true };
        var traces = new List<string>();
        void Trace(Message m, params ReadOnlySpan<object?> args) => traces.Add(m.Localize(Localization.Locale.Default, args));

        PackageJsonParsing.PackageJson none = Make("{}");
        Assert.False(none.GetVersionPaths(Trace).Exists());
        Assert.Equal(["'package.json' does not have a 'typesVersions' field."], traces);

        traces.Clear();
        PackageJsonParsing.PackageJson some = Make("""{ "typesVersions": { "<3.0": { "*": ["old/*"] }, "bad range!": {}, "*": { "*": ["ts/*", 1] } } }""");
        VersionPaths paths = some.GetVersionPaths(Trace);
        Assert.True(paths.Exists());
        Assert.Equal("*", paths.Version);
        OrderedMap<string, string[]>? map = paths.GetPaths();
        Assert.NotNull(map);
        Assert.Equal(["ts/*", ""], map.GetOrZero("*"));
        Assert.Same(map, some.GetVersionPaths(null).GetPaths());
        Assert.Equal(2, traces.Count);
        Assert.Equal("'package.json' has a 'typesVersions' field with version-specific path mappings.", traces[0]);

        traces.Clear();
        Make("""{ "typesVersions": [] }""").GetVersionPaths(Trace);
        Assert.Equal(["Expected type of 'typesVersions' field in 'package.json' to be 'object', got 'array'."], traces);
    }

    [Fact]
    public void TestParseRealPackageJson()
    {
        string? root = ReferencePaths.TypeScriptRoot();
        string? file = root is null ? null : Path.Combine(root, "tsc", "testdata", "fixtures", "packagejson", "date-fns.json");
        if (file is null || !File.Exists(file)) Assert.Skip("date-fns.json fixture not found");
        (Fields fields, Exception? err) = PackageJsonUtil.Parse(File.ReadAllText(file));
        Assert.Null(err);
        Assert.True(fields.Name.Valid);
        Assert.Equal("date-fns", fields.Name.Value);
        Assert.True(fields.Exports.IsSubpaths());
    }
}
