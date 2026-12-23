// Ported from TypeScript v7.1.2: tsc/internal/api/proto.go. The messages are in Generated/Proto.Generated.cs; here is
// what they do and those that Go encodes by hand.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Json;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using Kind = TsSharp.Ast.Kind;

namespace TsSharp.Api;

/// <summary>DocumentIdentifier identifies a document by either a file name (plain string) or a URI object: <c>string | { uri: string }</c>.</summary>
public readonly record struct DocumentIdentifier(string FileName, DocumentUri URI = default) : ILspReadable<DocumentIdentifier>
{
    private const string GoType = "api.DocumentIdentifier";

    /// <summary>URIs are normalized and validated as those of the language server.</summary>
    public static DocumentIdentifier Read(ref LspReader r)
    {
        r.Mark();
        switch (r.PeekKind())
        {
            case JsonKind.String:
                string fileName = r.ReadString();
                return fileName != "" ? new DocumentIdentifier(fileName) : throw r.Failure(GoType, "DocumentIdentifier: file name must not be empty");
            case JsonKind.BeginObject:
                string? uri = null;
                LspObject o = r.BeginMap(GoType);
                while (r.NextKey(ref o, out string? key))
                {
                    if (key != "uri")
                    {
                        r.SkipValue();
                        continue;
                    }
                    r.Mark();
                    uri = r.PeekKind() == JsonKind.String ? r.ReadString() : "";
                    if (uri == "")
                    {
                        throw r.Failure(GoType, "DocumentIdentifier: uri must be a non-empty string");
                    }
                    if (!UriCodec.TryNormalize(ref uri, out string? error))
                    {
                        throw r.Failure("lsproto.DocumentUri", error);
                    }
                }
                return uri is not null ? new DocumentIdentifier("", new DocumentUri(uri)) : throw r.Failure(GoType, "DocumentIdentifier: object must contain uri");
            default:
                throw r.Failure(GoType, "DocumentIdentifier: expected string or object, got " + LspReader.KindText(r.PeekKind()));
        }
    }

    private bool HasURI => URI != default;

    public RootedFilePath ToFileName(RootedDirectoryPath cwd) => HasURI ? URI.FileName() : TsPathUtil.ToRootedFilePath(FileName, cwd);

    /// <summary>
    /// The document URI for this identifier. An explicitly provided URI is returned as-is; a file name is first normalized
    /// to an absolute path against <paramref name="cwd"/>.
    /// </summary>
    public DocumentUri ToURI(RootedDirectoryPath cwd) => HasURI ? URI : LsConvUtil.FileNameToDocumentURI(ToFileName(cwd));

    public override string ToString() => HasURI ? URI.ToString() : FileName ?? "";
}

/// <summary>Projects whose programs should be updated if dirty: <c>true</c> for all, or their IDs.</summary>
public sealed class EnsurePrograms : ILspReadable<EnsurePrograms>
{
    public bool All { get; init; }
    public ID[] Projects { get; init; } = [];

    public static EnsurePrograms Read(ref LspReader r)
    {
        r.Mark();
        return r.PeekKind() switch
        {
            JsonKind.True => new EnsurePrograms { All = r.ReadBool() },
            JsonKind.BeginArray => new EnsurePrograms { Projects = r.ReadItems("[]project.ID", static (ref LspReader r) => new ID(r.ReadString("project.ID"))) },
            _ => throw Invalid(ref r),
        };

        static LspJsonError Invalid(ref LspReader r)
        {
            r.SkipValue();
            return r.Failure("api.EnsurePrograms", "ensurePrograms must be true or an array of project IDs");
        }
    }
}

/// <summary>
/// The handle of a node in a response, <c>index.kind.#fileID.path</c>, or none. A request has it as text: see
/// <c>Session.ResolveNodeHandle</c>.
/// </summary>
public readonly struct NodeHandle(uint index, Kind kind, SourceFile? file, ulong sourceFileID) : ILspWritable
{
    private readonly SourceFile? file = file;

    public bool IsEmpty => file is null;

    public override string ToString() => file is null
        ? ""
        : string.Create(CultureInfo.InvariantCulture, $"{index}.{(int)kind}.#{sourceFileID}.{file.PathKey().AsString()}");

    public void Write(LspWriter w)
    {
        if (file is null)
        {
            w.String("");
            return;
        }
        w.NodeHandle(index, (uint)kind, sourceFileID, file.PathKey().AsString());
    }
}

/// <summary>
/// A syntax tree as the result of a request, or null: its bytes if the protocol can carry them, otherwise an object with
/// the bytes in base64 (Go: <c>RawBinary</c>, <c>SourceFileResponse</c>). Writing it as an object disposes it; whoever carries the bytes has to do it.
/// </summary>
public sealed class SourceFileResponse(EncodedTree? tree) : ILspWritable, IDisposable
{
    /// <summary>No tree, which is nothing at all for a protocol that carries bytes.</summary>
    public static readonly SourceFileResponse None = new(null);

    public EncodedTree? Tree => tree;

    public void Write(LspWriter w)
    {
        if (tree is null)
        {
            w.Null();
            return;
        }
        w.BeginObject();
        w.Name("\"data\":"u8);
        w.Base64(tree);
        w.EndObject();
        tree.Dispose();
    }

    public void Dispose() => tree?.Dispose();
}

/// <summary>Some of the answers to the requests of a batch, and the token to ask for the others with.</summary>
/// <param name="responses">Each a <see cref="BatchResponse"/> in JSON, with commas between them.</param>
public sealed class BatchRequestsResponse(ReadOnlyMemory<byte> responses, string continuationToken = "") : ILspWritable
{
    public ReadOnlyMemory<byte> Responses => responses;

    public string ContinuationToken => continuationToken;

    public void Write(LspWriter w)
    {
        w.BeginObject();
        w.Name("\"responses\":"u8);
        w.BeginArray();
        w.Raw(responses.Span);
        w.EndArray();
        if (continuationToken != "")
        {
            w.Name("\"continuationToken\":"u8);
            w.String(continuationToken);
        }
        w.EndObject();
    }
}
