// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/contentmappers.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>contentMapperResolutionHost</c>.</summary>
internal sealed class ContentMapperResolutionHost(IFS fs, RootedDirectoryPath currentDirectory) : IResolutionHost
{
    public IFS FS() => fs;

    public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;
}

public static partial class TsOptionsUtil
{
    /// <summary>
    /// Go: <c>resolveContentMapperManifest</c> — locates packageName as a directory path relative to containingFile or
    /// in node_modules (walking up via node module resolution) and reads its package.json to produce the mapper's
    /// manifest and package directory. It never executes the package. On failure it returns a diagnostic describing
    /// why the mapper could not be resolved; on success the diagnostic is null.
    /// </summary>
    internal static (Manifest manifest, RootedDirectoryPath packageDirectory, Diagnostic? diagnostic) ResolveContentMapperManifest(
        ParseConfigHost host, RootedFilePath containingFile, string packageName)
    {
        IFS fs = host.FS();
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ContentMapperResolutionHost(fs, containingFile.Directory()),
            CompilerOptions = new CompilerOptions { ModuleResolution = ModuleResolutionKind.Bundler },
        });
        ResolvedModule? resolved = resolver.ResolvePackageDirectory(packageName, containingFile, ModuleKind.None, null);
        if (resolved is null || resolved.ResolvedFileName.IsEmpty)
        {
            return (default, default, AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_package_0_could_not_be_resolved, packageName));
        }
        RootedFilePath logicalPackageDirectory = resolved.OriginalPath;
        if (logicalPackageDirectory.IsEmpty)
        {
            logicalPackageDirectory = resolved.ResolvedFileName;
        }
        RootedDirectoryPath logicalPackageDirectoryPath = TsPathUtil.RootedDirectoryPathFromPath(logicalPackageDirectory.AsPath());
        if (!host.IsContentMapperPackageAllowed(logicalPackageDirectoryPath))
        {
            return (default, default, AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_package_0_is_outside_the_open_workspace_and_will_not_be_loaded, packageName));
        }
        RootedDirectoryPath packageDirectory = TsPathUtil.RootedDirectoryPathFromPath(resolved.ResolvedFileName.AsPath());

        RootedFilePath packageJsonPath = packageDirectory.ResolveFile("package.json");
        (string contents, bool ok) = fs.ReadFile(packageJsonPath);
        if (!ok)
        {
            return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_package_0_could_not_be_resolved, packageName));
        }
        (Fields fields, Exception? err) = PackageJsonUtil.Parse(contents);
        if (err is not null)
        {
            return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(Diagnostics.The_package_json_of_the_content_mapper_package_0_could_not_be_parsed, packageName));
        }
        string name = fields.Name.GetValue().value ?? "";
        if (name == "")
        {
            return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(Diagnostics.The_package_json_of_the_content_mapper_package_0_does_not_specify_a_name, packageName));
        }
        string version = fields.Version.GetValue().value ?? "";

        // A content mapper package must declare how to run it: a "typescript.contentMapper" object with a non-empty
        // "exec" array of strings.
        (ContentMapperFields cm, bool cmOk) = fields.ContentMapper.GetValue();
        if (!cmOk)
        {
            return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(Diagnostics.The_package_json_of_the_content_mapper_package_0_does_not_declare_a_typescript_contentMapper_object, packageName));
        }
        (string[]? exec, bool execOk) = cm.Exec.GetValue();
        if (!execOk || exec is null || exec.Length == 0)
        {
            return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(Diagnostics.The_typescript_contentMapper_exec_of_the_content_mapper_package_0_must_be_a_non_empty_array_of_strings, packageName));
        }
        string[]? compilerOptions = cm.CompilerOptions.GetValue().value;
        (string[]? extensions, bool valid) = cm.Extensions.GetValue();
        if (cm.Extensions.IsPresent() && !valid)
        {
            return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(
                Diagnostics.Compiler_option_0_requires_a_value_of_type_1, "typescript.contentMapper.extensions", "string[]"));
        }
        bool dynamicConfig = cm.DynamicConfig.GetValue().value;
        (Dictionary<string, string>? outputExtensions, valid) = cm.OutputExtensions.GetValue();
        if (cm.OutputExtensions.IsPresent() && !valid)
        {
            return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(
                Diagnostics.The_typescript_contentMapper_outputExtensions_of_the_content_mapper_package_0_must_be_an_object_with_string_values,
                packageName));
        }
        string[] sources = outputExtensions is null ? [] : new string[outputExtensions.Count];
        outputExtensions?.Keys.CopyTo(sources, 0);
        GoSort.SortStrings(sources);
        foreach (string source in sources)
        {
            string output = outputExtensions![source];
            foreach (string extension in (ReadOnlySpan<string>)[source, output])
            {
                if (extension.AsSpan().IndexOfAny('/', '\\') >= 0)
                {
                    return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(
                        Diagnostics.Content_mapper_extension_0_must_not_contain_path_separators,
                        extension));
                }
            }
            if (!ContentMapperUtil.IsValidExtension(source) || !ContentMapperUtil.IsValidExtension(output))
            {
                return (default, packageDirectory, AstUtil.NewCompilerDiagnostic(
                    Diagnostics.The_typescript_contentMapper_outputExtensions_of_the_content_mapper_package_0_contains_an_invalid_mapping_from_1_to_2_Extensions_must_be_non_empty_and_begin_with_a,
                    packageName,
                    source,
                    output));
            }
        }
        return (new Manifest
        {
            Name = name,
            Version = version,
            Exec = exec,
            CompilerOptions = compilerOptions,
            DynamicConfig = dynamicConfig,
            DefaultOutputExtensions = outputExtensions,
            DefaultExtensions = extensions,
        }, packageDirectory, null);
    }
}
