// Ported from TypeScript v7.1.2: tsc/internal/lsp/lsproto/lsp.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using TsSharp.Bundled;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.JsonRpc;
using TsSharp.TsPath;

namespace TsSharp.Lsp.LsProto;

/// <summary>The URI of a document, normalized when it comes from the client.</summary>
public readonly struct DocumentUri(string value) : IEquatable<DocumentUri>, IComparable<DocumentUri>, ILspValue<DocumentUri>
{
    private readonly string? _value = value;

    public static implicit operator string(DocumentUri uri) => uri.ToString();
    public static explicit operator DocumentUri(string value) => new(value);
    public static bool operator ==(DocumentUri a, DocumentUri b) => a.Equals(b);
    public static bool operator !=(DocumentUri a, DocumentUri b) => !a.Equals(b);

    /// <summary>Go: <c>uri == ""</c>.</summary>
    public bool IsEmpty() => string.IsNullOrEmpty(_value);

    public bool Equals(DocumentUri other) => ToString() == other.ToString();

    public override bool Equals(object? obj) => obj is DocumentUri other && Equals(other);

    public override int GetHashCode() => ToString().GetHashCode();

    public int CompareTo(DocumentUri other) => StringUtil.CompareCodePoints(ToString(), other.ToString());

    public override string ToString() => _value ?? "";

    public static DocumentUri Read(ref LspReader r) => new(r.ReadUri("lsproto.DocumentUri"));

    public void Write(LspWriter w) => w.String(_value);

    public RootedPath Path()
    {
        string uri = ToString();
        if (BundledUtil.IsBundled(uri))
        {
            return TsPathUtil.RootedPathFromAbsolute(uri);
        }
        if (uri.StartsWith("file://", StringComparison.Ordinal))
        {
            GoUrl parsed = GoUrl.Parse(GoUrl.ToBytes(uri)) ?? throw new InvalidOperationException("invalid file URI: " + uri);
            string filePath = GoUrl.FromBytes(parsed.Path);
            return TsPathUtil.RootedPathFromAbsolute(parsed.Host.Length != 0 ? "//" + GoUrl.FromBytes(parsed.Host) + filePath : FixWindowsURIPath(filePath));
        }

        // Leave all other URIs escaped so we can round-trip them.
        int colon = uri.IndexOf(':');
        if (colon < 0)
        {
            throw new InvalidOperationException("invalid URI: " + uri);
        }
        string scheme = uri[..colon];
        string path = uri[(colon + 1)..];
        string suffix = "";
        int suffixStart = path.AsSpan().IndexOfAny('?', '#');
        if (suffixStart >= 0)
        {
            (path, suffix) = (path[..suffixStart], path[suffixStart..]);
        }

        string encodedAuthority = LsProtoUtil.NoAuthority;
        bool hasPath = true;
        if (path.StartsWith("//", StringComparison.Ordinal))
        {
            string authority = path[2..];
            int slash = authority.IndexOf('/');
            hasPath = slash >= 0;
            (authority, path) = hasPath ? (authority[..slash], authority[(slash + 1)..]) : (authority, "");
            encodedAuthority = authority == LsProtoUtil.NoAuthority
                ? TsPathUtil.ForceEncodeDynamicURIPathSegment(authority, false)
                : TsPathUtil.EncodeDynamicURIPath(authority);
        }
        string encodedPath = hasPath ? TsPathUtil.EncodeDynamicURIPathWithSuffix(path, suffix) : TsPathUtil.EncodeDynamicURINoPath(suffix);
        return TsPathUtil.RootedPathFromNormalized(TsPathUtil.DynamicURIFileNamePrefix + scheme + "/" + encodedAuthority + "/" + encodedPath);
    }

    private static string FixWindowsURIPath(string path) =>
        path.Length >= 3 && path[0] == '/' && TsPathUtil.IsVolumeCharacter(path[1]) && path[2] == ':' ? path[1..] : path;

    public RootedFilePath FileName() => TsPathUtil.RootedFilePathFromPath(Path());

    public PathKey PathKey(CaseSensitivity caseSensitivity) => caseSensitivity.PathKey(Path());
}

/// <summary>A URI that need not be that of a document.</summary>
public readonly struct URI(string value) : IEquatable<URI>, ILspValue<URI>
{
    private readonly string? _value = value;

    public static implicit operator string(URI uri) => uri.ToString();
    public static explicit operator URI(string value) => new(value);
    public static bool operator ==(URI a, URI b) => a.Equals(b);
    public static bool operator !=(URI a, URI b) => !a.Equals(b);

    public bool Equals(URI other) => ToString() == other.ToString();

    public override bool Equals(object? obj) => obj is URI other && Equals(other);

    public override int GetHashCode() => ToString().GetHashCode();

    public override string ToString() => _value ?? "";

    public static URI Read(ref LspReader r) => new(r.ReadUri("lsproto.URI"));

    public void Write(LspWriter w) => w.String(_value);
}

