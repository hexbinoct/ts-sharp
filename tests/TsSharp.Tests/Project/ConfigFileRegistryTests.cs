// Ported from TypeScript v7.1.2: tsc/internal/project/configfileregistry_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.TsOptions;
using TsSharp.DiagnosticMessages;
using TsSharp.Vfs.IoVfs;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Localization;
using TsSharp.Vfs.VfsTest;
using Xunit;
using Dirty = TsSharp.Projects.Dirty;
using static TsSharp.Tests.Projects.GoTest;
using Diagnostic = TsSharp.Ast.Diagnostic;
using LspDiagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using Program = TsSharp.Compiling.Program;
using Project = TsSharp.Projects.Project;
using SessionInit = TsSharp.Projects.SessionInit;
using Snapshot = TsSharp.Projects.Snapshot;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Tests.Projects;

public sealed class ConfigFileRegistryTests
{
    private sealed class RealpathFS(IFS fs, Func<RootedPath, RootedPath> realpath) : IFS
    {
        public CaseSensitivity CaseSensitivity() => fs.CaseSensitivity();

        public bool FileExists(RootedFilePath path) => fs.FileExists(path);

        public (string contents, bool ok) ReadFile(RootedFilePath path) => fs.ReadFile(path);

        public Exception WriteFile(RootedFilePath path, string data) => fs.WriteFile(path, data);

        public Exception AppendFile(RootedFilePath path, string data) => fs.AppendFile(path, data);

        public Exception Remove(RootedPath path) => fs.Remove(path);

        public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => fs.Chtimes(path, aTime, mTime);

        public bool DirectoryExists(RootedDirectoryPath path) => fs.DirectoryExists(path);

        public Entries GetAccessibleEntries(RootedDirectoryPath path) => fs.GetAccessibleEntries(path);

        public IFileInfo Stat(RootedPath path) => fs.Stat(path);

        public RootedPath Realpath(RootedPath path) => realpath(path);
    }

    [Fact]
    public void ContentMapperWorkspaceDirectoryIdentity()
    {
        RootedDirectoryPath root = (RootedDirectoryPath)"/workspace/Project";
        foreach (var test in new (string name, RootedDirectoryPath directory, RootedPath aliasReal, bool allowed)[]
        {
            ("alternate spelling of same directory", (RootedDirectoryPath)"/workspace/project/mapper", (RootedPath)"/workspace/Project", true),
            ("alternate spelling of workspace root itself", (RootedDirectoryPath)"/workspace/project", (RootedPath)"/workspace/Project", true),
            ("different directory", (RootedDirectoryPath)"/workspace/project/mapper", (RootedPath)"/workspace/project", false),
            ("different directory with node_modules", (RootedDirectoryPath)"/workspace/project/node_modules/mapper", (RootedPath)"/workspace/project", false),
        })
        {
            // test.name
            {
                var fs = VfsTestUtil.FromMap(new Dictionary<string, object>(), CaseSensitivity.CaseInsensitive);
                var realpathFS = new RealpathFS(fs, path => path == (RootedPath)"/workspace/project" ? test.aliasReal : path);
                var registry = new ConfigFileRegistryBuilder(
                    false,
                    new SnapshotFSBuilder(new OverlayFS(realpathFS, [], PositionEncodingKind.UTF16), null, null, null),
                    _ => false,
                    new ConfigFileRegistry(),
                    new SharedExtendedConfigCache(),
                    1,
                    new SessionOptions { InitialWorkspaceRoots = new RootedDirectoryPath[] { root } },
                    "");
                Assert.Equal(test.allowed, registry.IsContentMapperPackageAllowed(test.directory));
            }
        }
    }

    [Fact]
    public void ContentMapperSelectorPatternIntersection()
    {
        foreach (var test in new (string include, string want)[]
        {
            ("**/foo*", "**/foo*.vue"),
            ("**/*.v*", "**/*.v*"),
            ("**/fo?", "**/fo?"),
            ("**/*oml", "**/*oml"),
            ("*v*", "*v*"),
            ("**/[page].vue", "**/?page?.vue"),
            ("**/{page}.vue", "**/?page?.vue"),
            ("[page]", "?page?/**/*.vue"),
        })
        {
            Assert.Equal(test.want, ConfiguredContentMappers.SelectorPattern(test.include, ".vue"));
        }
    }

    [Fact]
    public void ContentMapperSelectorIncludes()
    {
        foreach (var test in new (string name, string directory, string include, string @base, bool extended, bool withoutSourceFile)[]
        {
            ("configDir", "/project", "${configDir}/local", "/project/local", false, false),
            ("inherited", "/project", "src", "/shared/src", true, false),
            ("rooted", "/project", "/shared/src", "/shared/src", false, false),
            ("without source file", "/project", "src", "/project/src", false, true),
            ("Windows", "c:/project", "../shared/src", "c:/shared/src", false, false),
            ("Windows separators", "c:/project", "c:\\\\shared\\\\src", "c:/shared/src", false, false),
            ("current directory", "/project", ".", "/project", false, false),
            ("trailing current directory", "/project", "src/.", "/project/src", false, false),
            ("filesystem root", "/project", "/", "/", false, false),
        })
        {
            // test.name
            {
                var configText = "{\"contentMappers\": [{\"package\": \"mapper\", \"include\": [\"" + test.include + "\"]}]}";
                var files = new Dictionary<string, string>
                {
                    [test.directory + "/tsconfig.json"] = configText,
                    [test.directory + "/index.ts"] = "",
                    [test.directory + "/node_modules/mapper/package.json"] = """
                    {
                        "name": "mapper", "typescript": {"contentMapper": {"exec": ["run"], "extensions": [".toml"]}}
                    }
                    """,
                };
                if (test.extended)
                {
                    // Inherited includes stay relative to the base config, not the extending project.
                    files["/shared/base.json"] = configText;
                    files["/shared/node_modules/mapper/package.json"] = files[test.directory + "/node_modules/mapper/package.json"];
                    files[test.directory + "/tsconfig.json"] = """{"extends": "../shared/base.json"}""";
                }
                var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);
                var (config, errors) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(
                    TsPathUtil.RootedFilePathFromAbsolute(test.directory + "/tsconfig.json"),
                    new CompilerOptions { RunExternalCode = Tristate.TSTrue },
                    null,
                    TsOptionsUtil.NewDefaultParseConfigHost(fs),
                    null);
                Assert.Empty(errors ?? []);
                Assert.Empty(config.Errors);
                if (test.withoutSourceFile)
                {
                    config.ConfigFile = null;
                }
                var got = ConfiguredContentMappers.Collect([config]);
                Assert.Equal(new ContentMapperSelector[] { new ContentMapperSelector
                {
                    Base = TsPathUtil.RootedDirectoryPathFromAbsolute(test.@base),
                    Pattern = "**/*.toml",
                    Extension = ".toml",
                } }, got.selectors);
            }
        }
    }
}
