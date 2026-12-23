// Ported from TypeScript v7.1.2: tsc/internal/project/refcountcache_test.go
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

public sealed class RefCountCacheTests
{
    [Fact]
    public void ContentMappedParseCacheBundleLifetime()
    {
        var cache = new ContentMappedParseCache(new RefCountCacheOptions());
        var key = new ContentMappedParseCacheKey(new ParseOptionsKey(new SourceFileParseOptions { FileName = (RootedFilePath)"/component.vue", PathKey = (PathKey)"/component.vue" }), default);
        var canonical = new SourceFile();
        var supplemental = new SourceFile();
        var produced = new SourceFiles { Canonical = canonical, Supplemental = new SourceFile[] { supplemental } };

        // The cache owns the complete transform result as one value, so reuse preserves every file's identity.
        var (acquired, err) = cache.AcquireOrError(key, () =>
        {
            return (produced, null);
        });
        Assert.Null(err);
        Assert.Same(canonical, acquired.Canonical);
        Assert.Same(supplemental, acquired.Supplemental[0]);
        (var reused, err) = cache.AcquireOrError(key, () => throw new InvalidOperationException("cached bundle should be reused"));
        Assert.Null(err);
        Assert.Same(canonical, reused.Canonical);
        Assert.Same(supplemental, reused.Supplemental[0]);

        // Canonical and supplemental files share the bundle's refcount and disappear after its final release.
        cache.Deref(key);
        Assert.True(cache.Has(key));
        cache.Deref(key);
        Assert.False(cache.Has(key));
    }