public interface HasTextDocumentURI
{
    DocumentUri TextDocumentURI();
}

public interface HasTextDocumentPosition : HasTextDocumentURI
{
    Position TextDocumentPosition();
}

public interface HasLocations
{
    Location[]? GetLocations();
}

public interface HasLocation
{
    Location GetLocation();
}

// ---- values without a type in the meta-model --------------------------------------------------------------------

/// <summary>JSON kept as text. Go: <c>json.Value</c>.</summary>
public readonly struct RawJson(ReadOnlyMemory<byte> json) : ILspValue<RawJson>
{
    public ReadOnlyMemory<byte> Json { get; } = json;

    public bool IsEmpty => Json.Length == 0;

    public static RawJson Read(ref LspReader r) => new(r.ReadRaw().ToArray());

    public void Write(LspWriter w) => w.Json(Json.Span);

    public override string ToString() => Encoding.UTF8.GetString(Json.Span);
}

/// <summary>The result of a request that has none.</summary>
public readonly struct Null : ILspValue<Null>
{
    public static Null Read(ref LspReader r)
    {
        r.ReadNullValue();
        return default;
    }

    public void Write(LspWriter w) => w.Null();
}

/// <summary>The params of a message that has none.</summary>
public readonly struct NoParams : ILspValue<NoParams>
{
    public static NoParams Read(ref LspReader r)
    {
        EmptyObject.Read(ref r);
        return default;
    }

    public void Write(LspWriter w) => default(EmptyObject).Write(w);
}

/// <summary>An object of which no property matters. Go: <c>struct{}</c>.</summary>
public readonly struct EmptyObject : ILspValue<EmptyObject>
{
    private static ReadOnlySpan<byte> Fields => "\u0001\u0000"u8;

    public static EmptyObject Read(ref LspReader r)
    {
        LspObject o = r.BeginObject(Fields, "struct {}");
        r.NextField(Fields, ref o);
        return default;
    }

    public void Write(LspWriter w)
    {
        w.BeginObject();
        w.EndObject();
    }
}

public readonly partial struct LSPAnyOrNull : ILspValue<LSPAnyOrNull>
{
    public static LSPAnyOrNull Read(ref LspReader r)
    {
        LspReader s = r.ReadBuffered();
        try
        {
            return new(s.ReadAny());
        }
        catch (LspJsonError)
        {
            throw r.InvalidValue("LSPAnyOrNull"); // a number that is too large
        }
    }

    public void Write(LspWriter w) => w.Any(LSPAny);
}

/// <summary>An array as the params or result of a message; elsewhere arrays are plain ones.</summary>
public readonly struct LspArray<T>(T[] items) : ILspValue<LspArray<T>> where T : ILspValue<T>
{
    public T[] Items { get => field ?? []; } = items;

    public static implicit operator LspArray<T>(T[] items) => new(items);
    public static implicit operator T[](LspArray<T> array) => array.Items;

    public static LspArray<T> Read(ref LspReader r) => new(r.ReadArray<T>("[]*lsproto." + typeof(T).Name));

    public void Write(LspWriter w) => w.Any(Items);
}

/// <summary><see cref="LspArray{T}"/> of any values.</summary>
public readonly struct LspAnyArray(object?[] items) : ILspValue<LspAnyArray>
{
    public object?[] Items { get => field ?? []; } = items;

    public static implicit operator LspAnyArray(object?[] items) => new(items);
    public static implicit operator object?[](LspAnyArray array) => array.Items;

    public static LspAnyArray Read(ref LspReader r) => new(r.ReadAnys());

    public void Write(LspWriter w) => w.Array(Items);
}

/// <summary>What the generated unions share.</summary>
internal static class LspUnion
{
    /// <summary>Stands in a union's reference for the number beside it.</summary>
    public static readonly object Number = new();

    private static readonly object s_true = true;
    private static readonly object s_false = false;

    public static object Box(bool value) => value ? s_true : s_false;
}

public partial record struct Position
{
    public Position(uint line, uint character) => (Line, Character) = (line, character);
}

public partial record struct Range
{
    public Range(Position start, Position end) => (Start, End) = (start, end);
}

public partial record struct Location
{
    public Location(DocumentUri uri, Range range) => (Uri, Range) = (uri, range);
}

