// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/decls_test.go, tsc/internal/tsoptions/rawcompileroptions_test.go
// The Go json tag of a CompilerOptions field is the name the generated marshaler writes for it (GoReflect); every
// generated field marshals with omitzero, so only the name part of the tag is compared.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.Tests.TestUtil;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Tests.TsOptions;

public class DeclsTests
{
    [Fact]
    public void TestCompilerOptionsDeclaration()
    {
        var errors = new List<string>();
        var decls = new Dictionary<string, CommandLineOption>();
        foreach (CommandLineOption decl in TsOptionsUtil.OptionsDeclarations)
        {
            decls[decl.Name.ToLowerInvariant()] = decl;
        }

        string[] internalOptions =
        [
            "allowNonTsExtensions",
            "build",
            "configFilePath",
            "noDtsResolution",
            "noEmitForJsFiles",
            "pathsBasePath",
            "suppressOutputPathCheck",
            "build",
        ];
        var internalOptionsMap = new Dictionary<string, string>();
        foreach (string opt in internalOptions)
        {
            internalOptionsMap[opt.ToLowerInvariant()] = opt;
        }

        foreach (GoField field in GoReflect.CompilerOptionFields)
        {
            string lowerName = field.Name.ToLowerInvariant();
            if (!decls.TryGetValue(lowerName, out CommandLineOption? decl))
            {
                if (internalOptionsMap.TryGetValue(lowerName, out string? name))
                {
                    CheckCompilerOptionJsonTagName(errors, field, name);
                    continue;
                }
                errors.Add($"CompilerOptions.{field.Name} has no options declaration");
                continue;
            }
            decls.Remove(lowerName);
            CheckCompilerOptionJsonTagName(errors, field, decl.Name);
        }

        foreach (string opt in new[] { "plugins" })
        {
            decls.Remove(opt.ToLowerInvariant());
        }
        foreach (CommandLineOption decl in decls.Values)
        {
            errors.Add($"Option declaration {decl.Name} is not present in CompilerOptions");
        }
        Assert.Empty(errors);
    }

    [Fact]
    public void TestCommandLineOptionPathKinds()
    {
        var errors = new List<string>();
        var expected = new Dictionary<string, CommandLineOptionPathKind>
        {
            ["baseUrl"] = CommandLineOptionPathKind.Directory,
            ["declarationDir"] = CommandLineOptionPathKind.Directory,
            ["generateCpuProfile"] = CommandLineOptionPathKind.File,
            ["generateTrace"] = CommandLineOptionPathKind.Directory,
            ["mapRoot"] = CommandLineOptionPathKind.SourceMapLocation,
            ["outDir"] = CommandLineOptionPathKind.Directory,
            ["outFile"] = CommandLineOptionPathKind.File,
            ["pprofDir"] = CommandLineOptionPathKind.Directory,
            ["project"] = CommandLineOptionPathKind.FileOrDirectory,
            ["rootDir"] = CommandLineOptionPathKind.Directory,
            ["sourceRoot"] = CommandLineOptionPathKind.SourceMapLocation,
            ["tsBuildInfoFile"] = CommandLineOptionPathKind.File,
        };

        foreach (CommandLineOption option in TsOptionsUtil.OptionsDeclarations)
        {
            if (!expected.TryGetValue(option.Name, out CommandLineOptionPathKind pathKind))
            {
                if (option.PathKind != CommandLineOptionPathKind.None)
                {
                    errors.Add($"{option.Name} has unexpected path kind {(int)option.PathKind}");
                }
                continue;
            }
            if (option.PathKind != pathKind)
            {
                errors.Add($"{option.Name} has path kind {(int)option.PathKind}, want {(int)pathKind}");
            }
            expected.Remove(option.Name);
        }
        foreach (string optionName in expected.Keys)
        {
            errors.Add($"{optionName} was not found in option declarations");
        }

        foreach (string optionName in new[] { "rootDirs", "typeRoots" })
        {
            CommandLineOption? option = TsOptionsUtil.CompilerNameMap.GetOptionDeclarationFromName(optionName, false);
            if (option is null || option.Elements()!.PathKind != CommandLineOptionPathKind.Directory)
            {
                errors.Add($"{optionName} element is not classified as a directory");
            }
        }
        Assert.Empty(errors);
    }

    private static void CheckCompilerOptionJsonTagName(List<string> errors, GoField field, string name)
    {
        if (field.JsonName != name)
        {
            errors.Add($"Field {field.Name} has json tag {field.JsonName}, but the option declaration has name {name}");
        }
    }

    [Fact]
    public void TestRawCompilerOptionsFinalizePaths()
    {
        var raw = new RawCompilerOptions();
        Assert.Null(JsonUtil.Unmarshal("""
            {
            		"outDir": "dist",
            		"rootDirs": ["src", "${configDir}/generated"],
            		"tsBuildInfoFile": "cache/build.tsbuildinfo",
            		"sourceRoot": "sources\\mapped",
            		"paths": {
            			"*a": ["first/*"],
            			"*": ["fallback/*"]
            		},
            		"allowNonTsExtensions": true,
            		"suppressOutputPathCheck": true,
            		"configFilePath": "",
            		"pathsBasePath": "config",
            		"NoImplicitAny": true
            	}
            """, raw));

        (CompilerOptions options, List<Diagnostic>? diagnostics) = raw.Finalize((RootedDirectoryPath)"/project");
        Assert.Equal(0, diagnostics?.Count ?? 0);
        Assert.Equal((RootedDirectoryPath)"/project/dist", options.OutDir);
        Assert.True(GoReflect.DeepEqual(options.RootDirs, new[]
        {
            (RootedDirectoryPath)"/project/src",
            (RootedDirectoryPath)"/project/generated",
        }));
        Assert.Equal((RootedFilePath)"/project/cache/build.tsbuildinfo", options.TsBuildInfoFile);
        Assert.Equal(TsPathUtil.ToSourceMapLocation("sources/mapped"), options.SourceRoot);
        var keys = new List<string>();
        foreach (string key in options.Paths.Keys())
        {
            keys.Add(key);
        }
        Assert.Equal(["*a", "*"], keys);
        (string[]? paths, bool ok) = options.Paths!.Get("*a");
        Assert.True(ok);
        Assert.Equal(["first/*"], paths!);
        Assert.Equal(Tristate.TSTrue, options.AllowNonTsExtensions);
        Assert.Equal(Tristate.TSTrue, options.SuppressOutputPathCheck);
        Assert.Equal((RootedFilePath)"", options.ConfigFilePath);
        Assert.Equal((RootedDirectoryPath)"/project/config", options.PathsBasePath);
        Assert.Equal(Tristate.TSUnknown, options.NoImplicitAny);
    }
}
