// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/parsedoptions_test.go
// reflect.VisibleFields over ParsedOptions / contentmapper.Mapper becomes a walk over the C# fields, with Mapper's
// embedded Definition and Manifest expanded into their (Go-promoted) fields. Definition.Options is Go's json.Value
// ([]byte, a slice kind) held as a C# string (null = nil slice).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Reflection;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Tests.TestUtil;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.TsOptions;

public class ParsedOptionsTests
{
    private static void Check(ParsedOptions? a, ParsedOptions? b)
    {
        bool got = ParsedOptions.AreEqual(a, b);
        bool want = GoReflect.DeepEqual(a, b);
        Assert.True(got == want, $"Got {got}, want {want}");
    }

    private static ParsedOptions MakeOptions()
    {
        var result = new ParsedOptions
        {
            CompilerOptions = new CompilerOptions { Strict = Tristate.TSTrue },
            TypeAcquisition = new TypeAcquisition { Enable = Tristate.TSTrue, Include = ["a"], Exclude = ["b"] },
            FileNames = [(RootedFilePath)"/a.ts", (RootedFilePath)"/b.ts"],
            ProjectReferences =
            [
                new ProjectReference { Path = (RootedPath)"/project", OriginalPath = "../project", Circular = true }, null!,
            ],
            ContentMappers =
            [
                new Mapper
                {
                    Package = "mapper", Extensions = [".vue"], Include = ["src"], Options = """{"setting":true}""",
                    Name = "mapper", Version = "1", Exec = ["node", "mapper.js"], CompilerOptions = ["target"], DynamicConfig = true,
                    PackageDirectory = (RootedDirectoryPath)"/node_modules/mapper", ContributionID = "extension",
                },
                null!,
            ],
        };
        result.ContentMappers[0].Definition.OutputExtensions = new Dictionary<string, string> { [".vue"] = ".mjs" };
        result.ContentMappers[0].Manifest.DefaultOutputExtensions = new Dictionary<string, string> { [".vue"] = ".js" };
        result.ContentMappers[0].Manifest.DefaultExtensions = [".vue"];
        return result;
    }

    /// <summary>A visible field of ParsedOptions or of its first Mapper (Go: reflect.VisibleFields minus embedded structs).</summary>
    private sealed record FieldRef(string TypeName, FieldInfo Field, string? Embedded)
    {
        private object Owner(ParsedOptions p) => TypeName == nameof(ParsedOptions) ? p : p.ContentMappers![0];

        public object? Get(ParsedOptions p)
        {
            object owner = Owner(p);
            if (Embedded is null)
            {
                return Field.GetValue(owner);
            }
            FieldInfo embedded = typeof(Mapper).GetField(Embedded)!;
            return Field.GetValue(embedded.GetValue(owner));
        }

        public void Set(ParsedOptions p, object? value)
        {
            object owner = Owner(p);
            if (Embedded is null)
            {
                Field.SetValue(owner, value);
                return;
            }
            FieldInfo embedded = typeof(Mapper).GetField(Embedded)!;
            object boxed = embedded.GetValue(owner)!;
            Field.SetValue(boxed, value);
            embedded.SetValue(owner, boxed);
        }

        public bool IsSlice => Field.FieldType.IsArray || GoReflect.ByteSliceStringFields.Contains(Field);

        public object? Zero => GoReflect.ByteSliceStringFields.Contains(Field) ? null : GoReflect.Zero(Field.FieldType);

        public object EmptySlice => GoReflect.ByteSliceStringFields.Contains(Field) ? "" : GoReflect.MakeSlice(Field.FieldType, 0);

        public override string ToString() => TypeName + "/" + Field.Name;
    }

