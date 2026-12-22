// Ported from TypeScript v7.1.2: tsc/internal/json/json.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// tsgo's json package is a thin wrapper over Go's encoding/json/v2 that always enables AllowInvalidUTF8 when
// marshaling. Go's reflection-based marshaling has no AOT-friendly C# equivalent, so the value model is explicit:
//   - Go `any` values are boxed C# values: null, bool, double (float64), int/long and other integers, string,
//     object?[] / string[] / any other Array (slices), OrderedMap<string, V> (for the V listed below),
//     Dictionary<string, object?> (Go map[string]any), Unit (Go struct{}{}) and Tristate.
//   - Types with their own encoding implement MarshalerTo / UnmarshalerFrom (Go: json.MarshalerTo / UnmarshalerFrom).
//   - Typed paths (RootedFilePath, …) encode as their string (Go: string kinds, SourceMapLocation via MarshalText).
//   - Enums encode as their integer value (Go: int32 kinds), except Tristate (Go: Tristate.MarshalJSON).
// Unmarshaling into Go `any` yields Dictionary<string, object?> for objects, object?[] for arrays, double for
// numbers, as Go's v2 decoder does (map[string]any, []any, float64).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Json;

/// <summary>Go: <c>json.MarshalerTo</c>.</summary>
public interface MarshalerTo
{
    void MarshalJSONTo(Encoder enc);
}

/// <summary>Go: <c>json.UnmarshalerFrom</c>.</summary>
public interface UnmarshalerFrom
{
    void UnmarshalJSONFrom(Decoder dec);
}

/// <summary>Go: <c>json.Options</c> (the subset tsgo uses).</summary>
public readonly struct JsonOption
{
    internal readonly int Kind;
    internal readonly string? Text;
    internal readonly bool Flag;

    internal const int KindIndent = 1;
    internal const int KindIndentPrefix = 2;
    internal const int KindDeterministic = 3;
    internal const int KindAllowDuplicateNames = 4;

    internal JsonOption(int kind, string? text, bool flag)
    {
        Kind = kind;
        Text = text;
        Flag = flag;
    }
}

/// <summary>Resolved option set.</summary>
internal struct JsonOptions
{
    public string? Indent;
    public string? IndentPrefix;
    public bool Deterministic;
    public bool AllowDuplicateNames;

    public static JsonOptions From(ReadOnlySpan<JsonOption> opts)
    {
        JsonOptions result = default;
        foreach (JsonOption o in opts)
        {
            switch (o.Kind)
            {
                case JsonOption.KindIndent: result.Indent = o.Text; break;
                case JsonOption.KindIndentPrefix: result.IndentPrefix = o.Text; break;
                case JsonOption.KindDeterministic: result.Deterministic = o.Flag; break;
                case JsonOption.KindAllowDuplicateNames: result.AllowDuplicateNames = o.Flag; break;
            }
        }
        return result;
    }
}

public static partial class JsonUtil
{
    // ---- json.go ----------------------------------------------------------------------------------------------

    /// <summary>Go: <c>json.Marshal</c>. Returns the JSON text (Go returns bytes) or an error.</summary>
    public static (string output, Exception? err) Marshal(object? input, params ReadOnlySpan<JsonOption> opts)
    {
        var sb = new StringBuilder();
        Exception? err = MarshalInto(sb, input, opts);
        return (sb.ToString(), err);
    }

    /// <summary>Go: <c>json.MarshalEncode</c>.</summary>
    public static Exception? MarshalEncode(Encoder output, object? input, params ReadOnlySpan<JsonOption> opts)
    {
        try
        {
            MarshalValue(output, input, JsonOptions.From(opts));
            return null;
        }
        catch (JsonError e)
        {
            return e;
        }
    }

    /// <summary>Go: <c>json.MarshalWrite</c> (Go io.Writer → TextWriter). Like Marshal, no trailing newline.</summary>
    public static Exception? MarshalWrite(TextWriter output, object? input, params ReadOnlySpan<JsonOption> opts)
    {
        var sb = new StringBuilder();
        Exception? err = MarshalInto(sb, input, opts);
        output.Write(sb);
        return err;
    }

    /// <summary>Go: <c>json.MarshalWrite</c> into a StringBuilder (the common strings.Builder case).</summary>
    public static Exception? MarshalWrite(StringBuilder output, object? input, params ReadOnlySpan<JsonOption> opts) =>
        MarshalInto(output, input, opts);