public sealed partial class Registration : ILspValue<Registration>
{
    // The generic reader does not fit: the type of the options depends on the method, which may come after them.
    private static ReadOnlySpan<byte> Fields => "\u0000\u0002\u0001\u0002id\u0001\u0006method\u0000\u000fregisterOptions"u8;

    public static Registration Read(ref LspReader r)
    {
        if (r.TryNull())
        {
            return null!;
        }
        var v = new Registration();
        r.ReadRegistration(Fields, v);
        return v;
    }

    public void Write(LspWriter w)
    {
        if (RegisterOptions is null)
        {
            throw new InvalidOperationException("RegisterOptions must be set");
        }
        w.BeginObject();
        w.Name("\"id\":"u8);
        w.String(Id);
        w.Name("\"method\":"u8);
        w.String(RegisterOptions.Method);
        w.Name("\"registerOptions\":"u8);
        w.Value(RegisterOptions.Options);
        w.EndObject();
    }
}

// ---- requests and notifications --------------------------------------------------------------------------------------

/// <summary>A request with the types of its params and its result.</summary>
public readonly struct RequestInfo<TParams, TResult>(Method method)
    where TParams : ILspValue<TParams>
    where TResult : ILspValue<TResult>
{
    public Method Method { get; } = method;

    public (TResult result, Exception? err) UnmarshalResult(object? result) =>
        result is RawJson raw ? LspJson.Unmarshal<TResult>(raw.Json.Span) : (default!, GoErrors.New("expected json.Value, got " + (result?.GetType().Name ?? "<nil>")));

    public RequestMessage NewRequestMessage(ID? id, TParams @params) => new() { ID = id, Method = Method, Params = @params };
}

/// <summary>A notification with the type of its params.</summary>
public readonly struct NotificationInfo<TParams>(Method method) where TParams : ILspValue<TParams>
{
    public Method Method { get; } = method;

    public RequestMessage NewNotificationMessage(TParams @params) => new() { Method = Method, Params = @params };
}

/// <summary>An error code as an error that others wrap. Go: the <c>Error</c> method of <c>ErrorCode</c>.</summary>
public sealed class LspErrorCode(ErrorCode code) : Exception(code.String())
{
    public static readonly LspErrorCode InvalidRequest = new(ErrorCode.InvalidRequest);
    public static readonly LspErrorCode MethodNotFound = new(ErrorCode.MethodNotFound);
    public static readonly LspErrorCode InvalidParams = new(ErrorCode.InvalidParams);
    public static readonly LspErrorCode InternalError = new(ErrorCode.InternalError);
    public static readonly LspErrorCode ServerNotInitialized = new(ErrorCode.ServerNotInitialized);
    public static readonly LspErrorCode RequestFailed = new(ErrorCode.RequestFailed);
    public static readonly LspErrorCode ServerCancelled = new(ErrorCode.ServerCancelled);
    public static readonly LspErrorCode ContentModified = new(ErrorCode.ContentModified);
    public static readonly LspErrorCode RequestCancelled = new(ErrorCode.RequestCancelled);

    public ErrorCode Code { get; } = code;

    /// <summary>Go: <c>fmt.Errorf("%w: ...", code)</c>.</summary>
    internal Exception Wrap(string message, Exception? inner = null) => GoErrors.Errorf(Message + ": " + message, this, inner);
}

public readonly partial struct CodeActionKind
{
    public static CodeActionKind SourceFixAllTs => new(SourceFixAll + ".ts");
    public static CodeActionKind SourceOrganizeImportsTs => new(SourceOrganizeImports + ".ts");
    public static CodeActionKind SourceRemoveUnusedImportsTs => new(Source + ".removeUnusedImports.ts");
    public static CodeActionKind SourceSortImportsTs => new(Source + ".sortImports.ts");

    /// <summary>Contains reports whether other is this code action kind or one of its children.</summary>
    public bool Contains(CodeActionKind other) => this == other || this == Empty || other.ToString().StartsWith(ToString() + ".", StringComparison.Ordinal);
}

/// <summary>Go: the package-level functions of lsproto.</summary>
public static partial class LsProtoUtil
{
    internal const string NoAuthority = "ts-nul-authority";

    public static DocumentUri DynamicFileNameToDocumentUri(RootedPath fileName) =>
        DynamicFileNameToDocumentUriInternal(fileName, strict: false) ?? throw new InvalidOperationException("invalid file name: " + fileName.AsString());

    public static (DocumentUri uri, bool ok) TryDynamicFileNameToDocumentUri(RootedPath fileName)
    {
        DocumentUri? uri = DynamicFileNameToDocumentUriInternal(fileName, strict: true);
        return (uri.GetValueOrDefault(), uri is not null);
    }

