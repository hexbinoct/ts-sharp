// What tools/lsporacle does for a type name and JSON text. The unit tests use this file too.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.JsonRpc;
using TsSharp.Lsp.LsProto;
using Message = TsSharp.Lsp.LsProto.Message;
using RequestMessage = TsSharp.Lsp.LsProto.RequestMessage;

namespace TsSharp.LspCodec;

internal static class Codec
{
    /// <summary>Decodes and encodes again: the result, or the message of the error.</summary>
    public static (string result, bool ok) Run(string name, byte[] data)
    {
        try
        {
            (string result, Exception? err) = (Types.All.GetValueOrDefault(name) ?? s_special[name])(data);
            return err is null ? (result, true) : (err.Message, false);
        }
        catch (InvalidOperationException e) // Go: a panic
        {
            return (e.Message, false);
        }
    }

    /// <summary>Go's <c>any</c>, which on its own is no type of the protocol.</summary>
    private readonly struct Any(object? value) : ILspValue<Any>
    {
        public static Any Read(ref LspReader r) => new(r.ReadAny());

        public void Write(LspWriter w) => w.Any(value);
    }

    private static readonly Dictionary<string, Func<byte[], (string, Exception?)>> s_special = new()
    {
        ["any"] = RoundTrip<Any>,
        ["message"] = data =>
        {
            (Message? m, Exception? err) = Message.Unmarshal(data);
            return err is null ? ((int)m!.Kind + " " + Encode(m), null) : ("", err);
        },
        ["resolved"] = data =>
        {
            (ClientCapabilities? caps, Exception? err) = LspJson.Unmarshal<ClientCapabilities>(data);
            return err is null ? (LspJson.MarshalIndent(caps.Resolve(), "\t"), null) : ("", err);
        },
        ["noparams"] = _ => (Encode(Methods.ShutdownInfo.NewRequestMessage(JsonRpcUtil.NewIDInt(1), default)), null),
        ["fileName"] = data => (new DocumentUri(Encoding.UTF8.GetString(data)).Path().AsString(), null),
        ["dynamicUri"] = data =>
        {
            (DocumentUri uri, Exception? err) = LspJson.Unmarshal<DocumentUri>(data);
            if (err is not null)
            {
                return ("", err);
            }
            var path = uri.Path();
            (DocumentUri back, bool ok) = LsProtoUtil.TryDynamicFileNameToDocumentUri(path);
            return ($"{path.AsString()} {back} {(ok ? "true" : "false")}", null);
        },
    };

    private static string Encode(ILspWritable? value) => Encoding.UTF8.GetString(LspJson.Marshal(value));

    internal static (string, Exception?) RoundTrip<T>(byte[] data) where T : ILspValue<T>
    {
        (T value, Exception? err) = LspJson.Unmarshal<T>(data);
        return err is null ? (Encode(value), null) : ("", err);
    }

    internal static (string, Exception?) Params<T>(byte[] data) where T : ILspValue<T>
    {
        var request = new RequestMessage { Method = (Method)"test", Params = data.Length == 0 ? null : new RawJson(data) };
        (T value, Exception? err) = request.UnmarshalParams<T>();
        return err is null ? (Encode(value), null) : ("", err);
    }
}
