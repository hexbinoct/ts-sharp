// Ported from TypeScript v7.1.2: tsc/internal/testutil/harnessutil/harnessutil.go (makeEditorRequests),
//   checkorderfuzz.go (fuzzNodes), checkorderfuzz_ls.go (fuzzLanguageService, fuzzLSHost, and of fuzzLSResult the
//   requests that the editorfirst check order makes).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SourceMap;
using TsSharp.TsPath;
using CompilerProgram = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Baselines.Harness;

internal static class EditorRequests
{
    /// <summary>
    /// makeEditorRequests asks for signature help at every argument of each of
    /// files, its inlay hints, then hover over every name, innermost and last
    /// first. Only what the requests do to the checkers counts: the results are dropped.
    /// </summary>
    public static void Make(Context ctx, CompilerProgram program, List<SourceFile> files)
    {
        var host = new Host(program);
        var lang = new LanguageService(new ProjectID(), program, host, "");
        for (int i = files.Count - 1; i >= 0; i--)
        {
            var file = files[i];
            var uri = LsConvUtil.FileNameToDocumentURI(file.FileName());
            if (uri.FileName() != file.FileName())
            {
                // The language service cannot find a file whose name a URI does not
                // preserve.
                continue;
            }
            var document = new TextDocumentIdentifier { Uri = uri };
            Position position(int pos) => host.Converters().ToLSPPosition(file, pos).position;
            Position start(Node n) => position(ScannerUtil.GetTokenPosOfNode(n, file, false));

            var visitor = new nodeVisitor([]);
            file.ForEachChild(ref visitor);
            var nodes = visitor.nodes;
            for (int j = nodes.Count - 1; j >= 0; j--)
            {
                if (nodes[j].Parent is { } parent && AstUtil.IsCallOrNewExpression(parent) && nodes[j] != parent.Expression())
                {
                    lang.ProvideSignatureHelp(ctx, uri, start(nodes[j]), null);
                }
            }
            lang.ProvideInlayHint(ctx, new InlayHintParams { TextDocument = document, Range = new Range(position(0), position(file.Text().Length)) });
            for (int j = nodes.Count - 1; j >= 0; j--)
            {
                if (AstUtil.IsIdentifier(nodes[j]))
                {
                    lang.ProvideHover(ctx, new HoverParams { TextDocument = document, Position = start(nodes[j]) });
                }
            }
        }
    }

    /// <summary>The nodes that queryNodes queries, without the synthesized ones.</summary>
    private struct nodeVisitor(List<Node> nodes) : INodeVisitor
    {
        public readonly List<Node> nodes = nodes;

        public bool Visit(Node n)
        {
            if ((n.Flags & NodeFlags.Reparsed) == 0 && !AstUtil.PositionIsSynthesized(n.Pos())
                && (AstUtil.IsExpressionNode(n) || n.Kind == Kind.Identifier || AstUtil.IsDeclarationName(n)))
            {
                nodes.Add(n);
            }
            n.ForEachChild(ref this);
            return false;
        }
    }

    private sealed class ProjectID : TsSharp.LanguageServices.AutoImport.ProjectID
    {
        public string String() => "fuzz";
    }

    private sealed class Host : TsSharp.LanguageServices.Host
    {
        private static readonly UserPreferences s_preferences = UserPreferences.Default with
        {
            CompletionPreferences = UserPreferences.Default.CompletionPreferences with
            {
                IncludeCompletionsForModuleExports = Tristate.TSFalse,
                IncludeCompletionsForImportStatements = Tristate.TSFalse,
            },
            InlayHintsPreferences = new InlayHintsPreferences
            {
                IncludeInlayEnumMemberValueHints = Tristate.TSTrue,
                IncludeInlayFunctionLikeReturnTypeHints = Tristate.TSTrue,
                IncludeInlayFunctionParameterTypeHints = Tristate.TSTrue,
                IncludeInlayParameterNameHints = IncludeInlayParameterNameHints.All,
                IncludeInlayPropertyDeclarationTypeHints = Tristate.TSTrue,
                IncludeInlayVariableTypeHints = Tristate.TSTrue,
            },
        };

        private readonly CompilerProgram _program;
        private readonly Converters _converters;

        // Results in lib files are converted often, and computing their line
        // maps each time makes requests quadratic in their size.
        private readonly Dictionary<RootedFilePath, LSPLineMap> _lineMaps = [];

        public Host(CompilerProgram program)
        {
            _program = program;
            _converters = new Converters(PositionEncodingKind.UTF16, fileName =>
            {
                if (!_lineMaps.TryGetValue(fileName, out var lineMap))
                {
                    lineMap = program.GetSourceFile(fileName) is { } file ? LsConvUtil.ComputeLSPLineStarts(file.Text()) : null;
                    _lineMaps.Add(fileName, lineMap);
                }
                return lineMap;
            });
        }

        public CaseSensitivity CaseSensitivity() => _program.Host().FS().CaseSensitivity();

        public (string contents, bool ok) ReadFile(RootedFilePath path) => _program.Host().FS().ReadFile(path);

        public Converters Converters() => _converters;

        public UserPreferences GetPreferences(string activeFile) => s_preferences;

        public WorkspaceFolder[] GetWorkspaceFolders() => [];

        public ECMALineInfo GetECMALineInfo(RootedFilePath fileName) =>
            _program.GetSourceFile(fileName) is { } file ? SourceMapUtil.CreateECMALineInfo(file.Text(), file.ECMALineMap()) : null;

        public Registry AutoImportRegistry() => null;

        public RootedFilePath[] ReadDirectory(RootedDirectoryPath path, string[] extensions, string[] excludes, string[] includes, int depth) => [];

        public string[] GetDirectories(RootedDirectoryPath path) => [];

        public bool DirectoryExists(RootedDirectoryPath path) => _program.Host().FS().DirectoryExists(path);

        public bool FileExists(RootedFilePath path) => _program.Host().FS().FileExists(path);
    }
}
