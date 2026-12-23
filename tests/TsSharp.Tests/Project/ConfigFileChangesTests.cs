// Ported from TypeScript v7.1.2: tsc/internal/project/configfilechanges_test.go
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

public sealed class ConfigFileChangesTests
{
    private static Dictionary<string, object> files => new Dictionary<string, object>
    {
        ["/tsconfig.more-base.json"] = "{}",
        ["/tsconfig.base.json"] = """{"extends": "../tsconfig.more-base.json", "compilerOptions": {"strict": true}}""",
        ["/src/tsconfig.json"] = """{"extends": "../tsconfig.base.json", "compilerOptions": {"target": "es6"}, "references": [{"path": "../utils"}]}""",
        ["/src/index.ts"] = """console.log("Hello, world!");""",
        ["/src/subfolder/foo.ts"] = """export const foo = "bar";""",
        ["/utils/tsconfig.json"] = """{"compilerOptions": {"composite": true}}""",
        ["/utils/index.ts"] = """console.log("Hello, test!");""",
    };

    [Fact]
    public void ShouldUpdateProgramOptionsOnConfigFileChange()
    {
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);

        var err = utils.FS().WriteFile((RootedFilePath)"/src/tsconfig.json", """{"extends": "../tsconfig.base.json", "compilerOptions": {"target": "esnext"}, "references": [{"path": "../utils"}]}""");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///src/tsconfig.json",
                Type = FileChangeType.Changed,
            },
        });

        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        Assert.Equal(ScriptTarget.ESNext, ls.GetProgram().Options().Target);
    }

    [Fact]
    public void ShouldUpdateProjectOnExtendedConfigFileChange()
    {
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);

        var err = utils.FS().WriteFile((RootedFilePath)"/tsconfig.base.json", """{"compilerOptions": {"strict": false}}""");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///tsconfig.base.json",
                Type = FileChangeType.Changed,
            },
        });

        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        Assert.Equal(Tristate.TSFalse, ls.GetProgram().Options().Strict);
    }

    [Fact]
    public void ShouldUpdateProjectOnDoublyExtendedConfigFileChange()
    {
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);

        var err = utils.FS().WriteFile((RootedFilePath)"/tsconfig.more-base.json", """{"compilerOptions": {"verbatimModuleSyntax": true}}""");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///tsconfig.more-base.json",
                Type = FileChangeType.Changed,
            },
        });

        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        Assert.Equal(Tristate.TSTrue, ls.GetProgram().Options().VerbatimModuleSyntax);
    }

    [Fact]
    public void ShouldUpdateProjectOnReferencedConfigFileChange()
    {
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        var snapshotBefore = session.Snapshot();

        var err = utils.FS().WriteFile((RootedFilePath)"/utils/tsconfig.json", """{"compilerOptions": {"composite": true, "target": "esnext"}}""");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///utils/tsconfig.json",
                Type = FileChangeType.Changed,
            },
        });

        session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var snapshotAfter = session.Snapshot();
        Assert.NotSame(snapshotBefore, snapshotAfter);
    }

    [Fact]
    public void ShouldCloseProjectOnConfigFileDeletion()
    {
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);

        var err = utils.FS().Remove((RootedPath)"/src/tsconfig.json");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///src/tsconfig.json",
                Type = FileChangeType.Deleted,
            },
        });

        session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        var snapshot = session.Snapshot();
        Assert.True(snapshot.ProjectCollection.Projects().Length == 1);
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());
    }

    [Fact]
    public void ConfigFileCreationThenDeletion()
    {
        var (session, utils) = ProjectTestUtil.Setup(files);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/subfolder/foo.ts", 1, (string)files["/src/subfolder/foo.ts"], LanguageKind.TypeScript);

        var err = utils.FS().WriteFile((RootedFilePath)"/src/subfolder/tsconfig.json", "{}");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///src/subfolder/tsconfig.json",
                Type = FileChangeType.Created,
            },
        });

        session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/subfolder/foo.ts");
        var snapshot = session.Snapshot();
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        Assert.Equal("/src/subfolder/tsconfig.json", snapshot.GetDefaultProject((DocumentUri)"file:///src/subfolder/foo.ts").ConfigFileName().AsString());

        err = utils.FS().Remove((RootedPath)"/src/subfolder/tsconfig.json");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///src/subfolder/tsconfig.json",
                Type = FileChangeType.Deleted,
            },
        });

        session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/subfolder/foo.ts");
        snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.json", snapshot.GetDefaultProject((DocumentUri)"file:///src/subfolder/foo.ts").ConfigFileName().AsString());
        Assert.Equal(2, snapshot.ProjectCollection.Projects().Length);
        // Old project will be cleaned up on next file open
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        snapshot = session.Snapshot();
        Assert.Single(snapshot.ProjectCollection.Projects());
    }

    [Fact]
    public void ShouldUpdateProjectWhenMissingExtendedConfigIsCreated()
    {
        // Start with a project whose tsconfig extends a base config that doesn't exist yet
        var missingBaseFiles = new Dictionary<string, object>();
        foreach (var (k, v) in files)
        {
            if (k == "/tsconfig.base.json")
            {
                continue;
            }
            missingBaseFiles[k] = v;
        }

        var (session, utils) = ProjectTestUtil.Setup(missingBaseFiles);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///src/index.ts", 1, (string)missingBaseFiles["/src/index.ts"], LanguageKind.TypeScript);

        // Create the previously-missing base config file that is extended by /src/tsconfig.json
        var err = utils.FS().WriteFile((RootedFilePath)"/tsconfig.base.json", """{"compilerOptions": {"strict": true}}""");
        Assert.Null(err);
        session.DidChangeWatchedFiles(new FileEvent[]
        {
            new FileEvent
            {
                Uri = (DocumentUri)"file:///tsconfig.base.json",
                Type = FileChangeType.Created,
            },
        });

        // Accessing the language service should trigger project update
        var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///src/index.ts");
        Assert.Equal(Tristate.TSTrue, ls.GetProgram().Options().Strict);
    }
}