    private static List<FieldRef> VisibleFields(string typeName)
    {
        var result = new List<FieldRef>();
        if (typeName == nameof(ParsedOptions))
        {
            foreach (FieldInfo field in GoReflect.Fields(typeof(ParsedOptions)))
            {
                result.Add(new FieldRef(typeName, field, null));
            }
            return result;
        }
        foreach (FieldInfo field in GoReflect.Fields(typeof(Mapper)))
        {
            if (field.FieldType == typeof(Definition) || field.FieldType == typeof(Manifest))
            {
                foreach (FieldInfo promoted in GoReflect.Fields(field.FieldType))
                {
                    result.Add(new FieldRef(typeName, promoted, field.Name));
                }
                continue;
            }
            result.Add(new FieldRef(typeName, field, null));
        }
        return result;
    }

    public static TheoryData<string, string> FieldCoverage()
    {
        var data = new TheoryData<string, string>();
        foreach (string typeName in new[] { nameof(ParsedOptions), nameof(Mapper) })
        {
            foreach (FieldRef field in VisibleFields(typeName))
            {
                data.Add(typeName, field.Field.Name);
            }
        }
        return data;
    }

    private static FieldRef FindField(string typeName, string fieldName, Func<FieldRef, bool>? filter = null)
    {
        foreach (FieldRef field in VisibleFields(typeName))
        {
            if (field.Field.Name == fieldName && (filter is null || filter(field)))
            {
                return field;
            }
        }
        throw new InvalidOperationException($"no field {typeName}.{fieldName}");
    }

    [Fact]
    public void TestParsedOptionsEqualityBasics()
    {
        Check(null, null);
        Check(null, new ParsedOptions());
        Check(new ParsedOptions(), null);
        Check(new ParsedOptions(), new ParsedOptions());
        Check(MakeOptions(), MakeOptions());
    }

    [Theory]
    [MemberData(nameof(FieldCoverage))]
    public void TestParsedOptionsEqualityFieldCoverage(string typeName, string fieldName)
    {
        FieldRef field = FindField(typeName, fieldName);
        ParsedOptions a = MakeOptions(), b = MakeOptions();
        object? value = field.Get(b);
        Assert.False(GoReflect.IsZero(value), $"Populate {typeName}.{fieldName} in makeOptions so its equality is exercised");
        field.Set(b, field.Zero);
        Check(a, b);
        Check(b, a);
    }

    public static TheoryData<string> Changes() => [.. s_changes.Keys];

