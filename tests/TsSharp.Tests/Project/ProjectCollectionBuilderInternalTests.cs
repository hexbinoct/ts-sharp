// Ported from TypeScript v7.1.2: tsc/internal/project/projectcollectionbuilder_internal_test.go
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

public sealed class ProjectCollectionBuilderInternalTests
{
    [Fact]
    public void PruneAfterCachedMatch()
    {
        var root = new SearchNode((RootedFilePath)"/solution.json", ProjectLoadKind.Create, null);
        var candidates = new SearchNode[]
        {
            new SearchNode((RootedFilePath)"/earlier.json", ProjectLoadKind.Create, null),
            new SearchNode((RootedFilePath)"/cached.json", ProjectLoadKind.Create, null),
            new SearchNode((RootedFilePath)"/later.json", ProjectLoadKind.Create, null),
            new SearchNode((RootedFilePath)"/last.json", ProjectLoadKind.Create, null),
        };
        Func<SearchNode, SearchNodeKey> keyFor = (SearchNode node) => new SearchNodeKey(node.ConfigFileName, node.LoadKind);

        RootedFilePath[] remaining = [];
        CoreUtil.BreadthFirstSearchParallelEx(
            root,
            (SearchNode node) =>
            {
                if (node == root)
                {
                    return candidates;
                }
                return null;
            },
            (SearchNode _0) =>
            {
                return (false, false);
            },
            new BreadthFirstSearchOptions<SearchNodeKey, SearchNode>
            {
                PreprocessLevel = (BreadthFirstSearchLevel<SearchNodeKey, SearchNode> level) =>
                {
                    if (level.Has(keyFor(root)))
                    {
                        return;
                    }
                    ProjectCollectionBuilder.PruneAfterCachedMatch(level, (SearchNodeKey key) => key.ConfigFileName == (RootedFilePath)"/cached.json");
                    level.Range((SearchNodeKey key, SearchNode _) =>
                    {
                        remaining = [.. remaining, key.ConfigFileName];
                        return true;
                    });
                },
            },
            keyFor);
        Assert.Equal(new RootedFilePath[] { (RootedFilePath)"/earlier.json", (RootedFilePath)"/cached.json" }, remaining);
    }

    [Fact]
    public void RemoveRedundantFindRequests()
    {
        var root = new SearchNode((RootedFilePath)"/solution.json", ProjectLoadKind.Create, null);
        var first = new SearchNodeKey((RootedFilePath)"/first.json", ProjectLoadKind.Create);
        var second = new SearchNodeKey((RootedFilePath)"/second.json", ProjectLoadKind.Create);
        var findOnly = new SearchNodeKey((RootedFilePath)"/find-only.json", ProjectLoadKind.Find);
        var candidates = new SearchNode[]
        {
            new SearchNode(first.ConfigFileName, ProjectLoadKind.Find, null),
            new SearchNode(second.ConfigFileName, ProjectLoadKind.Find, null),
            new SearchNode(findOnly.ConfigFileName, findOnly.LoadKind, null),
            new SearchNode(first.ConfigFileName, first.LoadKind, null),
            new SearchNode(second.ConfigFileName, second.LoadKind, null),
        };
        Func<SearchNode, SearchNodeKey> keyFor = (SearchNode node) => new SearchNodeKey(node.ConfigFileName, node.LoadKind);

        SearchNodeKey[] remaining = [];
        CoreUtil.BreadthFirstSearchParallelEx(
            root,
            (SearchNode node) =>
            {
                if (node == root)
                {
                    return candidates;
                }
                return null;
            },
            (SearchNode _0) =>
            {
                return (false, false);
            },
            new BreadthFirstSearchOptions<SearchNodeKey, SearchNode>
            {
                PreprocessLevel = (BreadthFirstSearchLevel<SearchNodeKey, SearchNode> level) =>
                {
                    if (level.Has(keyFor(root)))
                    {
                        return;
                    }
                    ProjectCollectionBuilder.RemoveRedundantFindRequests(level, (SearchNode _0) => false);
                    level.Range((SearchNodeKey key, SearchNode _) =>
                    {
                        remaining = [.. remaining, key];
                        return true;
                    });
                },
            },
            keyFor);
        Assert.Equal(new SearchNodeKey[] { findOnly, first, second }, remaining);
    }
}
