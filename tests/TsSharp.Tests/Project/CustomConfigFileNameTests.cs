// Ported from TypeScript v7.1.2: tsc/internal/project/customconfigfilename_test.go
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

public sealed class CustomConfigFileNameTests
{
    private static Dictionary<string, object> files => new Dictionary<string, object>
    {
        ["/src/tsconfig.json"] = """{"compilerOptions": {"strict": false}}""",
        ["/src/tsconfig.all.json"] = """{"compilerOptions": {"strict": true}}""",
        ["/src/index.ts"] = "export const x = 1;",
    };

    private static DocumentUri uri => (DocumentUri)"file:///src/index.ts";

    [Fact]
    public void PicksUpCustomConfigAndSwitchesOnPreferenceChange()
    {
        var (session, _) = ProjectTestUtil.Setup(files);

        session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        var ls = session.GetLanguageService(Context.Background, uri);

        var snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.json", snapshot.GetDefaultProject(uri).ConfigFileName().AsString());
        Assert.Equal(Tristate.TSFalse, ls.GetProgram().Options().Strict);

        var prefs = UserPreferences.Default;
        prefs = prefs with { CustomConfigFileName = "tsconfig.all.json" };
        session.Configure(prefs);

        ls = session.GetLanguageService(Context.Background, uri);

        snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.all.json", snapshot.GetDefaultProject(uri).ConfigFileName().AsString());
        Assert.Equal(Tristate.TSTrue, ls.GetProgram().Options().Strict);
    }

    [Fact]
    public void UsesTsconfigJsonWhenCustomConfigFileNameIsEmpty()
    {
        var (session, _) = ProjectTestUtil.Setup(files);

        var prefs = UserPreferences.Default;
        // default for CustomConfigFileName is "".
        Assert.Equal("", prefs.CustomConfigFileName);
        session.Configure(prefs);

        session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, uri);

