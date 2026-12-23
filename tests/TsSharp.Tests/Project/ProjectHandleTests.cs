// Ported from TypeScript v7.1.2: tsc/internal/project/projecthandle_test.go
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

public sealed class ProjectHandleTests
{
    /// <summary>An inferred project. (Go makes one that has nothing but its ID.)</summary>
    private static Project newProject()
    {
        var (session, _) = ProjectTestUtil.Setup(new Dictionary<string, object> { ["/a.ts"] = "" });
        using var close = defer(session.Close);
        session.DidOpenFile(Context.Background, (DocumentUri)"file:///a.ts", 1, "", LanguageKind.TypeScript);
        return session.Snapshot().ProjectCollection.InferredProject();
    }

    private static ProjectCollection newCollection(Project inferredProject) =>
        new(CaseSensitivity.CaseSensitive, null, null, null, null, [], inferredProject, new APIState());

    [Fact]
    public void ProjectHandleLookup()
    {
        var p = newProject();
        var clone = p.Clone();
        Assert.Equal(p.Handle(), clone.Handle());

        var first = newCollection(p);
        var second = newCollection(clone);
        Assert.Same(p, first.GetProjectByHandle(p.Handle()));
        Assert.Same(clone, second.GetProjectByHandle(p.Handle()));
        Assert.Null(first.GetProjectByHandle(default));

        Assert.Null(newCollection(null).GetProjectByHandle(p.Handle()));

        var recreated = newProject();
        Assert.NotEqual(p.Handle(), recreated.Handle());
        var replacement = newCollection(recreated);
        Assert.Null(replacement.GetProjectByHandle(p.Handle()));
        Assert.Same(recreated, replacement.GetProjectByHandle(recreated.Handle()));
    }

    [Fact]
    public void ConcurrentProjectHandleLookup()
    {
        var p = newProject();
        var collection = newCollection(p);
        Parallel.For(0, 16, _ => Assert.Same(p, collection.GetProjectByHandle(p.Handle())));
    }
}