    /// <summary>Go: <c>json.MarshalIndent</c>.</summary>
    public static (string output, Exception? err) MarshalIndent(object? input, string prefix, string indent)
    {
        if (prefix.Length == 0 && indent.Length == 0)
        {
            // WithIndentPrefix and WithIndent imply multiline output, so skip them.
            return Marshal(input);
        }
        return Marshal(input, WithIndentPrefix(prefix), WithIndent(indent));
    }

    /// <summary>Go: <c>json.MarshalIndentWrite</c>.</summary>
    public static Exception? MarshalIndentWrite(TextWriter output, object? input, string prefix, string indent)
    {
        if (prefix.Length == 0 && indent.Length == 0)
        {
            return MarshalWrite(output, input);
        }
        return MarshalWrite(output, input, WithIndentPrefix(prefix), WithIndent(indent));
    }

    /// <summary>Go: <c>json.MarshalIndentWrite</c> into a StringBuilder.</summary>
    public static Exception? MarshalIndentWrite(StringBuilder output, object? input, string prefix, string indent)
    {
        if (prefix.Length == 0 && indent.Length == 0)
        {
            return MarshalWrite(output, input);
        }
        return MarshalWrite(output, input, WithIndentPrefix(prefix), WithIndent(indent));
    }

    /// <summary>Go: <c>json.Unmarshal</c> into a Go <c>any</c>.</summary>
    public static Exception? Unmarshal(string input, out object? output, params ReadOnlySpan<JsonOption> opts)
    {
        output = null;
        var dec = new Decoder(input, JsonOptions.From(opts));
        try
        {
            output = DecodeAny(dec);
            dec.CheckEOF();
            return null;
        }
        catch (JsonError e)
        {
            return e;
        }
    }

    /// <summary>Go: <c>json.Unmarshal</c> into a type implementing <see cref="UnmarshalerFrom"/>.</summary>
    public static Exception? Unmarshal(string input, UnmarshalerFrom output, params ReadOnlySpan<JsonOption> opts)
    {
        var dec = new Decoder(input, JsonOptions.From(opts));
        try
        {
            output.UnmarshalJSONFrom(dec);
            dec.CheckEOF();
            return null;
        }
        catch (JsonError e)
        {
            return e;
        }
    }

    /// <summary>Go: <c>json.UnmarshalDecode(dec, &amp;v)</c> with <c>v any</c>.</summary>
    public static Exception? UnmarshalDecode(Decoder input, out object? output)
    {
        output = null;
        try
        {
            output = DecodeAny(input);
            return null;
        }
        catch (JsonError e)
        {
            return e;
        }
    }

    /// <summary>Go: <c>json.UnmarshalDecode(dec, &amp;s)</c> with <c>s string</c>.</summary>
    public static Exception? UnmarshalDecode(Decoder input, out string output)
    {
        output = "";
        try
        {
            Token t = input.ReadToken();
            switch (t.Kind())
            {
                case JsonKind.String:
                    output = t.String();
                    return null;
                case JsonKind.Null:
                    return null; // Go: null leaves the string unchanged
                default:
                    return new JsonError("json: cannot unmarshal JSON " + KindName(t.Kind()) + " into Go string");
            }
        }
        catch (JsonError e)
        {
            return e;
        }
    }

    /// <summary>Go: <c>json.UnmarshalDecode</c> into an <see cref="UnmarshalerFrom"/>.</summary>
    public static Exception? UnmarshalDecode(Decoder input, UnmarshalerFrom output)
    {
        try
        {
            output.UnmarshalJSONFrom(input);
            return null;
        }
        catch (JsonError e)
        {
            return e;
        }
    }

    /// <summary>
    /// Go: <c>json.UnmarshalDecode(dec, m)</c> with <c>m *collections.OrderedMap[string, any]</c>, i.e. a port of
    /// <c>collections.OrderedMap.UnmarshalJSONFrom</c> (collections/ordered_map.go), which C#'s OrderedMap cannot
    /// implement itself without depending on this package.
    /// </summary>
    public static Exception? UnmarshalDecode(Decoder input, OrderedMap<string, object?> output)
    {
        try
        {
            Token token = input.ReadToken();
            if (token.Kind() == JsonKind.Null)
            {
                // By convention, to approximate the behavior of Unmarshal itself,
                // Unmarshalers implement UnmarshalJSON([]byte("null")) as a no-op.
                return null;
            }
            if (token.Kind() != JsonKind.BeginObject)
            {
                return new JsonError("cannot unmarshal non-object JSON value into Map");
            }
            while (input.PeekKind() != JsonKind.EndObject)
            {
                Exception? err = UnmarshalDecode(input, out string key);
                if (err is not null)
                {
                    return err;
                }
                err = UnmarshalDecode(input, out object? value);
                if (err is not null)
                {
                    return err;
                }
                output.Set(key, value);
            }
            input.ReadToken();
            return null;
        }
        catch (JsonError e)
        {
            return e;
        }
    }