    private static DocumentUri? DynamicFileNameToDocumentUriInternal(RootedPath fileName, bool strict)
    {
        string path = fileName.AsString();
        bool encoded = TsPathUtil.IsEncodedDynamicFileName(path);
        if (!TryCut(path[Math.Min(path.Length, encoded ? TsPathUtil.DynamicURIFileNamePrefix.Length : 2)..], out string scheme, out string rest)
            || (strict && scheme.Length == 0)
            || !TryCut(rest, out string authority, out string uriPath))
        {
            return null;
        }
        bool hasAuthority = authority != NoAuthority;
        if (encoded)
        {
            (string decoded, bool ok) = strict ? TsPathUtil.TryDecodeDynamicURIPathSegment(authority) : (TsPathUtil.DecodeDynamicURIPathSegment(authority), true);
            if (!ok)
            {
                return null;
            }
            authority = decoded;
            if (hasAuthority && TsPathUtil.DecodeDynamicURINoPath(uriPath) is (string suffix, true))
            {
                return new DocumentUri(scheme + "://" + authority + suffix);
            }
            (decoded, ok) = strict ? TsPathUtil.TryDecodeDynamicURIPath(uriPath) : (TsPathUtil.DecodeDynamicURIPath(uriPath), true);
            if (!ok)
            {
                return null;
            }
            uriPath = decoded;
        }
        return new DocumentUri(hasAuthority ? scheme + "://" + authority + "/" + uriPath : scheme + ":" + uriPath);
    }

    private static bool TryCut(string s, out string before, out string after)
    {
        int slash = s.IndexOf('/');
        (before, after) = slash < 0 ? (s, "") : (s[..slash], s[(slash + 1)..]);
        return slash >= 0;
    }

    private static readonly object s_clientCapabilitiesKey = new();

    public static Context WithClientCapabilities(Context ctx, ResolvedClientCapabilities caps) => Context.WithValue(ctx, s_clientCapabilitiesKey, caps);

    /// <summary>The capabilities of the client that the context's request comes from; all absent if there are none.</summary>
    public static ResolvedClientCapabilities GetClientCapabilities(Context ctx) => ctx.Value(s_clientCapabilitiesKey) is ResolvedClientCapabilities caps ? caps : default;

    /// <summary>
    /// PreferredMarkupKind returns the first (most preferred) markup kind from the given formats, or
    /// MarkupKindPlainText if the slice is empty.
    /// </summary>
    public static MarkupKind PreferredMarkupKind(ReadOnlySpan<MarkupKind> formats) => formats.Length > 0 ? formats[0] : MarkupKind.PlainText;
}

public ref partial struct LspReader
{
    /// <summary>The text of the next value, without its surrounding space.</summary>
    public ReadOnlySpan<byte> ReadRaw()
    {
        int start = _next;
        _end = Skip(start, buffered: true);
        return _data[start.._end];
    }

    /// <summary>Go: <c>Null.UnmarshalJSONFrom</c>.</summary>
    internal void ReadNullValue()
    {
        int start = _next;
        ReadOnlySpan<byte> value = ReadRaw();
        if (!value.SequenceEqual("null"u8))
        {
            throw Failure("lsproto.Null", "expected null, got " + Encoding.UTF8.GetString(value), Where.Previous, start);
        }
    }

    /// <summary>Go: <c>Registration.UnmarshalJSONFrom</c>.</summary>
    internal void ReadRegistration(ReadOnlySpan<byte> fields, Registration v)
    {
        const string GoType = "lsproto.Registration";
        string method = "";
        int options = -1;
        LspObject o = BeginObject(fields, GoType);
        while (true)
        {
            switch (NextField(fields, ref o))
            {
                case 0:
                    v.Id = ReadString();
                    continue;
                case 1:
                    method = ReadString();
                    continue;
                case 2:
                    options = _next;
                    _end = Skip(options, buffered: true);
                    continue;
            }
            break;
        }
        if (options < 0)
        {
            throw FailureAtEnd(GoType, "missing registerOptions for method: " + method);
        }
        var r = new LspReader(_data[.._end], _names, options, _start, _end - 1);
        v.RegisterOptions = RegisterOptions.Read(ref r, method) ?? throw FailureAtEnd(GoType, "unknown registration method: " + method);
    }

    /// <summary>Null where Go unmarshals into a struct that takes none.</summary>
    internal readonly LspJsonError NullValue(string goType) => Semantic("", goType, "expected object start, but encountered null", Where.Container, _start);
}
