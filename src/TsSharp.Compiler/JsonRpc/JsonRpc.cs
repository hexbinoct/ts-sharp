// Ported from TypeScript v7.1.2: tsc/internal/jsonrpc/jsonrpc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Package jsonrpc provides generic JSON-RPC 2.0 types and utilities that can be shared between LSP and other
// JSON-RPC based protocols. Go marshals these structs by reflection; here each type implements MarshalerTo /
// UnmarshalerFrom with the same field names, order and omitzero rules.
using System;
using System.Globalization;
using TsSharp.Core;
using TsSharp.Json;

namespace TsSharp.JsonRpc;

/// <summary>JSONRPCVersion represents the JSON-RPC version field, always "2.0".</summary>
public readonly struct JSONRPCVersion
{
    internal const string jsonRPCVersion = "\"2.0\"";

    /// <summary>Go: <c>JSONRPCVersion.MarshalJSON</c>.</summary>
    public static void Marshal(Encoder enc) => enc.WriteRawValue(jsonRPCVersion);

    /// <summary>Go: <c>(*JSONRPCVersion).UnmarshalJSON</c>.</summary>
    public static void Unmarshal(Decoder dec)
    {
        if (dec.ReadValue() != jsonRPCVersion)
        {
            throw new JsonError(JsonRpcUtil.ErrInvalidJSONRPCVersion.Message);
        }
    }
}

/// <summary>ID represents a JSON-RPC message ID, which can be either a string or integer.</summary>
public sealed class ID : MarshalerTo, IEquatable<ID>
{
    private string str = "";
    private int @int;

    internal ID(string str, int @int)
    {
        this.str = str;
        this.@int = @int;
    }

    public override string ToString() => String();

    /// <summary>Go: <c>(*ID).String</c>.</summary>
    public string String()
    {
        if (str != "")
        {
            return str;
        }
        return @int.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Go: <c>(*ID).MarshalJSON</c>.</summary>
    public void MarshalJSONTo(Encoder enc)
    {
        if (str != "")
        {
            enc.WriteToken(Token.String(str));
            return;
        }
        enc.WriteToken(Token.Int(@int));
    }

    /// <summary>Go: <c>(*ID).UnmarshalJSON</c>.</summary>
    public static ID Unmarshal(Decoder dec)
    {
        var id = new ID("", 0);
        string data = dec.ReadValue();
        var inner = JsonUtil.NewDecoder(data);
        if (data.Length > 0 && data[0] == '"')
        {
            id.str = JsonUtil.ReadString(inner, id.str);
        }
        else
        {
            id.@int = JsonUtil.ReadInt32(inner, id.@int);
        }
        return id;
    }

    /// <summary>Go: <c>(*ID).TryInt</c>.</summary>
    public static (int value, bool ok) TryInt(ID? id)
    {
        if (id is null || id.str != "")
        {
            return (0, false);
        }
        return (id.@int, true);
    }

    /// <summary>Go: <c>(*ID).MustInt</c>.</summary>
    public int MustInt()
    {
        if (str != "")
        {
            throw new InvalidOperationException("ID is not an integer");
        }
        return @int;
    }

    // Go compares ID values with == (map keys).
    public bool Equals(ID? other) => other is not null && str == other.str && @int == other.@int;

    public override bool Equals(object? obj) => obj is ID other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(str, @int);
}

/// <summary>IntegerOrString is a helper type for creating IDs.</summary>
public struct IntegerOrString
{
    public int? Integer;
    public string? String;
}

/// <summary>ResponseError represents a JSON-RPC error response.</summary>
public sealed class ResponseError : MarshalerTo
{
    public int Code; // json:"code"
    public string Message = ""; // json:"message"
    public object? Data; // json:"data,omitzero"

    /// <summary>Go: <c>(*ResponseError).String</c>.</summary>
    public static string String(ResponseError? r)
    {
        if (r is null)
        {
            return "";
        }
        var (data, err) = JsonUtil.Marshal(r.Data);
        if (err is null && r.Data is not null)
        {
            return "[" + r.Code.ToString(CultureInfo.InvariantCulture) + "]: " + r.Message + "\n" + data;
        }
        return "[" + r.Code.ToString(CultureInfo.InvariantCulture) + "]: " + r.Message;
    }

    /// <summary>Go: <c>(*ResponseError).Error</c>.</summary>
    public string Error() => String(this);

    public override string ToString() => Error();

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("code"));
        enc.WriteToken(Token.Int(Code));
        enc.WriteToken(Token.String("message"));
        enc.WriteToken(Token.String(Message));
        if (Data is not null)
        {
            enc.WriteToken(Token.String("data"));
            JsonUtil.MarshalValue(enc, Data);
        }
        enc.WriteToken(Token.EndObject);
    }

    /// <summary>Go: unmarshal into <c>*ResponseError</c> (null yields nil).</summary>
    public static ResponseError? Unmarshal(Decoder dec)
    {
        if (dec.PeekKind() == JsonKind.Null)
        {
            dec.ReadToken();
            return null;
        }
        var r = new ResponseError();
        JsonUtil.ReadObject(dec, "jsonrpc.ResponseError", name =>
        {
            switch (name)
            {
                case "code":
                    r.Code = JsonUtil.ReadInt32(dec, r.Code);
                    break;
                case "message":
                    r.Message = JsonUtil.ReadString(dec, r.Message);
                    break;
                case "data":
                    Exception? err = JsonUtil.UnmarshalDecode(dec, out object? data);
                    if (err is not null)
                    {
                        throw err;
                    }
                    r.Data = data;
                    break;
                default:
                    dec.SkipValue();
                    break;
            }
        });
        return r;
    }
}