    private static readonly Dictionary<string, Action<ParsedOptions>> s_changes = new()
    {
        ["compiler options"] = p => p.CompilerOptions!.Strict = Tristate.TSFalse,
        ["nil compiler options"] = p => p.CompilerOptions = null,
        ["nil type acquisition"] = p => p.TypeAcquisition = null,
        ["type acquisition enable"] = p => p.TypeAcquisition!.Enable = Tristate.TSFalse,
        ["type acquisition include"] = p => p.TypeAcquisition!.Include![0] = "other",
        ["type acquisition exclude"] = p => p.TypeAcquisition!.Exclude![0] = "other",
        ["type acquisition filename"] = p => p.TypeAcquisition!.DisableFilenameBasedTypeAcquisition = Tristate.TSTrue,
        ["filenames order"] = p => p.FileNames = [(RootedFilePath)"/b.ts", (RootedFilePath)"/a.ts"],
        ["reference path"] = p => p.ProjectReferences![0].Path = (RootedPath)"/other",
        ["reference original path"] = p => p.ProjectReferences![0].OriginalPath = "./other",
        ["reference circular"] = p => p.ProjectReferences![0].Circular = false,
        ["nil reference"] = p => p.ProjectReferences![0] = null!,
        ["reference order"] = p => (p.ProjectReferences![0], p.ProjectReferences[1]) = (p.ProjectReferences[1], p.ProjectReferences[0]),
        ["mapper package"] = p => p.ContentMappers![0].Package = "other",
        ["mapper extension"] = p => p.ContentMappers![0].Extensions![0] = ".other",
        ["mapper include"] = p => p.ContentMappers![0].Include![0] = "other",
        ["manifest extension"] = p => p.ContentMappers![0].DefaultExtensions![0] = ".other",
        ["mapper output extension"] = p => p.ContentMappers![0].Definition.OutputExtensions![".vue"] = ".js",
        ["mapper options"] = p => p.ContentMappers![0].Options = "{}",
        ["mapper name"] = p => p.ContentMappers![0].Name = "other",
        ["mapper version"] = p => p.ContentMappers![0].Version = "2",
        ["mapper exec"] = p => p.ContentMappers![0].Exec![1] = "other.js",
        ["mapper compiler options"] = p => p.ContentMappers![0].CompilerOptions![0] = "jsx",
        ["mapper dynamic config"] = p => p.ContentMappers![0].DynamicConfig = false,
        ["manifest output extension"] = p => p.ContentMappers![0].Manifest.DefaultOutputExtensions![".vue"] = ".cjs",
        ["mapper directory"] = p => p.ContentMappers![0].PackageDirectory = (RootedDirectoryPath)"/other",
        ["mapper contribution"] = p => p.ContentMappers![0].ContributionID = "other",
        ["nil mapper"] = p => p.ContentMappers![0] = null!,
        ["mapper order"] = p => (p.ContentMappers![0], p.ContentMappers[1]) = (p.ContentMappers[1], p.ContentMappers[0]),
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void TestParsedOptionsEqualityChanges(string name)
    {
        ParsedOptions a = MakeOptions(), b = MakeOptions();
        s_changes[name](b);
        Check(a, b);
        Check(b, a);
        Check(b, b);
    }

    public static TheoryData<string, string> SliceFields()
    {
        // Go: the slice-kind fields of ParsedOptions, contentmapper.Definition and contentmapper.Manifest.
        var data = new TheoryData<string, string>();
        foreach (FieldRef field in VisibleFields(nameof(ParsedOptions)))
        {
            if (field.IsSlice)
            {
                data.Add(nameof(ParsedOptions), field.Field.Name);
            }
        }
        foreach (FieldRef field in VisibleFields(nameof(Mapper)))
        {
            if (field.Embedded is not null && field.IsSlice)
            {
                data.Add(field.Embedded, field.Field.Name);
            }
        }
        return data;
    }

    /// <summary>Each slice's nil and empty forms remain distinct.</summary>
    [Theory]
    [MemberData(nameof(SliceFields))]
    public void TestParsedOptionsEqualityNilAndEmptySlices(string typeName, string fieldName)
    {
        FieldRef field = typeName == nameof(ParsedOptions)
            ? FindField(typeName, fieldName)
            : FindField(nameof(Mapper), fieldName, f => f.Embedded == typeName);
        ParsedOptions a = MakeOptions(), b = MakeOptions();
        field.Set(a, field.Zero);
        field.Set(b, field.EmptySlice);
        Check(a, b);
        Check(b, a);
    }

    [Fact]
    public void TestParsedOptionsEqualityIgnoresEmptyTypeAcquisitionLists()
    {
        TypeAcquisition[] options =
        [
            new(),
            new() { Include = [] },
            new() { Exclude = [] },
            new() { Include = [], Exclude = [] },
        ];
        foreach (TypeAcquisition a in options)
        {
            foreach (TypeAcquisition b in options)
            {
                var left = new ParsedOptions { TypeAcquisition = a };
                var right = new ParsedOptions { TypeAcquisition = b };
                Assert.True(left.Equals(right), "Nil and empty type acquisition lists must compare equal");
            }
        }
    }

    [Fact]
    public void TestParsedOptionsEqualityIgnoresPathsAllocation()
    {
        var zero = new OrderedMap<string, string[]?>();
        OrderedMap<string, string[]?> allocated = CollectionsUtil.NewOrderedMapWithSizeHint<string, string[]?>(0);
        var a = new ParsedOptions { CompilerOptions = new CompilerOptions { Paths = zero } };
        var b = new ParsedOptions { CompilerOptions = new CompilerOptions { Paths = allocated } };
        Assert.True(a.Equals(b) && b.Equals(a), "Empty paths maps must compare equal regardless of allocation");
    }
}