    [Fact]
    public void ContentMappedParseCacheKeyReconstruction()
    {
        var acquireOptions = new SourceFileParseOptions { FileName = (RootedFilePath)"/component.box", PathKey = (PathKey)"/component.box" };
        var mappedOptions = acquireOptions;
        mappedOptions.ExternalModuleIndicatorOptions.Force = true;
        var hash = HashExtensions.HashText("cache key");
        var file = TsSharp.Parsing.ParserUtil.ParseSourceFile(mappedOptions, "export {};", ScriptKind.TS);
        file.Hash = hash;
        file.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            ContentMapper = "mapper",
            ParseOptions = acquireOptions,
        });
        var expected = new ContentMappedParseCacheKey(new ParseOptionsKey(acquireOptions), hash);
        Assert.Equal(expected, ContentMappedParseCacheKey.ForFile(file));

        var duplicate = new DuplicateSourceFile
        {
            ParseOptions = mappedOptions,
            ContentMapperParseOptions = acquireOptions,
            Hash = hash,
            ContentMapper = "mapper",
        };
        Assert.Equal(expected, ContentMappedParseCacheKey.ForDuplicate(duplicate));
    }

    [Fact]
    public void ParseCacheBindsBeforePublishing()
    {
        const string fileName = "/index.js";
        var fileHandle = new Overlay(TsPathUtil.RootedFilePathFromNormalized(fileName), "module.exports = 0;", 1, ScriptKind.JS);
        var parseOptions = new SourceFileParseOptions
        {
            FileName = (RootedFilePath)fileName,
            PathKey = (PathKey)fileName,
        };
        var key = new ParseCacheKey(parseOptions, fileHandle.Hash(), fileHandle.Kind());
        var cache = new ParseCache(new RefCountCacheOptions());

        var file = cache.Acquire(key, fileHandle);
        using var defer1 = defer(() => cache.Deref(key));

        Assert.True(file.IsBound());
        Assert.NotNull(file.CommonJSModuleIndicator);
    }

    [Fact]
    public void ParseCacheAcquireExistingUsesFullKey()
    {
        const string fileName = "/index.ts";
        var fileHandle = new CachedFile((RootedFilePath)fileName, "export {};");
        var key = new ParseCacheKey(new SourceFileParseOptions
        {
            FileName = (RootedFilePath)fileName,
            PathKey = (PathKey)fileName,
        }, fileHandle.Hash(), ScriptKind.TS);
        var cache = new ParseCache(new RefCountCacheOptions());
        var file = cache.Acquire(key, fileHandle);

        var (acquired, ok) = cache.AcquireExisting(key);
        Assert.True(ok);
        Assert.Same(file, acquired);
        cache.Deref(key);

        var options = key.Options.Options;
        var mismatches = new Dictionary<string, ParseCacheKey>
        {
            ["file name"] = new(new SourceFileParseOptions { FileName = (RootedFilePath)"/INDEX.ts", PathKey = options.PathKey }, key.Hash, key.ScriptKind),
            ["path"] = new(new SourceFileParseOptions { FileName = options.FileName, PathKey = (PathKey)"/INDEX.ts" }, key.Hash, key.ScriptKind),
            ["hash"] = new(options, HashExtensions.HashText("different"), key.ScriptKind),
            ["script kind"] = new(options, key.Hash, ScriptKind.TSX),
            ["jsx parse option"] = new(
                new SourceFileParseOptions
                {
                    FileName = options.FileName,
                    PathKey = options.PathKey,
                    ExternalModuleIndicatorOptions = new ExternalModuleIndicatorOptions { JSX = true },
                },
                key.Hash,
                key.ScriptKind),
            ["force parse option"] = new(
                new SourceFileParseOptions
                {
                    FileName = options.FileName,
                    PathKey = options.PathKey,
                    ExternalModuleIndicatorOptions = new ExternalModuleIndicatorOptions { Force = true },
                },
                key.Hash,
                key.ScriptKind),
        };
        foreach (var (name, mismatch) in mismatches)
        {
            var (_, found) = cache.AcquireExisting(mismatch);
            Assert.False(found, name);
            Assert.False(cache.Has(mismatch), name);
        }

        cache.Deref(key);
        Assert.False(cache.Has(key));
    }

    [Fact]
    public void RefCountCacheAcquireExisting()
    {
        var parseCount = 0;
        var cache = new RefCountCache<string, int, int>(new RefCountCacheOptions(), (string key, int value) =>
        {
            parseCount++;
            return value;
        });

        var (value, ok) = cache.AcquireExisting("missing");
        Assert.Equal(0, value);
        Assert.False(ok);
        Assert.Equal(0, parseCount);

        Assert.Equal(1, cache.Acquire("key", 1));
        (value, ok) = cache.AcquireExisting("key");
        Assert.True(ok);
        Assert.Equal(1, value);
        Assert.Equal(1, parseCount);

        cache.Deref("key");
        Assert.True(cache.Has("key"));
        cache.Deref("key");
        Assert.False(cache.Has("key"));

        (value, ok) = cache.AcquireExisting("key");
        Assert.Equal(0, value);
        Assert.False(ok);
        Assert.Equal(1, parseCount);
    }

    [Fact]
    public void RefCountCacheAcquireExistingRacesFinalRelease()
    {
        for (int i = 0; i < 100; i++)
        {
            var cache = new RefCountCache<string, int, int>(new RefCountCacheOptions(), (string _, int value) => value);
            var value = 1;
            cache.Acquire("key", value);

            using var start = new ManualResetEventSlim();
            bool acquired = false;
            var task = go(() =>
            {
                start.Wait();
                (_, acquired) = cache.AcquireExisting("key");
            });
            start.Set();
            cache.Deref("key");
            wait(task);
            if (acquired) cache.Deref("key");
            Assert.False(cache.Has("key"));
        }
    }

    public sealed class RefCountingCachesTests
    {
        private static Session setup(Dictionary<string, object> files)
        {
            var fs = BundledUtil.WrapFS(VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive));
            var session = new Session(new SessionInit
            {
                BackgroundCtx = Context.Background,
                Options = new SessionOptions
                {
                    CurrentDirectory = (RootedDirectoryPath)"/",
                    DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                    TypingsLocation = (RootedDirectoryPath)"/home/src/Library/Caches/typescript",
                    PositionEncoding = PositionEncodingKind.UTF8,
                    WatchEnabled = false,
                    LoggingEnabled = false,
                },
                FS = fs,
            });
            return session;
        }

        public sealed class ParseCacheTests
        {
            private static Dictionary<string, object> files => new Dictionary<string, object>
            {
                ["/user/username/projects/myproject/src/main.ts"] = "const x = 1;",
                ["/user/username/projects/myproject/src/utils.ts"] = "export function util() {}",
            };

            [Fact]
            public void ReuseUnchangedFile()
            {
                var session = setup(files);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/main.ts", 1, (string)files["/user/username/projects/myproject/src/main.ts"], LanguageKind.TypeScript);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/utils.ts", 1, (string)files["/user/username/projects/myproject/src/utils.ts"], LanguageKind.TypeScript);
                var snapshot = session.Snapshot();
                var program = snapshot.ProjectCollection.InferredProject().Program;
                var main = program.GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/main.ts");
                var utils = program.GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/utils.ts");
                var (mainEntry, _) = session.parseCache.entries.Load(new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind));
                var (utilsEntry, _) = session.parseCache.entries.Load(new ParseCacheKey(utils.ParseOptions(), utils.Hash, utils.ScriptKind));
                Assert.Equal(1, mainEntry.refCount);
                Assert.Equal(1, utilsEntry.refCount);

                session.DidChangeFile((DocumentUri)"file:///user/username/projects/myproject/src/main.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
                {
                    new TextDocumentContentChangePartialOrWholeDocument
                    {
                        Partial = new TextDocumentContentChangePartial
                        {
                            Range = new Range
                            {
                                Start = new Position { Line = 0, Character = 0 },
                                End = new Position { Line = 0, Character = 12 },
                            },
                            Text = "const x = 2;",
                        },
                    },
                });
                var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/main.ts");
                session.WaitForBackgroundTasks();
                var newMain = ls.GetProgram().GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/main.ts");
                var (newMainEntry, _) = session.parseCache.entries.Load(new ParseCacheKey(newMain.ParseOptions(), newMain.Hash, newMain.ScriptKind));
                Assert.NotSame(main, newMain);
                Assert.NotSame(mainEntry, newMainEntry);
                Assert.Same(utils, ls.GetProgram().GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/utils.ts"));
                // Old snapshot is deref'd immediately when replaced by UpdateSnapshot,
                // so old mainEntry is already disposed and utils refCount is already 1.
                Assert.Equal(0, mainEntry.refCount);
                Assert.Equal(1, newMainEntry.refCount);
                Assert.Equal(1, utilsEntry.refCount);
            }

            [Fact]
            public void ReleaseFileOnClose()
            {
                var session = setup(files);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/main.ts", 1, (string)files["/user/username/projects/myproject/src/main.ts"], LanguageKind.TypeScript);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/utils.ts", 1, (string)files["/user/username/projects/myproject/src/utils.ts"], LanguageKind.TypeScript);
                var snapshot = session.Snapshot();
                var program = snapshot.ProjectCollection.InferredProject().Program;
                var main = program.GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/main.ts");
                var utils = program.GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/utils.ts");
                var (mainEntry, _) = session.parseCache.entries.Load(new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind));
                var (utilsEntry, _) = session.parseCache.entries.Load(new ParseCacheKey(utils.ParseOptions(), utils.Hash, utils.ScriptKind));
                Assert.Equal(1, mainEntry.refCount);
                Assert.Equal(1, utilsEntry.refCount);

                session.DidCloseFile((DocumentUri)"file:///user/username/projects/myproject/src/main.ts");
                session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/utils.ts");
                session.WaitForBackgroundTasks();
                Assert.Equal(1, utilsEntry.refCount);
                Assert.Equal(0, mainEntry.refCount);
                (mainEntry, var ok) = session.parseCache.entries.Load(new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind));
                Assert.False(ok);
            }

            [Fact]
            public void UnchangedProgramDoesNotOverRef()
            {
                // When a program is reused across snapshots without changes, we should
                // not accumulate extra refs. The ref count should stay at 1 per source file
                // until the program is finally disposed.
                var session = setup(files);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/main.ts", 1, (string)files["/user/username/projects/myproject/src/main.ts"], LanguageKind.TypeScript);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/utils.ts", 1, (string)files["/user/username/projects/myproject/src/utils.ts"], LanguageKind.TypeScript);

                // Get first snapshot and capture the program/entries
                var snapshot1 = session.Snapshot();
                var program1 = snapshot1.ProjectCollection.InferredProject().Program;
                var main = program1.GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/main.ts");
                var (mainEntry, _) = session.parseCache.entries.Load(new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind));
                Assert.Equal(1, mainEntry.refCount);

                // Change utils.ts to trigger a new snapshot, but main.ts stays the same
                // so main's source file should be reused.
                session.DidChangeFile((DocumentUri)"file:///user/username/projects/myproject/src/utils.ts", 2, new TextDocumentContentChangePartialOrWholeDocument[]
                {
                    new TextDocumentContentChangePartialOrWholeDocument
                    {
                        Partial = new TextDocumentContentChangePartial
                        {
                            Range = new Range
                            {
                                Start = new Position { Line = 0, Character = 0 },
                                End = new Position { Line = 0, Character = 25 },
                            },
                            Text = "export function util2() {}",
                        },
                    },
                });

                // Get second snapshot - main.ts should be reused (program is new but shares source files)
                var ls = session.GetLanguageService(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/main.ts");
                session.WaitForBackgroundTasks();
                var program2 = ls.GetProgram();
                var main2 = program2.GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/main.ts");
                Assert.Same(main2, main);

                // main.ts refCount should be 1: the old snapshot was immediately deref'd
                // when replaced, so only the new snapshot holds a ref.
                (mainEntry, _) = session.parseCache.entries.Load(new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind));
                Assert.Equal(1, mainEntry.refCount);

                // Close files to trigger cleanup
                session.DidCloseFile((DocumentUri)"file:///user/username/projects/myproject/src/main.ts");
                session.DidCloseFile((DocumentUri)"file:///user/username/projects/myproject/src/utils.ts");
                session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
                session.WaitForBackgroundTasks();

                // Entry should now be gone (refCount 0, deleted)
                (mainEntry, var ok) = session.parseCache.entries.Load(new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind));
                if (ok)
                {
                    log($"Entry still exists with refCount={mainEntry.refCount}");
                }
                Assert.False(ok, "entry should be deleted after program is disposed");
            }

            [Fact]
            public void FallbackRebuildDoesNotDoubleRefChangedFile()
            {
                var testFiles = new Dictionary<string, object>
                {
                    ["/user/username/projects/myproject/src/main.ts"] = "const x = 1;",
                    ["/user/username/projects/myproject/src/utils.ts"] = "export const util = 1;",
                };
                var session = setup(testFiles);
                var mainURI = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
                session.DidOpenFile(Context.Background, mainURI, 1, (string)testFiles["/user/username/projects/myproject/src/main.ts"], LanguageKind.TypeScript);

                session.GetLanguageService(Context.Background, mainURI);

                session.DidChangeFile(mainURI, 2, new TextDocumentContentChangePartialOrWholeDocument[]
                {
                    new TextDocumentContentChangePartialOrWholeDocument
                    {
                        WholeDocument = new TextDocumentContentChangeWholeDocument
                        {
                            Text = "import { util } from \"./utils\";\nconst x = util;",
                        },
                    },
                });

                var lsAfter = session.GetLanguageService(Context.Background, mainURI);
                session.WaitForBackgroundTasks();

                var project = session.Snapshot().ProjectCollection.InferredProject();
                Assert.NotNull(project);
                Assert.Equal(ProgramUpdateKind.NewFiles, project.ProgramUpdateKind);

                var main = lsAfter.GetProgram().GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/main.ts");
                var mainKey = new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind);
                var (mainEntry, ok) = session.parseCache.entries.Load(mainKey);
                Assert.True(ok);
                Assert.Equal(1, mainEntry.refCount);

                session.DidCloseFile(mainURI);
                session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
                session.WaitForBackgroundTasks();

                (_, ok) = session.parseCache.entries.Load(mainKey);
                Assert.False(ok);
            }

            [Fact]
            public void CaseOnlyDuplicateLoadsAreReleasedOnDispose()
            {
                var testFiles = new Dictionary<string, object>
                {
                    ["/user/username/projects/myproject/src/main.ts"] = "import { util as a } from \"./utils\";\nimport { util as b } from \"./UTILS\";\nconst x = a + b;",
                    ["/user/username/projects/myproject/src/utils.ts"] = "export const util = 1;",
                };
                var session = setup(testFiles);
                var mainURI = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
                session.DidOpenFile(Context.Background, mainURI, 1, (string)testFiles["/user/username/projects/myproject/src/main.ts"], LanguageKind.TypeScript);

                var ls = session.GetLanguageService(Context.Background, mainURI);

                int projectEntries = 0;
                session.parseCache.entries.Range((key, _) =>
                {
                    if (key.Options.Options.FileName.AsString().StartsWith("/user/username/projects/myproject/src/", StringComparison.Ordinal))
                    {
                        projectEntries++;
                    }
                    return true;
                });
                Assert.Equal(3, projectEntries);

                var utils = ls.GetProgram().GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/utils.ts");
                Assert.NotNull(utils);

                session.DidCloseFile(mainURI);
                session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
                session.WaitForBackgroundTasks();

                projectEntries = 0;
                session.parseCache.entries.Range((key, _) =>
                {
                    if (key.Options.Options.FileName.AsString().StartsWith("/user/username/projects/myproject/src/", StringComparison.Ordinal))
                    {
                        projectEntries++;
                    }
                    return true;
                });
                Assert.Equal(0, projectEntries);
            }

            [Fact]
            public void CaseOnlyDuplicateImportedFromMultipleFilesIsRefcountedOnce()
            {
                // A file reached through a case-only-different file name from more than one
                // import site is parsed and acquired in the parse cache exactly once (same-casing
                // loads dedupe), but it must also be recorded as a duplicate exactly once.
                // Recording it once per import site would release it from the parse cache more
                // times than it was acquired, deleting the live entry out from under a program
                // that still references it and panicking the next time it is ref'd during a clone.
                var testFiles = new Dictionary<string, object>
                {
                    // entry.ts imports the canonical casing first, then pulls in a.ts and b.ts,
                    // which both import the same file through an upper-cased name.
                    ["/user/username/projects/myproject/src/entry.ts"] = "import { dep } from './sub/dep';\nimport './a';\nimport './b';\nexport const e = dep;",
                    ["/user/username/projects/myproject/src/a.ts"] = "import { dep } from './sub/DEP';\nexport const a = dep;",
                    ["/user/username/projects/myproject/src/b.ts"] = "import { dep } from './sub/DEP';\nexport const b = dep;",
                    ["/user/username/projects/myproject/src/sub/dep.ts"] = "export const dep = 1;",
                    ["/user/username/projects/myproject/src/c.ts"] = "export const c = 1;",
                };
                var session = setup(testFiles);
                var entryURI = (DocumentUri)"file:///user/username/projects/myproject/src/entry.ts";
                session.DidOpenFile(Context.Background, entryURI, 1, (string)testFiles["/user/username/projects/myproject/src/entry.ts"], LanguageKind.TypeScript);

                var ls = session.GetLanguageService(Context.Background, entryURI);

                // The upper-cased name is recorded as a duplicate, and it should appear exactly once.
                var program = ls.GetProgram();
                ParseCacheKey[] dupKeys = [];
                foreach (var dup in program.DuplicateSourceFiles())
                {
                    if (dup.ParseOptions.FileName.AsString().EndsWith("/sub/DEP.ts", StringComparison.Ordinal))
                    {
                        dupKeys = [.. dupKeys, new ParseCacheKey(dup.ParseOptions, dup.Hash, dup.ScriptKind)];
                    }
                }
                Assert.Single(dupKeys);
                var (dupEntry, ok) = session.parseCache.entries.Load(dupKeys[0]);
                Assert.True(ok, "duplicate entry should exist in the parse cache");
                Assert.Equal(1, dupEntry.refCount);

                // Force a full program rebuild (adding an import changes the file's module
                // structure). The old snapshot is disposed, releasing each of its source and
                // duplicate files exactly once. If the duplicate were recorded twice, the
                // shared cache entry would be released to zero and deleted here even though
                // the new program still references it.
                session.DidChangeFile(entryURI, 2, new TextDocumentContentChangePartialOrWholeDocument[]
                {
                    new TextDocumentContentChangePartialOrWholeDocument
                    {
                        WholeDocument = new TextDocumentContentChangeWholeDocument
                        {
                            Text = "import { dep } from \"./sub/dep\";\nimport \"./a\";\nimport \"./b\";\nimport \"./c\";\nexport const e = dep;",
                        },
                    },
                });
                var lsAfterRebuild = session.GetLanguageService(Context.Background, entryURI);
                session.WaitForBackgroundTasks();

                // Every parse-cache key referenced by the live program must still exist.
                var rebuiltProgram = lsAfterRebuild.GetProgram();
                Action<ParseCacheKey> assertKeyAlive = (ParseCacheKey key) =>
                {
                    var (_, alive) = session.parseCache.entries.Load(key);
                    Assert.True(alive, $"live program references a deleted parse-cache entry: {key.Options.Options.FileName}");
                };
                foreach (var file in rebuiltProgram.SourceFiles())
                {
                    assertKeyAlive(new ParseCacheKey(file.ParseOptions(), file.Hash, file.ScriptKind));
                }
                foreach (var dup in rebuiltProgram.DuplicateSourceFiles())
                {
                    assertKeyAlive(new ParseCacheKey(dup.ParseOptions, dup.Hash, dup.ScriptKind));
                }

                // An incremental (clone) update re-references the duplicate files; this must
                // not panic with "cache entry not found".
                session.DidChangeFile(entryURI, 3, new TextDocumentContentChangePartialOrWholeDocument[]
                {
                    new TextDocumentContentChangePartialOrWholeDocument
                    {
                        WholeDocument = new TextDocumentContentChangeWholeDocument
                        {
                            Text = "import { dep } from './sub/dep';\nimport './a';\nimport './b';\nimport './c';\nexport const e = dep + 0;",
                        },
                    },
                });
                session.GetLanguageService(Context.Background, entryURI);
                session.WaitForBackgroundTasks();

                // Closing the project releases everything cleanly.
                // (The configured project is not disposed until another file in another project is opened,
                // so we open an untitled file to trigger that.)
                session.DidCloseFile(entryURI);
                session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
                session.WaitForBackgroundTasks();

                var projectEntries = 0;
                session.parseCache.entries.Range((key, _) =>
                {
                    if (key.Options.Options.FileName.AsString().StartsWith("/user/username/projects/myproject/src/", StringComparison.Ordinal))
                    {
                        projectEntries++;
                    }
                    return true;
                });
                Assert.Equal(0, projectEntries);
            }
        }

        public sealed class ExtendedConfigCacheTests
        {
            private static Dictionary<string, object> files => new Dictionary<string, object>
            {
                ["/user/username/projects/myproject/tsconfig.json"] = """
                {
                    "extends": "./tsconfig.base.json"
                }
                """,
                ["/user/username/projects/myproject/tsconfig.base.json"] = """
                {
                    "compilerOptions": {}
                }
                """,
                ["/user/username/projects/myproject/src/main.ts"] = "const x = 1;",
            };

            [Fact]
            public void ReleaseExtendedConfigsWithProjectClose()
            {
                var session = setup(files);
                session.DidOpenFile(Context.Background, (DocumentUri)"file:///user/username/projects/myproject/src/main.ts", 1, (string)files["/user/username/projects/myproject/src/main.ts"], LanguageKind.TypeScript);
                var snapshot = session.Snapshot();
                var config = snapshot.ConfigFileRegistry.GetConfig((PathKey)"/user/username/projects/myproject/tsconfig.json");
                Assert.Equal((RootedFilePath)"/user/username/projects/myproject/tsconfig.base.json", config.ExtendedSourceFiles()[0]);
                var (extendedConfigEntry, _) = session.extendedConfigCache.entries.Load((PathKey)"/user/username/projects/myproject/tsconfig.base.json");
                Assert.Single(extendedConfigEntry.owners);

                session.DidCloseFile((DocumentUri)"file:///user/username/projects/myproject/src/main.ts");
                session.DidOpenFile(Context.Background, (DocumentUri)"untitled:Untitled-1", 1, "", LanguageKind.TypeScript);
                session.WaitForBackgroundTasks();
                var (_, ok) = session.extendedConfigCache.entries.Load((PathKey)"/user/username/projects/myproject/tsconfig.base.json");
                Assert.False(ok);
            }

            [Fact]
            public void ReleaseCacheEntriesForUnretainedClone()
            {
                var session = setup(files);
                var uri = (DocumentUri)"file:///user/username/projects/myproject/src/main.ts";
                var baseSnapshot = session.Snapshot();
                var extendedConfigPath = (PathKey)"/user/username/projects/myproject/tsconfig.base.json";
                var (ctx, cancel) = Context.WithCancel(Context.Background);
                cancel();
                var clone = baseSnapshot.Clone(ctx, new SnapshotChange
                {
                    Reason = UpdateReason.RequestedLanguageServiceProjectNotLoaded,
                    Request = new ResourceRequest { Documents = [uri] },
                }, baseSnapshot.overlays(), null, null);

                var project = clone.GetDefaultProject(uri);
                Assert.NotNull(project);
                Assert.Equal(clone.ID(), project.ProgramLastUpdate);

                var main = project.Program.GetSourceFile((RootedFilePath)"/user/username/projects/myproject/src/main.ts");
                var mainKey = new ParseCacheKey(main.ParseOptions(), main.Hash, main.ScriptKind);
                var (mainEntry, ok) = session.parseCache.entries.Load(mainKey);
                Assert.True(ok);
                Assert.Equal(1, mainEntry.refCount);

                (var extendedConfigEntry, ok) = session.extendedConfigCache.entries.Load(extendedConfigPath);
                Assert.True(ok);
                Assert.Single(extendedConfigEntry.owners);

                clone.Deref();

                (_, ok) = session.parseCache.entries.Load(mainKey);
                Assert.False(ok);

                (_, ok) = session.extendedConfigCache.entries.Load(extendedConfigPath);
                Assert.False(ok);
            }

            [Fact]
            public void CreateProgramRetainsAndReloadsExtendedConfigsFromReferencedProjects()
            {
                const string appConfigPath = "/user/username/projects/app/tsconfig.json";
                const string appFilePath = "/user/username/projects/app/index.ts";
                const string libConfigPath = "/user/username/projects/lib/tsconfig.json";
                const string libBaseConfigPath = "/user/username/projects/lib/tsconfig.base.json";
                const string libFilePath = "/user/username/projects/lib/index.ts";
                var session = setup(new Dictionary<string, object>
                {
                    [appConfigPath] = """{"compilerOptions":{"noLib":true},"files":["index.ts"],"references":[{"path":"../lib"}]}""",
                    [appFilePath] = "export const app = 1;",
                    [libConfigPath] = """{"extends":"./tsconfig.base.json","files":["index.ts"]}""",
                    [libBaseConfigPath] = """{"compilerOptions":{"composite":true,"noLib":true}}""",
                    [libFilePath] = "export const lib = 1;",
                });
                using var defer2 = defer(session.Close);
                var ctx = Context.Background;
                var appConfigKey = TsPathUtil.PathKeyFromCanonical(appConfigPath);

                var (baseSnapshot, err) = session.APIUpdate(ctx, new FileChangeSummary(), new APISnapshotRequest
                {
                    OpenProjects = CollectionsUtil.NewSetFromItems(TsPathUtil.RootedFilePathFromNormalized(appConfigPath)),
                    EnsurePrograms = CollectionsUtil.NewSetFromItems(ConfiguredProjectID.FromPathKey(appConfigKey).AsID()),
                });
                Assert.Null(err);
                using var defer3 = defer(baseSnapshot.Deref);
                var appProject = baseSnapshot.ProjectCollection.GetProject(ConfiguredProjectID.FromPathKey(appConfigKey).AsID());
                Assert.NotNull(appProject);

                var createRequest = new APISnapshotRequest { CreatePrograms = new APICreateProgramRequest[] { new APICreateProgramRequest
                {
                    RootFileNames = appProject.CommandLine.FileNames(),
                    CompilerOptions = appProject.CommandLine.CompilerOptions(),
                    ProjectReferences = appProject.CommandLine.ProjectReferences(),
                    ConfigFileParsingDiagnostics = appProject.CommandLine.Errors.ToArray(),
                } } };
                (var programSnapshot, err) = session.CloneSnapshot(
                    ctx,
                    baseSnapshot,
                    new FileChangeSummary(),
                    createRequest);
                Assert.Null(err);
                using var defer4 = defer(programSnapshot.Deref);
                var programProject = programSnapshot.CreatedPrograms()[0];
                Assert.NotNull(programProject);
                Assert.NotSame(appProject.Program, programProject.Program);

                var (extendedConfigEntry, ok) = session.extendedConfigCache.entries.Load((PathKey)libBaseConfigPath);
                Assert.True(ok);
                extendedConfigEntry.mu.Enter();
                var ownedByBaseSnapshot = extendedConfigEntry.owners.Contains(baseSnapshot.ID());
                var ownedByProgramSnapshot = extendedConfigEntry.owners.Contains(programSnapshot.ID());
                var ownerCount = extendedConfigEntry.owners.Count;
                extendedConfigEntry.mu.Exit();
                Assert.True(ownedByBaseSnapshot);
                Assert.True(ownedByProgramSnapshot);
                Assert.Equal(2, ownerCount);

                Assert.Null(session.fs.WriteFile((RootedFilePath)libBaseConfigPath, """{"compilerOptions":{"composite":true,"noLib":true,"strict":true}}"""));
                var fileChanges = new FileChangeSummary { Changed = CollectionsUtil.NewSetFromItems((DocumentUri)("file://" + libBaseConfigPath)) };
                var updateRequest = new APISnapshotRequest { EnsurePrograms = CollectionsUtil.NewSetFromItems(programProject.ID()) };
                (var updatedProgramSnapshot, err) = session.CloneSnapshot(
                    ctx,
                    programSnapshot,
                    fileChanges,
                    updateRequest);
                Assert.Null(err);
                using var defer5 = defer(updatedProgramSnapshot.Deref);
                var updatedProgramProject = updatedProgramSnapshot.ProjectCollection.GetProject(programProject.ID());
                Assert.NotNull(updatedProgramProject);
                Assert.NotSame(programProject.Program, updatedProgramProject.Program);
                var updatedReferences = updatedProgramProject.Program.GetResolvedProjectReferences();
                Assert.Single(updatedReferences);
                Assert.Equal(Tristate.TSTrue, updatedReferences[0].CompilerOptions().Strict);
            }
        }

        [Fact]
        public void FailedAPIUpdatePreservesAPIReferences()
        {
            const string configFileName = "/project/tsconfig.json";
            var session = setup(new Dictionary<string, object>
            {
                [configFileName] = """{"compilerOptions":{"noLib":true},"files":["index.ts"]}""",
                ["/project/index.ts"] = "export const value = 1;",
            });
            using var defer6 = defer(session.Close);

            var ctx = Context.Background;
            var (snapshot, err) = session.APIUpdate(ctx, new FileChangeSummary(), new APISnapshotRequest
            {
                OpenProjects = CollectionsUtil.NewSetFromItems(TsPathUtil.RootedFilePathFromNormalized(configFileName)),
            });
            Assert.Null(err);
            snapshot.Deref();

            var configPath = (PathKey)configFileName;

            (var failedSnapshot, err) = session.APIUpdate(ctx, new FileChangeSummary(), new APISnapshotRequest
            {
                CloseProjects = CollectionsUtil.NewSetFromItems(configPath),
                ReconfigurePrograms = new APIReconfigureProgramRequest[] { new APIReconfigureProgramRequest
                {
                    ProgramID = new SyntheticProjectID(999),
                } },
            });
            Assert.Contains("synthetic program not found for reconfiguration", err!.Message);
            Assert.Null(failedSnapshot);

            var apiState = session.Snapshot().ProjectCollection.apiState;
            Assert.Equal(1, apiState.OpenProjects[configPath]);
        }

        [Fact]
        public void SessionCloseReleasesTheCurrentSnapshot()
        {
            const string fileName = "/project/index.ts";
            var session = setup(new Dictionary<string, object>
            {
                [fileName] = "export const value = 1;",
            });
            session.DidOpenFile(Context.Background, (DocumentUri)("file://" + fileName), 1, "export const value = 1;", LanguageKind.TypeScript);

            var program = session.Snapshot().ProjectCollection.InferredProject().Program;
            var sourceFile = program.GetSourceFile((RootedFilePath)fileName);
            var key = new ParseCacheKey(sourceFile.ParseOptions(), sourceFile.Hash, sourceFile.ScriptKind);
            Assert.True(session.parseCache.Has(key));

            session.Close();

            Assert.False(session.parseCache.Has(key));
            Assert.Equal(0, session.programCounter.Len());
        }
    }
}