/// <summary>Standard JSON-RPC error codes, and the package-level functions of jsonrpc.go.</summary>
public static partial class JsonRpcUtil
{
    public static readonly Exception ErrInvalidJSONRPCVersion = GoErrors.New("invalid JSON-RPC version");

    public const int CodeParseError = -32700;
    public const int CodeInvalidRequest = -32600;
    public const int CodeMethodNotFound = -32601;
    public const int CodeInvalidParams = -32602;
    public const int CodeInternalError = -32603;

    /// <summary>Go: <c>jsonrpc.NewID</c> — creates an ID from an IntegerOrString value.</summary>
    public static ID NewID(IntegerOrString rawValue)
    {
        if (rawValue.String is not null)
        {
            return new ID(rawValue.String, 0);
        }
        return new ID("", rawValue.Integer!.Value);
    }

    /// <summary>Go: <c>jsonrpc.NewIDString</c>.</summary>
    public static ID NewIDString(string str) => new(str, 0);

    /// <summary>Go: <c>jsonrpc.NewIDInt</c>.</summary>
    public static ID NewIDInt(int i) => new("", i);
}

/// <summary>MessageKind indicates what type of message this is.</summary>
public enum MessageKind
{
    Notification = 0,
    Request = 1,
    Response = 2,
}

/// <summary>
/// Message represents a raw JSON-RPC message that can be a request, notification, or response. Unlike
/// lsproto.Message, this keeps params/result as raw JSON for generic handling.
/// </summary>
public sealed class Message : MarshalerTo, UnmarshalerFrom
{
    public JSONRPCVersion JSONRPC; // json:"jsonrpc"
    public ID? ID; // json:"id,omitzero"
    public string Method = ""; // json:"method,omitzero"
    public JsonValue Params; // json:"params,omitzero"
    public JsonValue Result; // json:"result,omitzero"
    public ResponseError? Error; // json:"error,omitzero"

    /// <summary>Kind returns the kind of message this is.</summary>
    public MessageKind Kind()
    {
        if (ID is not null && Method == "")
        {
            return MessageKind.Response;
        }
        if (ID is null)
        {
            return MessageKind.Notification;
        }
        return MessageKind.Request;
    }

    /// <summary>IsRequest returns true if this message is a request (has ID and method).</summary>
    public bool IsRequest() => ID is not null && Method != "";

    /// <summary>IsNotification returns true if this message is a notification (has method but no ID).</summary>
    public bool IsNotification() => ID is null && Method != "";

    /// <summary>IsResponse returns true if this message is a response (has ID but no method).</summary>
    public bool IsResponse() => ID is not null && Method == "";

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("jsonrpc"));
        JSONRPCVersion.Marshal(enc);
        if (ID is not null)
        {
            enc.WriteToken(Token.String("id"));
            ID.MarshalJSONTo(enc);
        }
        if (Method != "")
        {
            enc.WriteToken(Token.String("method"));
            enc.WriteToken(Token.String(Method));
        }
        if (Params.Len() != 0)
        {
            enc.WriteToken(Token.String("params"));
            Params.MarshalJSONTo(enc);
        }
        if (Result.Len() != 0)
        {
            enc.WriteToken(Token.String("result"));
            Result.MarshalJSONTo(enc);
        }
        if (Error is not null)
        {
            enc.WriteToken(Token.String("error"));
            Error.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndObject);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        JsonUtil.ReadObject(dec, "jsonrpc.Message", name =>
        {
            switch (name)
            {
                case "jsonrpc":
                    if (dec.PeekKind() == JsonKind.Null)
                    {
                        dec.ReadToken();
                        break;
                    }
                    JSONRPCVersion.Unmarshal(dec);
                    break;
                case "id":
                    if (dec.PeekKind() == JsonKind.Null)
                    {
                        dec.ReadToken();
                        ID = null;
                        break;
                    }
                    ID = ID.Unmarshal(dec);
                    break;
                case "method":
                    Method = JsonUtil.ReadString(dec, Method);
                    break;
                case "params":
                    Params = JsonValue.Read(dec);
                    break;
                case "result":
                    Result = JsonValue.Read(dec);
                    break;
                case "error":
                    Error = ResponseError.Unmarshal(dec);
                    break;
                default:
                    dec.SkipValue();
                    break;
            }
        });
    }
}

/// <summary>RequestMessage is a convenience type for creating request/notification messages.</summary>
public struct RequestMessage : MarshalerTo
{
    public JSONRPCVersion JSONRPC; // json:"jsonrpc"
    public ID? ID; // json:"id,omitzero"
    public string Method; // json:"method"
    public object? Params; // json:"params,omitzero"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("jsonrpc"));
        JSONRPCVersion.Marshal(enc);
        if (ID is not null)
        {
            enc.WriteToken(Token.String("id"));
            ID.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.String("method"));
        enc.WriteToken(Token.String(Method ?? ""));
        if (Params is not null)
        {
            enc.WriteToken(Token.String("params"));
            JsonUtil.MarshalValue(enc, Params);
        }
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>ResponseMessage is a convenience type for creating response messages.</summary>
public struct ResponseMessage : MarshalerTo
{
    public JSONRPCVersion JSONRPC; // json:"jsonrpc"
    public ID? ID; // json:"id,omitzero"
    public object? Result; // json:"result,omitzero"
    public ResponseError? Error; // json:"error,omitzero"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("jsonrpc"));
        JSONRPCVersion.Marshal(enc);
        if (ID is not null)
        {
            enc.WriteToken(Token.String("id"));
            ID.MarshalJSONTo(enc);
        }
        if (Result is not null)
        {
            enc.WriteToken(Token.String("result"));
            JsonUtil.MarshalValue(enc, Result);
        }
        if (Error is not null)
        {
            enc.WriteToken(Token.String("error"));
            Error.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndObject);
    }
}
