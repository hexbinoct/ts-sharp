// Ported from TypeScript v7.1.2: tsc/internal/api/session.go (emit, and the printing of nodes of the client)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Formatting;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Printing;
using TsSharp.Projects;
using TsSharp.TsPath;

namespace TsSharp.Api;

public sealed partial class Session
{
    private static EmitOptions ToEmitOptions(EmitParams @params) => new()
    {
        EmitOnly = @params.EmitOnly is not { } emitOnly ? EmitOnly.All
            : emitOnly <= (uint)EmitOnly.Dts ? (EmitOnly)emitOnly
            : throw RequestException.Client($"invalid emitOnly value: {emitOnly}"),
    };

    private static EmitResult EmitProgram(Context ctx, Program program, EmitOptions options) =>
        program.Emit(ctx, options) ?? throw (ctx.Err() is null ? new RequestException(GoErrors.New("compiler emit returned nil result")) : ContextError(ctx));

    private EmitResponse Emit(Context ctx, EmitParams @params)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot);
        Program program = data.GetProgram(@params.Project);
        EmitOptions options = ToEmitOptions(@params);
        // The client gets the text of what would go to a file system that it gave.
        Dictionary<RootedFilePath, string>? texts = data.FileSystem is not null && RequestFS.IsFull(data.FileSystem) ? [] : null;
        options.WriteFile = (fileName, text, _) =>
        {
            if (texts is null)
            {
                return snapshotHost.hostFS.WriteFile(fileName, text)!;
            }
            lock (texts)
            {
                texts[fileName] = text;
            }
            return null!;
        };
        EmitResult result = EmitProgram(ctx, program, options);
        RootedFilePath[] emitted = result.EmittedFiles?.ToArray() ?? [];
        return new EmitResponse
        {
            EmitSkipped = result.EmitSkipped,
            Diagnostics = Responses.Diagnostics(result.Diagnostics),
            EmittedFiles = emitted,
            EmittedFilesContents = texts is null ? [] : Array.ConvertAll(emitted, fileName => texts.GetValueOrDefault(fileName, "")),
        };
    }

    private EmitOutputResponse EmitToString(Context ctx, EmitParams @params) => EmitToOutput(ctx, GetProgram(@params), ToEmitOptions(@params));

    private EmitOutputResponse EmitSelectedFiles(Context ctx, SelectedFilesEmitParams @params, EmitOnly emitOnly)
    {
        Program program = GetProgram(@params);
        DocumentIdentifier[] files = @params.Files ?? throw RequestException.Client("files is required");
        return EmitToOutput(ctx, program, new EmitOptions
        {
            TargetSourceFiles = Array.ConvertAll(files, file => RequireSourceFile(program, file)),
            EmitOnly = emitOnly,
            ForceEmit = true,
        });
    }

    private static EmitOutputResponse EmitToOutput(Context ctx, Program program, EmitOptions options)
    {
        var files = new List<EmitOutputFile>();
        options.WriteFile = (fileName, text, data) =>
        {
            lock (files)
            {
                files.Add(new EmitOutputFile { FileName = fileName, Text = text, SourceFileName = data.SourceFile?.FileName() });
            }
            return null!;
        };
        EmitResult result = EmitProgram(ctx, program, options);
        files.Sort(static (a, b) => a.FileName.Compare(b.FileName));
        return new EmitOutputResponse { EmitSkipped = result.EmitSkipped, Diagnostics = Responses.Diagnostics(result.Diagnostics), OutputFiles = [.. files] };
    }

    private string PrintNode(PrintNodeParams @params)
    {
        var leases = new SourceFileLease?[@params.OriginalFiles.Length];
        try
        {
            EmitContext emitContext = PrinterUtil.NewEmitContext();
            Node node = DecodePrintNode(@params, ResolvePrintOriginals(@params, leases), emitContext);
            Printer printer = PrinterUtil.NewPrinter(
                new PrinterOptions
                {
                    PreserveSourceNewlines = @params.PreserveSourceNewlines,
                    NeverAsciiEscape = @params.NeverAsciiEscape,
                    TerminateUnterminatedLiterals = @params.TerminateUnterminatedLiterals,
                },
                new PrintHandlers(),
                emitContext);
            return printer.Emit(node, node as SourceFile);
        }
        finally
        {
            foreach (SourceFileLease? lease in leases)
            {
                lease?.Dispose();
            }
        }
    }

    /// <summary>
    /// The parsed nodes that the nodes to print were made from, by the index of the latter. Those of files that are not in
    /// the cache any more are left out.
    /// </summary>
    private Dictionary<int, Node> ResolvePrintOriginals(PrintNodeParams @params, SourceFileLease?[] leases)
    {
        var originals = new Dictionary<int, Node>();
        var isAcquired = new bool[leases.Length];
        foreach ((int index, PrintOriginalNode? given) in @params.OriginalNodes ?? [])
        {
            if (given is not { } original)
            {
                continue;
            }
            if (original.File >= (uint)leases.Length)
            {
                throw RequestException.Client($"original node {index} references file {original.File} outside of originalFiles");
            }
            if (!isAcquired[original.File])
            {
                isAcquired[original.File] = true;
                try
                {
                    leases[original.File] = AcquireCachedSourceFile(@params.OriginalFiles[original.File]);
                }
                catch (RequestException)
                {
                }
            }
            if (leases[original.File] is { } lease)
            {
                ReadOnlySpan<Node> nodes = EncoderUtil.GetNodeIndexTable(lease.SourceFile).Nodes;
                if (original.Index != 0 && original.Index < (uint)nodes.Length && nodes[(int)original.Index] is { } parsed)
                {
                    originals[index] = parsed;
                }
            }
        }
        return originals;
    }

    private static byte[] DecodeBase64(string data)
    {
        try
        {
            return Convert.FromBase64String(data);
        }
        catch (FormatException e)
        {
            throw RequestException.Client("invalid base64 data", e); // DIVERGENCE: Go says where
        }
    }

    private static Node DecodePrintNode(PrintNodeParams @params, Dictionary<int, Node> originals, EmitContext emitContext)
    {
        byte[] data = DecodeBase64(@params.Data);
        Dictionary<int, PrintEmitNode?> emitNodes = @params.EmitNodes ?? [];
        foreach ((int index, PrintEmitNode? emitNode) in emitNodes)
        {
            foreach (PrintSynthesizedComment comment in (PrintSynthesizedComment[])[.. emitNode?.LeadingComments ?? [], .. emitNode?.TrailingComments ?? []])
            {
                if (comment.Kind is not ((int)Kind.SingleLineCommentTrivia or (int)Kind.MultiLineCommentTrivia))
                {
                    throw RequestException.Client($"invalid synthetic comment kind {comment.Kind} for node {index}");
                }
            }
        }
        int used = 0;
        (Node? node, Exception? err) = DecoderUtil.DecodeNodes(data, (node, index) =>
        {
            // A file has itself for its original, so that what the client set on it is not hidden behind the cached one.
            if (originals.TryGetValue(index, out Node? original) && original.Kind == node.Kind && node is not SourceFile)
            {
                emitContext.SetOriginal(node, original);
            }
            if (!emitNodes.TryGetValue(index, out PrintEmitNode? emitNode) || emitNode is null)
            {
                return;
            }
            used++;
            emitContext.SetEmitFlags(node, (EmitFlags)emitNode.EmitFlags);
            if (emitNode.LeadingComments.Length != 0)
            {
                emitContext.SetSyntheticLeadingComments(node, Comments(emitNode.LeadingComments));
            }
            if (emitNode.TrailingComments.Length != 0)
            {
                emitContext.SetSyntheticTrailingComments(node, Comments(emitNode.TrailingComments));
            }
        });
        if (err is not null)
        {
            throw RequestException.Client("failed to decode AST", err);
        }
        return used == emitNodes.Count ? node! : throw RequestException.Client("emitNodes had indices outside of the actual parsed nodes");

        static List<SynthesizedComment> Comments(PrintSynthesizedComment[] comments)
        {
            var result = new List<SynthesizedComment>(comments.Length);
            foreach (PrintSynthesizedComment comment in comments)
            {
                result.Add(new SynthesizedComment
                {
                    Kind = (Kind)comment.Kind,
                    Loc = new TextRange(-1, -1),
                    HasLeadingNewLine = comment.HasLeadingNewLine,
                    HasTrailingNewLine = comment.HasTrailingNewLine,
                    Text = comment.Text,
                });
            }
            return result;
        }
    }

    /// <summary>The text of a node of the client, indented as it has to be at a position of a file.</summary>
    private string FormatNodeForInsertion(Context ctx, FormatNodeForInsertionParams @params)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot);
        SourceFile target = RequireSourceFile(data.GetProgram(@params.Project), @params.File);
        (Node? node, Exception? err) = DecoderUtil.DecodeNodes(DecodeBase64(@params.Data), null);
        if (err is not null)
        {
            throw RequestException.Client("failed to decode AST", err);
        }

        int position = (int)@params.Position;
        FormatCodeSettings options = data.Snapshot.UserPreferences().FormatCodeSettings;
        string newLine = options.NewLineCharacter;
        var factory = new NodeFactory();
        (string text, Node positioned) = PrinterUtil.PrintAndPositionNode(factory, node!, null!, newLine, options.IndentSize, null!);
        SourceFile file = PrinterUtil.CreateSyntheticSourceFile(factory, text, target.ParseOptions());

        bool isAtLineStart = FormatUtil.GetLineStartPositionForPosition(position, target) == position;
        int indentation = FormatUtil.GetIndentation(position, target, options, isAtLineStart);
        int delta = options.IndentSize != 0 && FormatUtil.ShouldIndentChildNode(options, node!, null!, null!) ? options.IndentSize : 0;
        List<TextChange> changes = FormatUtil.FormatNodeGivenIndentation(FormatUtil.WithFormatCodeSettings(ctx, options, newLine), positioned, file, target.LanguageVariant, indentation, delta);
        return CoreUtil.ApplyBulkEdits(text, CollectionsMarshal.AsSpan(changes));
    }
}
