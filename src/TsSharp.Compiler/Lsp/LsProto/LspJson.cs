// Entry points of the LSP codec. Go: tsc/internal/json used with the lsproto types.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;

namespace TsSharp.Lsp.LsProto;

/// <summary>A type that reads itself.</summary>
public interface ILspReadable<TSelf> where TSelf : ILspReadable<TSelf>
{
    static abstract TSelf Read(ref LspReader r);
}

/// <summary>A type that also reads itself: the constraint of everything generic over the protocol's types.</summary>
public interface ILspValue<TSelf> : ILspWritable, ILspReadable<TSelf> where TSelf : ILspValue<TSelf>;

/// <summary>Converts the protocol's types to and from UTF-8 JSON.</summary>
public static class LspJson
{
    /// <summary>Go: <c>json.Marshal</c>.</summary>
    public static byte[] Marshal(ILspWritable? value)
    {
        var w = new LspWriter();
        w.Value(value);
        return w.Written.ToArray();
    }

    /// <summary>Go: <c>json.MarshalIndent</c> with an empty prefix.</summary>
    public static string MarshalIndent(ILspWritable? value, string indent)
    {
        var text = new StringBuilder();
        int depth = 0;
        bool inString = false;
        string json = Encoding.UTF8.GetString(Marshal(value));
        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            if (inString)
            {
                text.Append(c);
                if (c == '\\')
                {
                    text.Append(json[++i]);
                }
                inString = c != '"';
                continue;
            }
            bool isEmpty = c is '{' or '[' && json[i + 1] is '}' or ']';
            switch (c)
            {
                case '}' or ']':
                    NewLine(--depth);
                    text.Append(c);
                    break;
                case '{' or '[' when isEmpty:
                    text.Append(c).Append(json[++i]);
                    break;
                case '{' or '[':
                    text.Append(c);
                    NewLine(++depth);
                    break;
                case ',':
                    text.Append(c);
                    NewLine(depth);
                    break;
                case ':':
                    text.Append(": ");
                    break;
                default:
                    inString = c == '"';
                    text.Append(c);
                    break;
            }
        }
        return text.ToString();

        void NewLine(int count)
        {
            text.Append('\n');
            for (int i = 0; i < count; i++)
            {
                text.Append(indent);
            }
        }
    }

    /// <summary>Go: <c>json.Unmarshal</c>. For a class, a JSON null gives null, as for a Go pointer.</summary>
    public static (T value, Exception? err) Unmarshal<T>(ReadOnlySpan<byte> json) where T : ILspReadable<T>
    {
        try
        {
            var r = new LspReader(json);
            T value = T.Read(ref r);
            r.ReadEnd();
            return (value, null);
        }
        catch (LspJsonError err)
        {
            return (default!, err);
        }
    }
}
