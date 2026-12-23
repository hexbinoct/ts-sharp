// Ported from TypeScript v7.1.2: tsc/internal/project/overlayfs_test.go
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

public sealed class OverlayFSTests
{
    public sealed class ProcessChangesTests
    {
        // Helper to create test OverlayFS
        private static OverlayFS createOverlayFS()
        {
            var testFS = VfsTestUtil.FromMap(new Dictionary<string, string>
            {
                ["/test1.ts"] = "// existing content",
                ["/test2.ts"] = "// existing content",
                ["/script"] = "// extensionless content",
            }, CaseSensitivity.CaseInsensitive);
            /* caseSensitivity */
            return new OverlayFS(
                testFS,
                new Dictionary<PathKey, Overlay>(),
                PositionEncodingKind.UTF16);
        }

        // Test URI constants
        private static readonly DocumentUri testURI1 = (DocumentUri)"file:///test1.ts";

        private static readonly DocumentUri testURI2 = (DocumentUri)"file:///test2.ts";

        [Fact]
        public void MultipleOpensShouldPanic()
        {
            var fs = createOverlayFS();

            var changes = new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI1,
                    Version = 1,
                    Content = "const x = 1;",
                    LanguageKind = LanguageKind.TypeScript,
                },
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI2,
                    Version = 1,
                    Content = "const y = 2;",
                    LanguageKind = LanguageKind.TypeScript,
                },
            };

            Assert.Throws<InvalidOperationException>(() => fs.ProcessChanges(changes));
        }

        [Fact]
        public void WatchCreateThenDeleteBecomesNothing()
        {
            var fs = createOverlayFS();

            var changes = new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.WatchCreate,
                    URI = testURI1,
                },
                new FileChange
                {
                    Kind = FileChangeKind.WatchDelete,
                    URI = testURI1,
                },
            };

            var (result, _) = fs.ProcessChanges(changes);
            Assert.True(result.IsEmpty());
        }

        [Fact]
        public void WatchDeleteThenCreateBecomesChange()
        {
            var fs = createOverlayFS();

            var changes = new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.WatchDelete,
                    URI = testURI1,
                },
                new FileChange
                {
                    Kind = FileChangeKind.WatchCreate,
                    URI = testURI1,
                },
            };

            var (result, _) = fs.ProcessChanges(changes);

            Assert.Equal(0, result.Created.Len());
            Assert.Equal(0, result.Deleted.Len());
            Assert.True(result.Changed.Has(testURI1));
        }

        [Fact]
        public void MultipleWatchChangesDeduplicated()
        {
            var fs = createOverlayFS();

            var changes = new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.WatchChange,
                    URI = testURI1,
                },
                new FileChange
                {
                    Kind = FileChangeKind.WatchChange,
                    URI = testURI1,
                },
                new FileChange
                {
                    Kind = FileChangeKind.WatchChange,
                    URI = testURI1,
                },
            };

            var (result, _) = fs.ProcessChanges(changes);

            Assert.True(result.Changed.Has(testURI1));
            Assert.Equal(1, result.Changed.Len());
            Assert.True(result.DiskChanged.Has(testURI1));
        }

        [Fact]
        public void SaveMarksOverlayAsMatchingDisk()
        {
            var fs = createOverlayFS();

            // First create an overlay
            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI1,
                    Version = 1,
                    Content = "const x = 1;",
                    LanguageKind = LanguageKind.TypeScript,
                },
            });
            // Then save
            Assert.Null(fs.host.WriteFile(testURI1.FileName(), "const x = 1;"));
            var (result, _) = fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Save,
                    URI = testURI1,
                },
            });
            Assert.Equal(0, result.Changed.Len());
            Assert.True(result.DiskChanged.Has(testURI1));
            Assert.False(result.IsEmpty());

            // Check that the overlay is marked as matching disk text
            var fh = fs.GetFile(testURI1.FileName());
            Assert.NotNull(fh);
            Assert.True(fh.MatchesDiskText());
        }

        [Fact]
        public void SaveFollowedByEditRecordsDiskChange()
        {
            var fs = createOverlayFS();
            const string savedContent = "const x = 1;";
            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI1,
                    Version = 1,
                    Content = savedContent,
                    LanguageKind = LanguageKind.TypeScript,
                },
            });
            Assert.Null(fs.host.WriteFile(testURI1.FileName(), savedContent));

            var (result, _) = fs.ProcessChanges(new FileChange[]
            {
                new FileChange { Kind = FileChangeKind.Save, URI = testURI1 },
                new FileChange
                {
                    Kind = FileChangeKind.Change,
                    URI = testURI1,
                    Version = 2,
                    Changes = new TextDocumentContentChangePartialOrWholeDocument[] { new TextDocumentContentChangePartialOrWholeDocument
                    {
                        WholeDocument = new TextDocumentContentChangeWholeDocument { Text = "const x = 2;" },
                    } },
                },
            });

            Assert.True(result.DiskChanged.Has(testURI1));
            Assert.False(fs.GetFile(testURI1.FileName()).MatchesDiskText());
        }

        /* SETUP
        foreach (var test in new (string name, FileChangeKind diskChange, FileChangeKind transition)[]
        {
            (name: "watch then open", diskChange: FileChangeKind.WatchChange, transition: FileChangeKind.Open),
            (name: "save then reopen", diskChange: FileChangeKind.Save, transition: FileChangeKind.Open),
            (name: "save then close", diskChange: FileChangeKind.Save, transition: FileChangeKind.Close),
        })
        {
            // test.name
            {
                var fs = createOverlayFS();
                const string savedContent = "const x = 1;";
                if (test.diskChange == FileChangeKind.Save)
                {
                    fs.ProcessChanges(new FileChange[] { new FileChange
                    {
                        Kind = FileChangeKind.Open,
                        URI = testURI1,
                        Version = 1,
                        Content = savedContent,
                        LanguageKind = LanguageKind.TypeScript,
                    } });
                }
                Assert.Null(fs.host.WriteFile(testURI1.FileName(), savedContent));

                var (result, _) = fs.ProcessChanges(new FileChange[]
                {
                    new FileChange { Kind = test.diskChange, URI = testURI1 },
                    new FileChange
                    {
                        Kind = test.transition,
                        URI = testURI1,
                        Version = 2,
                        Content = savedContent,
                        LanguageKind = LanguageKind.TypeScript,
                    },
                });

                Assert.True(result.DiskChanged.Has(testURI1));
                Assert.Equal(0, result.Changed.Len());
            }
        }
        */
        [Fact]
        public void OpenFallsBackToFileExtensionForUnknownLanguageKind()
        {
            var fs = createOverlayFS();
            var uri = (DocumentUri)"file:///test1.mts";

            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = uri,
                    Version = 1,
                    Content = "export const x = 1;",
                    LanguageKind = (LanguageKind)"mts",
                },
            });

            var fh = fs.GetFile(uri.FileName());
            Assert.NotNull(fh);
            Assert.Equal(ScriptKind.TS, fh.Kind());
        }

        [Fact]
        public void OpenExtensionlessFilePreservesUnknownScriptKind()
        {
            var fs = createOverlayFS();
            var uri = (DocumentUri)"file:///script";

            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = uri,
                    Version = 1,
                    Content = "const x = 1;",
                    LanguageKind = (LanguageKind)"plaintext",
                },
            });

            var fh = fs.GetFile(uri.FileName());
            Assert.NotNull(fh);
            Assert.Equal(ScriptKind.Unknown, fh.Kind());
        }

        [Fact]
        public void ExtensionlessDiskFilePreservesUnknownScriptKind()
        {
            var fs = createOverlayFS();

            var fh = fs.GetFile((RootedFilePath)"/script");
            Assert.NotNull(fh);
            Assert.Equal(ScriptKind.Unknown, fh.Kind());
        }

        [Fact]
        public void WatchChangeOnOverlayMarksAsNotMatchingDisk()
        {
            var fs = createOverlayFS();

            // First create an overlay
            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI1,
                    Version = 1,
                    Content = "const x = 1;",
                    LanguageKind = LanguageKind.TypeScript,
                },
            });
            Assert.False(fs.GetFile(testURI1.FileName()).MatchesDiskText());

            // Then save
            Assert.Null(fs.host.WriteFile(testURI1.FileName(), "const x = 1;"));
            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Save,
                    URI = testURI1,
                },
            });
            Assert.True(fs.GetFile(testURI1.FileName()).MatchesDiskText());

            // Now process a watch change
            Assert.Null(fs.host.WriteFile(testURI1.FileName(), "const x = 2;"));
            var (result, _) = fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.WatchChange,
                    URI = testURI1,
                },
            });
            Assert.Equal(0, result.Changed.Len());
            Assert.True(result.DiskChanged.Has(testURI1));
            Assert.False(fs.GetFile(testURI1.FileName()).MatchesDiskText());
        }

        [Fact]
        public void SaveAndWatchCreateCompareOverlayWithDiskInEitherOrder()
        {
            foreach (var test in new (string name, FileChange[] changes)[]
            {
                (
                    name: "save then create",
                    changes: new FileChange[]
                    {
                        new FileChange { Kind = FileChangeKind.Save, URI = testURI1 },
                        new FileChange { Kind = FileChangeKind.WatchCreate, URI = testURI1 },
                    }
                ),
                (
                    name: "create then save",
                    changes: new FileChange[]
                    {
                        new FileChange { Kind = FileChangeKind.WatchCreate, URI = testURI1 },
                        new FileChange { Kind = FileChangeKind.Save, URI = testURI1 },
                    }
                ),
            })
            {
                // test.name
                {
                    var fs = createOverlayFS();
                    const string overlayContent = "const value = 'overlay';";
                    fs.ProcessChanges(new FileChange[]
                    {
                        new FileChange
                        {
                            Kind = FileChangeKind.Open,
                            URI = testURI1,
                            Version = 1,
                            Content = overlayContent,
                            LanguageKind = LanguageKind.TypeScript,
                        },
                    });
                    Assert.Null(fs.host.WriteFile(testURI1.FileName(), "const value = 'disk';"));

                    fs.ProcessChanges(test.changes);

                    var file = fs.GetFile(testURI1.FileName());
                    Assert.NotNull(file);
                    Assert.Equal(overlayContent, file.Content());
                    Assert.False(file.MatchesDiskText());
                }
            }
        }

        [Fact]
        public void SaveWithoutOverlayShouldNotPanic()
        {
            var fs = createOverlayFS();

            // Save a file that was never opened (no overlay exists).
            // This can happen when an editor sends didSave for a file
            // that is not managed by the LSP server (e.g., package.json).
            var (result, _) = fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Save,
                    URI = testURI1,
                },
            });
            // Should be treated as a disk change
            Assert.True(result.Changed.Has(testURI1));
        }

        [Fact]
        public void CloseAndChangeWithoutOverlayShouldNotPanic()
        {
            var fs = createOverlayFS();

            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI1,
                    Version = 1,
                    Content = "const x = 1;",
                    LanguageKind = LanguageKind.TypeScript,
                },
            });
            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Close,
                    URI = testURI1,
                },
            });

            var (result, _) = fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Close,
                    URI = testURI1,
                },
            });

            Assert.True(result.IsEmpty());

            (result, _) = fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Change,
                    URI = testURI1,
                    Version = 2,
                    Changes = new TextDocumentContentChangePartialOrWholeDocument[]
                    {
                        new TextDocumentContentChangePartialOrWholeDocument
                        {
                            WholeDocument = new TextDocumentContentChangeWholeDocument
                            {
                                Text = "const x = 1;",
                            },
                        },
                    },
                },
            });

            Assert.True(result.IsEmpty());
        }

        [Fact]
        public void CloseThenOpenInSameBatchMarksAsChanged()
        {
            var fs = createOverlayFS();

            // First create an overlay
            fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI1,
                    Version = 1,
                    Content = "const x = 1;",
                    LanguageKind = LanguageKind.TypeScript,
                },
            });

            // Now close and reopen in the same batch (like Neovim does for file reload)
            var (result, _) = fs.ProcessChanges(new FileChange[]
            {
                new FileChange
                {
                    Kind = FileChangeKind.Close,
                    URI = testURI1,
                },
                new FileChange
                {
                    Kind = FileChangeKind.Open,
                    URI = testURI1,
                    Version = 0,
                    Content = "const x = 2;",
                    LanguageKind = LanguageKind.TypeScript,
                },
            });

            // Should not be marked as opened since it was already open
            Assert.True(result.Opened == (DocumentUri)"", "close then open should not mark as opened");
            // Should also be marked as changed since it was closed and reopened
            Assert.True(result.Changed.Has(testURI1), "close then open should mark as changed");
            // Should have the new content
            var fh = fs.GetFile(testURI1.FileName());
            Assert.Equal("const x = 2;", fh.Content());
        }
    }

    [Fact]
    public void OverlayFSFileSystem()
    {
        var host = VfsTestUtil.FromMap(new Dictionary<string, string>
        {
            ["/virtual"] = "host file",
        }, CaseSensitivity.CaseInsensitive);
        var overlays = new Dictionary<PathKey, Overlay>
        {
            [(PathKey)"/virtual/nested/file.ts"] = new Overlay((RootedFilePath)"/virtual/nested/file.ts", "overlay", 1, ScriptKind.TS),
        };
        var fileSystem = new OverlayFS(host, overlays, PositionEncodingKind.UTF16);

        Assert.True(fileSystem.DirectoryExists((RootedDirectoryPath)"/virtual"));
        Assert.False(fileSystem.FileExists((RootedFilePath)"/virtual"));
        Assert.True(fileSystem.Stat((RootedPath)"/virtual").IsDir);
        var (content, ok) = fileSystem.ReadFile((RootedFilePath)"/virtual/nested/file.ts");
        Assert.True(ok);
        Assert.Equal("overlay", content);

        var rootEntries = fileSystem.GetAccessibleEntries((RootedDirectoryPath)"/");
        Assert.True(rootEntries.Directories.Contains("virtual"));
        Assert.False(rootEntries.Files.Contains("virtual"));
    }
}