    /// <summary>Go: <c>json.UnmarshalRead</c> (Go io.Reader → TextReader).</summary>
    public static Exception? UnmarshalRead(TextReader input, out object? output, params ReadOnlySpan<JsonOption> opts) =>
        Unmarshal(input.ReadToEnd(), out output, opts);

    /// <summary>Go: <c>json.AllowDuplicateNames</c>.</summary>
    public static JsonOption AllowDuplicateNames(bool allow) => new(JsonOption.KindAllowDuplicateNames, null, allow);

    /// <summary>Go: <c>json.Deterministic</c>. Map output is always deterministic here (sorted keys).</summary>
    public static JsonOption Deterministic(bool v) => new(JsonOption.KindDeterministic, null, v);

    /// <summary>Go: <c>json.WithIndent</c>.</summary>
    public static JsonOption WithIndent(string indent) => new(JsonOption.KindIndent, indent, false);

    /// <summary>Go: <c>jsontext.WithIndentPrefix</c>.</summary>
    public static JsonOption WithIndentPrefix(string prefix) => new(JsonOption.KindIndentPrefix, prefix, false);

    /// <summary>Go: <c>json.NewDecoder</c> (over text).</summary>
    public static Decoder NewDecoder(string input, params ReadOnlySpan<JsonOption> opts) => new(input, JsonOptions.From(opts));

    /// <summary>Go: <c>jsontext.NewEncoder</c>.</summary>
    public static Encoder NewEncoder(params ReadOnlySpan<JsonOption> opts) => Encoder.New(opts);

    // ---- marshaling (the encoding/json/v2 rules tsgo relies on) -----------------------------------------------

    private static Exception? MarshalInto(StringBuilder sb, object? input, ReadOnlySpan<JsonOption> opts)
    {
        JsonOptions options = JsonOptions.From(opts);
        int start = sb.Length;
        var enc = new Encoder(sb, options, omitTopLevelNewline: true);
        try
        {
            MarshalValue(enc, input, options);
            return null;
        }
        catch (JsonError e)
        {
            sb.Length = start; // Go returns no partial output alongside an error from Marshal
            return e;
        }
    }

