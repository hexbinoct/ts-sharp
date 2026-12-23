// Ported from TypeScript v7.1.2: tsc/internal/project/untitled_test.go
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

public sealed class UntitledTests
{
    [Fact]
    public void UntitledReferences()
    {
        // First test the URI conversion functions to understand the issue
        var untitledURI = (DocumentUri)"untitled:Untitled-2";
        var convertedFileName = untitledURI.FileName();
        log($"URI '{untitledURI}' converts to filename '{convertedFileName}'");

        var backToURI = LsConvUtil.FileNameToDocumentURI(convertedFileName);
        log($"Filename '{convertedFileName}' converts back to URI '{backToURI}'");

        if ((string)backToURI != (string)untitledURI)
        {
            Assert.Fail($"Round-trip conversion failed: '{untitledURI}' -> '{convertedFileName}' -> '{backToURI}'");
        }

        // Create a test case that simulates how untitled files should work
        var testContent = """
        let x = 42;

        x

        x++;
        """;

        // Use the converted filename that DocumentURIToFileName would produce
        var untitledFileName = convertedFileName;
        // "^/untitled/ts-nul-authority/Untitled-2"
        log($"Would use untitled filename: {untitledFileName}");

        // Set up the file system with an untitled file -
        // But use a regular file first to see the current behavior
        var files = new Dictionary<string, object>
        {
            ["/Untitled-2.ts"] = testContent,
        };

        var (session, _) = ProjectTestUtil.Setup(files);

        var ctx = ProjectTestUtil.WithRequestID(Context.Background);
        session.DidOpenFile(ctx, (DocumentUri)"file:///Untitled-2.ts", 1, testContent, LanguageKind.TypeScript);

        // Get language service
        var languageService = session.GetLanguageService(ctx, (DocumentUri)"file:///Untitled-2.ts");

        // Test the filename that the source file reports
        var program = languageService.GetProgram();
        var sourceFile = program.GetSourceFile((RootedFilePath)"/Untitled-2.ts");
        log($"SourceFile.FileName() returns: '{sourceFile.FileName()}'");

        // Call ProvideReferences using the LSP method
        var uri = (DocumentUri)"file:///Untitled-2.ts";
        var lspPosition = new Position { Line = 2, Character = 0 };
        // Line 3, character 1 (0-indexed)
        var refParams = new ReferenceParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = lspPosition,
            Context = new ReferenceContext { IncludeDeclaration = true },
        };

        var (resp, err) = languageService.ProvideReferences(ctx, refParams, null);
        Assert.Null(err);

        var refs = resp.Locations;

        // Log the results
        log($"Input file URI: {uri}");
        log($"Number of references found: {refs.Length}");
        for (int i = 0; i < refs.Length; i++)
        {
            var @ref = refs[i];
            log($"Reference {i + 1}: URI={@ref.Uri}, Range={@ref.Range}");
        }

        // We expect to find 3 references
        Assert.True(refs.Length == 3, $"Expected 3 references, got {refs.Length}");

        // Also test definition using ProvideDefinition
        (var definition, err) = languageService.ProvideDefinition(ctx, uri, lspPosition);
        Assert.Null(err);
        if (definition.Locations != null)
        {
            log($"Definition found: {(definition.Locations).Length} locations");
            for (int i = 0; i < definition.Locations.Length; i++)
            {
                var loc = definition.Locations[i];
                log($"Definition {i + 1}: URI={loc.Uri}, Range={loc.Range}");
            }
        }
    }

    [Fact]
    public void UntitledFileInInferredProject()
    {
        // Test that untitled files are properly handled in inferred projects
        var testContent = """
        let x = 42;

        x

        x++;
        """;

        var (session, _) = ProjectTestUtil.Setup(new Dictionary<string, object>());

        var ctx = ProjectTestUtil.WithRequestID(Context.Background);

        // Open untitled files - these should create an inferred project
        session.DidOpenFile(ctx, (DocumentUri)"untitled:Untitled-1", 1, "x\n\n", LanguageKind.TypeScript);
        session.DidOpenFile(ctx, (DocumentUri)"untitled:Untitled-2", 1, testContent, LanguageKind.TypeScript);

        var snapshot = session.Snapshot();

        // Should have an inferred project
        Assert.NotNull(snapshot.ProjectCollection.InferredProject());

        // Get language service for the untitled file
        var languageService = session.GetLanguageService(ctx, (DocumentUri)"untitled:Untitled-2");

        var program = languageService.GetProgram();
        var untitledFileName = ((DocumentUri)"untitled:Untitled-2").FileName();
        var sourceFile = program.GetSourceFile(untitledFileName);
        Assert.NotNull(sourceFile);
        Assert.Equal(testContent, sourceFile.Text());

        // Test references on 'x' at position 13 (line 3, after "let x = 42;\n\n")
        var uri = (DocumentUri)"untitled:Untitled-2";
        var lspPosition = new Position { Line = 2, Character = 0 };
        // Line 3, character 1 (0-indexed)
        var refParams = new ReferenceParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = uri },
            Position = lspPosition,
            Context = new ReferenceContext { IncludeDeclaration = true },
        };

        var (resp, err) = languageService.ProvideReferences(ctx, refParams, null);
        Assert.Null(err);

        var refs = resp.Locations;
        log($"Number of references found: {refs.Length}");
        for (int i = 0; i < refs.Length; i++)
        {
            var @ref = refs[i];
            log($"Reference {i + 1}: URI={@ref.Uri}, Range={@ref.Range}");
            // All URIs should be untitled: URIs, not file: URIs
            Assert.True(((string)@ref.Uri).StartsWith("untitled:", StringComparison.Ordinal), $"Expected untitled: URI, got {@ref.Uri}");
        }

        // We expect to find 4 references
        Assert.True(refs.Length == 4, $"Expected 4 references, got {refs.Length}");
    }

    [Fact]
    public void ImportsInUntitled()
    {
        var files = new Dictionary<string, object>
        {
            // Make sure typings directory exists so it would actually try to fetch typings from this location
            [ProjectTestUtil.TestTypingsLocation + "/node_modules/@types/somelib/index.d.ts"] = "export const x: number;",
        };
        var (session, _) = ProjectTestUtil.Setup(files);
        var content = """
        import "https://deno.land/std@0.208.0/path/mod.ts"
                import  "./relative"

        """;
        var uri1 = (DocumentUri)"untitled:Untitled-1";
        session.DidOpenFile(Context.Background, uri1, 1, content, LanguageKind.TypeScript);

        // 2) Wait for ATA/background tasks to finish, then get a language service for the first file
        session.WaitForBackgroundTasks();
        session.GetLanguageService(Context.Background, uri1);
    }
}
