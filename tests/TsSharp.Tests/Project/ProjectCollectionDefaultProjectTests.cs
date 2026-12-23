// Ported from TypeScript v7.1.2: tsc/internal/project/projectcollectiondefaultproject_test.go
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

public sealed class ProjectCollectionDefaultProjectTests
{
    [Fact]
    public void ProjectCollectionDefaultProject()
    {
        // Project 1 references project 2, which does not have open files.
        // File project1/dist/index.d.ts does not belong to any tsconfig.json, but is included in programs for
        // projects 3 and 4 via project 1's output.
        // When looking for a default project for project1/dist/index.d.ts,
        // we should not try to unconditionally access project 2,
        // which isn't loaded because of `disableReferencedProjectLoad`.
        var files = new Dictionary<string, object>
        {
            ["/project1/tsconfig.json"] = """
            {
                "extends": "../tsconfig.json",
                "files": [],
                "include": ["src/**/*"],
                "references": [
                    {
                        "path": "../project2"
                    }
                ],
                "compilerOptions": {
                    "composite": true,
                    "outDir": "./dist",
                    "rootDir": "./src",
                }
            }
            """,
            ["/project1/src/index.ts"] = """
            export const foo = 42;
            export type Bar = { a: string };
            """,
            ["/project1/dist/index.d.ts"] = """
            export declare const foo = 42;
            export type Bar = {
                a: string;
            };
            """,
            ["/project2/tsconfig.json"] = """
            {
                "extends": "../tsconfig.json",
                "files": [],
                "include": ["src/**/*"],
                "compilerOptions": {
                    "composite": true,
                    "outDir": "./dist",
                    "rootDir": "./src"
                }
            }
            """,
            ["/project3/tsconfig.json"] = """
            {
                "extends": "../tsconfig.json",
                "files": [],
                "include": ["src/**/*"],
                "references": [
                    {
                        "path": "../project1"
                    }
                ],
                "compilerOptions": {
                    "composite": true,
                    "outDir": "./dist",
                    "rootDir": "./src",
                }
            }
            """,
            ["/project3/src/index.ts"] = """
            import { Bar } from "../../project1/dist/index.js";
            declare const b: Bar;
            const x: string = b.a;
            """,
            ["/project4/tsconfig.json"] = """
            {
                "extends": "../tsconfig.json",
                "files": [],
                "include": ["src/**/*"],
                "references": [
                    {
                        "path": "../project1"
                    }
                ],
                "compilerOptions": {
                    "composite": true,
                    "outDir": "./dist",
                    "rootDir": "./src",
                }
            }
            """,
            ["/project4/src/index.ts"] = """
            import { Bar } from "../../project1/dist/index.js";
            declare const b: Bar;
            const x: string = b.a;
            """,
            ["/tsconfig.json"] = """
            {
                "compilerOptions": {
                    "disableReferencedProjectLoad": true,
                    "disableSolutionSearching": true,
                    "disableSourceOfProjectReferenceRedirect": true
                },
                "files": [],
                "references": [
                    {
                        "path": "./project1"
                    },
                    {
                        "path": "./project2"
                    },
                    {
                        "path": "./project3"
                    },
                    {
                        "path": "./project4"
                    }
                ]
            }
            """,
        };
        var uris = new DocumentUri[]
        {
            (DocumentUri)"file:///project1/dist/index.d.ts",
            (DocumentUri)"file:///project1/src/index.ts",
            (DocumentUri)"file:///project3/src/index.ts",
            (DocumentUri)"file:///project4/src/index.ts",
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        // Should not crash.
        foreach (var uri in uris)
        {
            var content = (string)files[((string)uri)[7..]];
            session.DidOpenFile(Context.Background, uri, 1, content, LanguageKind.TypeScript);
        }
    }
}