    private static void MarshalValue(Encoder enc, object? value, in JsonOptions options)
    {
        switch (value)
        {
            case null:
                enc.WriteToken(Token.Null);
                return;
            case MarshalerTo m:
                m.MarshalJSONTo(enc);
                return;
            case string s:
                enc.WriteToken(Token.String(s));
                return;
            case bool b:
                enc.WriteToken(Token.Bool(b));
                return;
            case double d:
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    throw new JsonError("json: cannot marshal unsupported float64 value " + d.ToString(CultureInfo.InvariantCulture));
                }
                enc.WriteToken(Token.Float(d));
                return;
            case float f:
                if (float.IsNaN(f) || float.IsInfinity(f))
                {
                    throw new JsonError("json: cannot marshal unsupported float32 value");
                }
                enc.WriteToken(Token.Float((double)f)); // PERF/approximation: Go uses 32-bit shortest formatting
                return;
            case int i:
                enc.WriteToken(Token.Int(i));
                return;
            case long l:
                enc.WriteToken(Token.Int(l));
                return;
            case short sh:
                enc.WriteToken(Token.Int(sh));
                return;
            case sbyte sb8:
                enc.WriteToken(Token.Int(sb8));
                return;
            case byte u8:
                enc.WriteToken(Token.Uint(u8));
                return;
            case ushort u16:
                enc.WriteToken(Token.Uint(u16));
                return;
            case uint u32:
                enc.WriteToken(Token.Uint(u32));
                return;
            case ulong u64:
                enc.WriteToken(Token.Uint(u64));
                return;
            case Tristate t:
                // Go: Tristate.MarshalJSON
                enc.WriteToken(t switch
                {
                    Tristate.TSTrue => Token.True,
                    Tristate.TSFalse => Token.False,
                    _ => Token.Null,
                });
                return;
            case Enum e:
                // Go int32 kinds (ModuleKind, ScriptTarget, …) encode as numbers.
                enc.WriteToken(Token.Int(Convert.ToInt64(e, CultureInfo.InvariantCulture)));
                return;
            case RootedFilePath p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case RootedDirectoryPath p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case RootedPath p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case SourceMapLocation p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case PathPattern p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case FileSpec p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case PathKey p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case ModuleSpecifier p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case RelativePath p:
                enc.WriteToken(Token.String(p.AsString()));
                return;
            case PluginImport plugin:
                // Go: struct { Name string `json:"name"` }
                enc.WriteToken(Token.BeginObject);
                enc.WriteToken(Token.String("name"));
                enc.WriteToken(Token.String(plugin.Name ?? ""));
                enc.WriteToken(Token.EndObject);
                return;
            case Unit:
                // Go: struct{}{}
                enc.WriteToken(Token.BeginObject);
                enc.WriteToken(Token.EndObject);
                return;
            case OrderedMap<string, object?> m:
                MarshalOrderedMap(enc, m, options);
                return;
            case OrderedMap<string, string[]?> m:
                MarshalOrderedMap(enc, m, options);
                return;
            case OrderedMap<string, string> m:
                MarshalOrderedMap(enc, m, options);
                return;
            case OrderedMap<string, bool> m:
                MarshalOrderedMap(enc, m, options);
                return;
            case Dictionary<string, object?> d:
                MarshalDictionary(enc, d, options);
                return;
            case Dictionary<string, string> d:
                MarshalDictionary(enc, d, options);
                return;
            case Array a:
                // Go v2 encodes a nil slice as [] by default; a C# null array never reaches here (it is `null`).
                enc.WriteToken(Token.BeginArray);
                foreach (object? element in a)
                {
                    MarshalValue(enc, element, options);
                }
                enc.WriteToken(Token.EndArray);
                return;
            case IList list:
                enc.WriteToken(Token.BeginArray);
                for (int i = 0; i < list.Count; i++)
                {
                    MarshalValue(enc, list[i], options);
                }
                enc.WriteToken(Token.EndArray);
                return;
            default:
                throw new JsonError("json: cannot marshal unsupported type " + value.GetType().FullName);
        }
    }

    /// <summary>Go: <c>collections.OrderedMap.MarshalJSONTo</c> (collections/ordered_map.go).</summary>
    public static void MarshalOrderedMap<V>(Encoder enc, OrderedMap<string, V>? m) => MarshalOrderedMap(enc, m, default);

    private static void MarshalOrderedMap<V>(Encoder enc, OrderedMap<string, V>? m, in JsonOptions options)
    {
        enc.WriteToken(Token.BeginObject);
        foreach (KeyValuePair<string, V> entry in m.Entries())
        {
            enc.WriteToken(Token.String(entry.Key));
            MarshalValue(enc, entry.Value, options);
        }
        enc.WriteToken(Token.EndObject);
    }

    private static void MarshalDictionary<V>(Encoder enc, Dictionary<string, V> d, in JsonOptions options)
    {
        // Go randomizes map order unless Deterministic(true), which sorts by name; always sort here.
        string[] keys = new string[d.Count];
        d.Keys.CopyTo(keys, 0);
        GoSort.SortFunc<string>(keys, static (a, b) => StringUtil.CompareCodePoints(a, b));
        enc.WriteToken(Token.BeginObject);
        foreach (string key in keys)
        {
            enc.WriteToken(Token.String(key));
            MarshalValue(enc, d[key], options);
        }
        enc.WriteToken(Token.EndObject);
    }

    /// <summary>Marshals any supported value through an existing encoder (for MarshalerTo implementations).</summary>
    public static void MarshalValue(Encoder enc, object? value) => MarshalValue(enc, value, default);

    // ---- unmarshaling into Go `any` --------------------------------------------------------------------------

    private static object? DecodeAny(Decoder dec)
    {
        Token t = dec.ReadToken();
        switch (t.Kind())
        {
            case JsonKind.Null:
                return null;
            case JsonKind.True:
                return true;
            case JsonKind.False:
                return false;
            case JsonKind.String:
                return t.String();
            case JsonKind.Number:
                return t.Float();
            case JsonKind.BeginArray:
                var list = new List<object?>();
                while (dec.PeekKind() != JsonKind.EndArray)
                {
                    list.Add(DecodeAny(dec));
                }
                dec.ReadToken();
                return list.ToArray();
            case JsonKind.BeginObject:
                var map = new Dictionary<string, object?>(StringComparer.Ordinal);
                while (dec.PeekKind() != JsonKind.EndObject)
                {
                    string key = dec.ReadToken().String();
                    map[key] = DecodeAny(dec);
                }
                dec.ReadToken();
                return map;
            default:
                throw new JsonError("json: unexpected token " + t.String());
        }
    }

    private static string KindName(JsonKind kind) => kind switch
    {
        JsonKind.Null => "null",
        JsonKind.True or JsonKind.False => "boolean",
        JsonKind.String => "string",
        JsonKind.Number => "number",
        JsonKind.BeginObject => "object",
        JsonKind.BeginArray => "array",
        _ => "value",
    };

    // ---- jsonwire ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Go: <c>jsonwire.AppendQuote</c> with no escape flags and AllowInvalidUTF8: escapes <c>"</c>, <c>\</c> and
    /// control characters (named escapes for \b \f \n \r \t, lowercase <c>\u00xx</c> otherwise), leaves everything
    /// else (including <c>&lt;</c>, <c>&gt;</c>, <c>&amp;</c>, U+2028, U+2029, DEL) verbatim, and replaces unpaired
    /// surrogates and U+FFFE (invalid UTF-8 in Go) with U+FFFD.
    /// </summary>
    public static void AppendQuote(StringBuilder dst, ReadOnlySpan<char> src)
    {
        dst.Append('"');
        int i = 0; // start of the pending verbatim run
        int n = 0;
        while (n < src.Length)
        {
            char c = src[n];
            if (c < 0x80)
            {
                n++;
                if (c >= 0x20 && c != '"' && c != '\\')
                {
                    continue;
                }
                dst.Append(src[i..(n - 1)]);
                AppendEscapedASCII(dst, c);
                i = n;
                continue;
            }
            // U+FFFE is the internal symbol name prefix, Go's stray "\xFE" byte (see AstUtil.InternalSymbolNamePrefix),
            // which AllowInvalidUTF8 also replaces with U+FFFD. DIVERGENCE: a genuine U+FFFE is replaced too.
            if (!char.IsSurrogate(c) && c != '\uFFFE')
            {
                n++;
                continue;
            }
            if (char.IsHighSurrogate(c) && n + 1 < src.Length && char.IsLowSurrogate(src[n + 1]))
            {
                n += 2;
                continue;
            }
            // Unpaired surrogate (or the internal symbol name prefix): the UTF-16 analogue of invalid UTF-8.
            n++;
            dst.Append(src[i..(n - 1)]);
            dst.Append('\uFFFD');
            i = n;
        }
        dst.Append(src[i..n]);
        dst.Append('"');
    }

    private static void AppendEscapedASCII(StringBuilder dst, char c)
    {
        switch (c)
        {
            case '"':
            case '\\':
                dst.Append('\\').Append(c);
                break;
            case '\b':
                dst.Append("\\b");
                break;
            case '\f':
                dst.Append("\\f");
                break;
            case '\n':
                dst.Append("\\n");
                break;
            case '\r':
                dst.Append("\\r");
                break;
            case '\t':
                dst.Append("\\t");
                break;
            default:
                const string hex = "0123456789abcdef";
                dst.Append("\\u00").Append(hex[(c >> 4) & 0xf]).Append(hex[c & 0xf]);
                break;
        }
    }

    /// <summary>
    /// Go: <c>jsonwire.AppendFloat(dst, f, 64)</c> — ES6 number-to-string formatting, except that -0 is written
    /// as <c>-0</c>.
    /// </summary>
    public static void AppendFloat(StringBuilder dst, double f) => dst.Append(FormatFloat(f));

    internal static string FormatFloat(double f)
    {
        if (f == 0)
        {
            return double.IsNegative(f) ? "-0" : "0";
        }
        // ES6 Number::toString (JsNum) matches strconv.AppendFloat('f' / 'e', -1) with the e-09 → e-9 clean-up.
        return new JsNum.Number(f).String();
    }
}
