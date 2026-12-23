// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Bundled;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.Tests.Projects.GoTest;
using Range = TsSharp.Lsp.LsProto.Range;
using Session = TsSharp.Projects.Session;

namespace TsSharp.Tests.Projects;

/// <summary>What a session has to stand that Go's tests do not cover: many threads, and thousands of edits.</summary>
[Collection(nameof(SessionStressTests))]
public sealed class SessionStressTests
{
    /// <summary>Not at the same time as other tests, whose memory would be counted.</summary>
    [CollectionDefinition(nameof(SessionStressTests), DisableParallelization = true)]
    public sealed class Alone;

    private const int FileCount = 60;

    private static string NameOf(int file) => $"/project/src/file{file}.ts";

    private static DocumentUri UriOf(int file) => (DocumentUri)("file://" + NameOf(file));

    private static string TextOf(int file)
    {
        var text = new StringBuilder();
        if (file > 0) text.Append($"import {{ value{file - 1}, Shape{file - 1} }} from './file{file - 1}';\n");
        text.Append($"export interface Shape{file} {{ id: number; name: string; next?: Shape{file}; }}\n");
        text.Append($"export const value{file}: number = {(file > 0 ? $"value{file - 1} + 1" : "0")};\n");
        for (int i = 0; i < 20; i++) text.Append($"export function fn{file}_{i}(shape: Shape{file}): string {{ return shape.name + value{file} + {i}; }}\n");
        return text.ToString();
    }

    private static (Session, SessionUtils, Dictionary<string, object>) SetupProject()
    {
        var files = new Dictionary<string, object> { ["/project/tsconfig.json"] = """{ "compilerOptions": { "strict": true, "types": [] }, "include": ["src"] }""" };
        for (int i = 0; i < FileCount; i++) files[NameOf(i)] = TextOf(i);
        // (The logger of the tests keeps everything.)
        var (init, utils) = ProjectTestUtil.GetSessionInitOptions(files, new SessionOptions
        {
            CurrentDirectory = (RootedDirectoryPath)"/",
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            TypingsLocation = ProjectTestUtil.TestTypingsDirectory,
            PositionEncoding = PositionEncodingKind.UTF8,
            WatchEnabled = true,
        }, new TypingsInstallerSetup());
        return (new Session(init), utils, files);
    }

    private static void ReplaceFirstLine(Session session, DocumentUri uri, int version, string line) =>
        session.DidChangeFile(uri, version, [
            new TextDocumentContentChangePartialOrWholeDocument
            {
                Partial = new TextDocumentContentChangePartial
                {
                    Range = new Range { Start = new Position { Line = 0, Character = 0 }, End = new Position { Line = 1, Character = 0 } },
                    Text = line + "\n",
                },
            },
        ]);

    private static void CheckFile(Session session, DocumentUri uri)
    {
        Program program = session.GetLanguageService(Context.Background, uri).GetProgram();
        SourceFile file = program.GetSourceFile(uri.FileName());
        Assert.NotNull(file);
        program.GetSemanticDiagnostics(ProjectTestUtil.WithRequestID(Context.Background), file);
    }

    [Fact]
    public void MemoryStaysFlatOverThousandsOfEdits()
    {
        var (session, utils, files) = SetupProject();
        using var close = defer(session.Close);
        DocumentUri uri = UriOf(FileCount / 2);
        session.DidOpenFile(Context.Background, uri, 1, (string)files[NameOf(FileCount / 2)], LanguageKind.TypeScript);
        string import = ((string)files[NameOf(FileCount / 2)]).Split('\n')[0];
        int version = 1;

        void Edit(int count)
        {
            for (int i = 0; i < count; i++)
            {
                ReplaceFirstLine(session, uri, ++version, $"{import} // {version}");
                if (i % 25 == 0) CheckFile(session, uri);
                else session.GetLanguageService(Context.Background, uri);
            }
            session.WaitForBackgroundTasks();
        }

        long Heap()
        {
            for (int i = 0; i < 3; i++)
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
            }
            return GC.GetTotalMemory(forceFullCollection: true);
        }