        var snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.json", snapshot.GetDefaultProject(uri).ConfigFileName().AsString());
    }

    [Fact]
    public void FallsBackToTsconfigJsonWhenCustomConfigMissing()
    {
        var (session, _) = ProjectTestUtil.Setup(files);

        var prefs = UserPreferences.Default;
        prefs = prefs with { CustomConfigFileName = "tsconfig.nonexistent.json" };
        session.Configure(prefs);

        session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, uri);

        var snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.json", snapshot.GetDefaultProject(uri).ConfigFileName().AsString());
    }

    [Fact]
    public void RevertsToTsconfigJsonWhenCustomConfigPreferenceIsCleared()
    {
        var (session, _) = ProjectTestUtil.Setup(files);

        // Step 1: Open file, verify it uses tsconfig.json (strict: false)
        session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        var ls = session.GetLanguageService(Context.Background, uri);

        var snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.json", snapshot.GetDefaultProject(uri).ConfigFileName().AsString());
        Assert.Equal(Tristate.TSFalse, ls.GetProgram().Options().Strict);

        // Step 2: Switch to custom config (strict: true)
        var prefs = UserPreferences.Default;
        prefs = prefs with { CustomConfigFileName = "tsconfig.all.json" };
        session.Configure(prefs);

        ls = session.GetLanguageService(Context.Background, uri);

        snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.all.json", snapshot.GetDefaultProject(uri).ConfigFileName().AsString());
        Assert.Equal(Tristate.TSTrue, ls.GetProgram().Options().Strict);

        // Step 3: Clear custom config preference, should revert to tsconfig.json (strict: false)
        prefs = UserPreferences.Default;
        prefs = prefs with { CustomConfigFileName = "" };
        session.Configure(prefs);

        ls = session.GetLanguageService(Context.Background, uri);

        snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.json", snapshot.GetDefaultProject(uri).ConfigFileName().AsString());
        Assert.Equal(Tristate.TSFalse, ls.GetProgram().Options().Strict);
    }

    // This test demonstrates the bug reported in #2020: after changing
    // customConfigFileName, the server does not schedule a diagnostics refresh,
    // so the VS Code client never knows to re-pull diagnostics and shows stale results.
    [Fact]
    public void SchedulesDiagnosticsRefreshWhenCustomConfigPreferenceChanges()
    {
        var (session, utils) = ProjectTestUtil.Setup(files);

        session.DidOpenFile(Context.Background, uri, 1, (string)files["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, uri);
        session.WaitForBackgroundTasks();

        // Record baseline refresh call count
        var baselineRefreshCount = utils.Client().RefreshDiagnosticsCalls().Length;

        // Change the custom config preference
        var prefs = UserPreferences.Default;
        prefs = prefs with { CustomConfigFileName = "tsconfig.all.json" };
        session.Configure(prefs);

        // GetLanguageService triggers the snapshot update with the new config
        session.GetLanguageService(Context.Background, uri);
        session.WaitForBackgroundTasks();

        // The server should have scheduled a diagnostics refresh to tell the client
        // to re-pull diagnostics with the new project configuration.
        var refreshCount = utils.Client().RefreshDiagnosticsCalls().Length;
        Assert.True(refreshCount > baselineRefreshCount, $"expected RefreshDiagnostics to be called after customConfigFileName change, got {refreshCount} calls (baseline {baselineRefreshCount})");
    }

    [Fact]
    public void RejectsPathTraversalInCustomConfigFileName()
    {
        foreach (var invalidName in new string[]
        {
            "/etc/passwd",
            "../tsconfig.json",
            "configs/tsconfig.all.json",
            "..\\tsconfig.json",
            "sub\\dir\\tsconfig.json",
            "..",
            ".",
        })
        {
            var prefs = UserPreferences.ParseUserPreferences(new Dictionary<string, object>
            {
                ["js/ts"] = new Dictionary<string, object>
                {
                    ["customConfigFileName"] = invalidName,
                },
            });
            Assert.Equal("", prefs.CustomConfigFileName);
        }
    }

    [Fact]
    public void AcceptsPlainBaseFileNamesInCustomConfigFileName()
    {
        foreach (var validName in new string[]
        {
            "tsconfig.all.json",
            "tsconfig.editor.json",
            "jsconfig.custom.json",
        })
        {
            var prefs = UserPreferences.ParseUserPreferences(new Dictionary<string, object>
            {
                ["js/ts"] = new Dictionary<string, object>
                {
                    ["customConfigFileName"] = validName,
                },
            });
            Assert.Equal(validName, prefs.CustomConfigFileName);
        }
    }

    [Fact]
    public void CleansUpInferredProjectWhenCustomConfigCoversFile()
    {
        // Start without any tsconfig.json so file goes into inferred project, then
        // add a custom config that covers the file and verify it moves out of the
        // inferred project (not just getting a new default, but actually cleaned up).
        var filesNoConfig = new Dictionary<string, object>
        {
            ["/src/tsconfig.all.json"] = """{"compilerOptions": {"strict": true}, "include": ["./**/*"]}""",
            ["/src/index.ts"] = "export const x = 1;",
        };
        var uriLocal = (DocumentUri)"file:///src/index.ts";
        var (session, _) = ProjectTestUtil.Setup(filesNoConfig);

        session.DidOpenFile(Context.Background, uriLocal, 1, (string)filesNoConfig["/src/index.ts"], LanguageKind.TypeScript);
        session.GetLanguageService(Context.Background, uriLocal);

        // Without any config, the file should be in the inferred project only.
        var snapshot = session.Snapshot();
        Assert.Equal(new ID("/dev/null/inferred"), snapshot.GetDefaultProject(uriLocal).ID());
        var projects = snapshot.GetLanguageServiceProjectsContainingFile(uriLocal);
        Assert.Single(projects);

        // Now set custom config to pick up tsconfig.all.json
        var prefs = UserPreferences.Default;
        prefs = prefs with { CustomConfigFileName = "tsconfig.all.json" };
        session.Configure(prefs);

        session.GetLanguageService(Context.Background, uriLocal);

        // File should now be in the configured project only, not duplicated in inferred.
        snapshot = session.Snapshot();
        Assert.Equal("/src/tsconfig.all.json", snapshot.GetDefaultProject(uriLocal).ConfigFileName().AsString());
        projects = snapshot.GetLanguageServiceProjectsContainingFile(uriLocal);
        Assert.Single(projects);
    }
}
