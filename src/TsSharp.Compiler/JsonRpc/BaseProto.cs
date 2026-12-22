// Ported from TypeScript v7.1.2: tsc/internal/jsonrpc/baseproto.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;
using System.Text;
using TsSharp.Core;
using TsSharp.Semver;

namespace TsSharp.JsonRpc;

// Base protocol for JSON-RPC with Content-Length headers (as used by LSP).
// https://microsoft.github.io/language-server-protocol/specifications/base/0.9/specification/

public static partial class JsonRpcUtil
{
    public static readonly Exception ErrInvalidHeader = GoErrors.New("jsonrpc: invalid header");
    public static readonly Exception ErrInvalidContentLength = GoErrors.New("jsonrpc: invalid content length");
    public static readonly Exception ErrNoContentLength = GoErrors.New("jsonrpc: no content length");

    /// <summary>Go: <c>jsonrpc.NewReader</c>.</summary>
    public static Reader NewReader(IGoReader r) => new(new BufioReader(r));

    /// <summary>Go: <c>jsonrpc.NewWriter</c>.</summary>
    public static Writer NewWriter(IGoWriter w) => new(new BufioWriter(w));
}

/// <summary>Reader reads JSON-RPC messages with Content-Length framing.</summary>
public sealed class Reader
{
    private readonly BufioReader r;

    internal Reader(BufioReader r)
    {
        this.r = r;
    }

    private static ReadOnlySpan<byte> CRLF => "\r\n"u8;

    private static ReadOnlySpan<byte> ContentLength => "Content-Length"u8;

    /// <summary>Read reads the next message payload.</summary>
    public (byte[]? data, Exception? err) Read()
    {
        long contentLength = 0;

        while (true)
        {
            var (line, err) = r.ReadBytes((byte)'\n');
            if (err is not null)
            {
                if (GoErrors.Is(err, GoIo.EOF))
                {
                    return (null, GoIo.EOF);
                }
                return (null, GoErrors.Errorf("jsonrpc: read header: " + err.Message, err));
            }

            if (line.AsSpan().SequenceEqual(CRLF))
            {
                break;
            }

            int colon = Array.IndexOf(line, (byte)':');
            if (colon < 0)
            {
                return (null, GoErrors.Errorf(JsonRpcUtil.ErrInvalidHeader.Message + ": " + QuoteBytes(line), JsonRpcUtil.ErrInvalidHeader));
            }
            ReadOnlySpan<byte> key = line.AsSpan(0, colon);
            ReadOnlySpan<byte> value = line.AsSpan(colon + 1);

            if (key.SequenceEqual(ContentLength))
            {
                string text = Encoding.UTF8.GetString(TrimSpace(value));
                var (parsed, parseErr) = ParseInt(text);
                if (parseErr is not null)
                {
                    return (null, GoErrors.Errorf(JsonRpcUtil.ErrInvalidContentLength.Message + ": parse error: " + parseErr.Message, JsonRpcUtil.ErrInvalidContentLength, parseErr));
                }
                contentLength = parsed;
                if (contentLength < 0)
                {
                    return (null, GoErrors.Errorf(JsonRpcUtil.ErrInvalidContentLength.Message + ": negative value " + contentLength.ToString(CultureInfo.InvariantCulture), JsonRpcUtil.ErrInvalidContentLength));
                }
            }
        }

        if (contentLength <= 0)
        {
            return (null, JsonRpcUtil.ErrNoContentLength);
        }

        // Go allocates make([]byte, contentLength); a C# array is limited to int.MaxValue elements.
        if (contentLength > Array.MaxLength)
        {
            return (null, GoErrors.Errorf("jsonrpc: read content: " + GoIo.ErrUnexpectedEOF.Message, GoIo.ErrUnexpectedEOF));
        }
        byte[] data = new byte[contentLength];
        var (_, readErr) = GoIo.ReadFull(r, data);
        if (readErr is not null)
        {
            return (null, GoErrors.Errorf("jsonrpc: read content: " + readErr.Message, readErr));
        }

        return (data, null);
    }

    private static ReadOnlySpan<byte> TrimSpace(ReadOnlySpan<byte> s)
    {
        int start = 0;
        int end = s.Length;
        while (start < end && IsAsciiSpace(s[start]))
        {
            start++;
        }
        while (end > start && IsAsciiSpace(s[end - 1]))
        {
            end--;
        }
        return s[start..end];
    }

    private static bool IsAsciiSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\v' or (byte)'\f' or (byte)'\r';

    /// <summary>Go: <c>strconv.ParseInt(s, 10, 64)</c>.</summary>
    private static (long value, Exception? err) ParseInt(string s)
    {
        ReadOnlySpan<char> digits = s;
        if (digits.Length > 0 && (digits[0] == '+' || digits[0] == '-'))
        {
            digits = digits[1..];
        }
        if (digits.Length == 0)
        {
            return (0, new StrconvNumError("ParseInt", s, StrconvNumError.SyntaxError));
        }
        foreach (char c in digits)
        {
            if (c < '0' || c > '9')
            {
                return (0, new StrconvNumError("ParseInt", s, StrconvNumError.SyntaxError));
            }
        }
        if (!long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
        {
            return (s[0] == '-' ? long.MinValue : long.MaxValue, new StrconvNumError("ParseInt", s, StrconvNumError.RangeError));
        }
        return (value, null);
    }

    private static string QuoteBytes(byte[] b) => SemverUtil.GoQuote(Encoding.UTF8.GetString(b));
}

/// <summary>Writer writes JSON-RPC messages with Content-Length framing.</summary>
public sealed class Writer
{
    private readonly BufioWriter w;

    internal Writer(BufioWriter w)
    {
        this.w = w;
    }

    /// <summary>Write writes a message payload with Content-Length header.</summary>
    public Exception? Write(ReadOnlySpan<byte> data)
    {
        var (_, err) = w.Write(Encoding.ASCII.GetBytes("Content-Length: " + data.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n"));
        if (err is not null)
        {
            return err;
        }
        (_, err) = w.Write(data);
        if (err is not null)
        {
            return err;
        }
        return w.Flush();
    }
}