        Edit(200);
        long before = Heap();
        int parsed = session.parseCache.entries.Size();
        Edit(3000);
        long after = Heap();
        log($"heap after 200 edits: {before >> 10} KB, after 3,200: {after >> 10} KB");
        Assert.Equal(parsed, session.parseCache.entries.Size());
        Assert.Equal(1, session.programCounter.Len());
#if DEBUG
        Assert.Equal(0, session.LeakedSnapshots);
#endif
        Assert.InRange(after, 0, before + (4 << 20));
    }

    [Fact]
    public void ManyThreadsAtOnce()
    {
        var (session, utils, files) = SetupProject();
        using var close = defer(session.Close);
        const int threadCount = 6;
        for (int i = 0; i < threadCount; i++) session.DidOpenFile(Context.Background, UriOf(i * 5), 1, (string)files[NameOf(i * 5)], LanguageKind.TypeScript);
        var errors = new ConcurrentQueue<Exception>();
        var threads = new List<Thread>();

        void Start(Action work)
        {
            var thread = new Thread(
                () =>
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex)
                    {
                        errors.Enqueue(ex);
                    }
                },
                RequestThreads.StackSize);
            thread.Start();
            threads.Add(thread);
        }

        // Each of these edits its file and asks about it,
        for (int i = 0; i < threadCount; i++)
        {
            int file = i * 5;
            Start(() =>
            {
                string firstLine = TextOf(file).Split('\n')[0];
                for (int version = 2; version < 60; version++)
                {
                    ReplaceFirstLine(session, UriOf(file), version, $"{firstLine} // {version}");
                    Program program = session.GetLanguageService(Context.Background, UriOf(file)).GetProgram();
                    Assert.Contains($"// {version}\n", program.GetSourceFile((RootedFilePath)NameOf(file)).Text());
                    if (version % 5 == 0) CheckFile(session, UriOf(file));
                }
            });
        }
        // while others hold on to snapshots, change files on the disk, open and close files, and change settings.
        for (int i = 0; i < 2; i++)
        {
            Start(() =>
            {
                for (int round = 0; round < 200; round++)
                {
                    Snapshot snapshot = session.AcquireSnapshot();
                    Program program = snapshot.GetDefaultProject(UriOf(0)).Program;
                    Assert.NotNull(program.GetSourceFile((RootedFilePath)NameOf(round % FileCount)));
                    Assert.True(session.parseCache.Has(ParseCacheKey.ForFile(program.GetSourceFile((RootedFilePath)NameOf(round % FileCount)))), "a file of a held snapshot was released");
                    snapshot.Deref();
                }
            });
        }
        Start(() =>
        {
            for (int round = 0; round < 60; round++)
            {
                Assert.Null(utils.FS().WriteFile((RootedFilePath)NameOf(41), TextOf(41) + $"export const round = {round};\n"));
                session.DidChangeWatchedFiles([new FileEvent { Uri = UriOf(41), Type = FileChangeType.Changed }]);
                Thread.Sleep(1);
            }
        });
        Start(() =>
        {
            for (int round = 0; round < 40; round++)
            {
                session.DidOpenFile(Context.Background, UriOf(51), 1, TextOf(51), LanguageKind.TypeScript);
                session.GetLanguageService(Context.Background, UriOf(51));
                session.DidCloseFile(UriOf(51));
                session.Configure(UserPreferences.Default with { QuotePreference = round % 2 == 0 ? QuotePreference.Single : QuotePreference.Double });
            }
        });
        foreach (Thread thread in threads) Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "the session hangs");
        Assert.Empty(errors);
        session.WaitForBackgroundTasks();
        session.GetLanguageService(Context.Background, UriOf(0));
        Assert.Equal(1, session.programCounter.Len());
        Assert.Contains("round = 59", session.Snapshot().GetDefaultProject(UriOf(0)).Program.GetSourceFile((RootedFilePath)NameOf(41)).Text());
    }
}
