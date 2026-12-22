// Ported from TypeScript v7.1.2: tsc/internal/diagnostics/loc_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// loc_generated.go is written by generate.go from tools/LocProject.json; this hand port keeps its tag list and
// order (checked against the Go file by LocGeneratedTests). The //go:embed'ed loc/*.json.gz files are embedded
// resources "loc/<tag>.json.gz" (Diagnostics/Loc, copied by scripts/sync_locale_tables.py).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using TsSharp.XTextLanguage;

namespace TsSharp.DiagnosticMessages;

public static partial class DiagnosticsUtil
{
    // The supported tags, in matcher order. Go: the language.MustParse arguments of `matcher` (English first,
    // index 0, the default with no translation) and the //go:embed file names.
    internal static readonly string[] LocaleTags =
    [
        "en",
        "zh-CN",
        "zh-TW",
        "cs-CZ",
        "de-DE",
        "es-ES",
        "fr-FR",
        "it-IT",
        "ja-JP",
        "ko-KR",
        "pl-PL",
        "pt-BR",
        "ru-RU",
        "tr-TR",
    ];

    // Go: var matcher = language.NewMatcher([]language.Tag{language.English, language.MustParse("zh-CN"), ...}).
    // The holder class gives package-variable laziness: the matcher is built on first use.
    private static class LocaleMatcher
    {
        internal static readonly Matcher Value = Build();

        private static Matcher Build()
        {
            var tags = new LanguageTag[LocaleTags.Length];
            for (int i = 0; i < tags.Length; i++)
            {
                // Go: language.MustParse panics on error.
                (LanguageTag tag, Exception? err) = LanguagePkg.Parse(LocaleTags[i]);
                if (err is not null)
                {
                    throw new InvalidOperationException("language: " + err.Message);
                }
                tags[i] = tag;
            }
            return new Matcher(tags);
        }
    }

    internal static Matcher LocaleTagMatcher => LocaleMatcher.Value;

    // Go: var localeFuncs = []func() map[Key]string{nil /* English (default) */, zhCN, zhTW, ...}, each a
    // sync.OnceValue over loadLocaleData of the embedded table. Lazy<T> in ExecutionAndPublication mode runs the
    // loader once and, like sync.OnceValue, rethrows its failure on every call.
    private static class LocaleTables
    {
        internal static readonly Lazy<Dictionary<string, string>>?[] Funcs = BuildLocaleFuncs();
    }

    internal static Lazy<Dictionary<string, string>>?[] LocaleFuncs => LocaleTables.Funcs;

    private static Lazy<Dictionary<string, string>>?[] BuildLocaleFuncs()
    {
        var funcs = new Lazy<Dictionary<string, string>>?[LocaleTags.Length];
        for (int i = 1; i < funcs.Length; i++)
        {
            string resourceName = "loc/" + LocaleTags[i] + ".json.gz";
            funcs[i] = new Lazy<Dictionary<string, string>>(() => LoadLocaleData(resourceName), LazyThreadSafetyMode.ExecutionAndPublication);
        }
        return funcs;
    }

    // Go: func loadLocaleData(data string) map[Key]string — gunzips and unmarshals one embedded table.
    private static Dictionary<string, string> LoadLocaleData(string resourceName)
    {
        using Stream stream = typeof(DiagnosticsUtil).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException("failed to create gzip reader: missing resource " + resourceName);
        byte[] data;
        try
        {
            using var gr = new GZipStream(stream, CompressionMode.Decompress);
            using var buffer = new MemoryStream();
            gr.CopyTo(buffer);
            data = buffer.ToArray();
        }
        catch (InvalidDataException e)
        {
            throw new InvalidOperationException("failed to create gzip reader: " + e.Message, e);
        }
        try
        {
            return UnmarshalStringMap(data);
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException("failed to unmarshal locale data: " + e.Message, e);
        }
    }

    // json.UnmarshalRead into map[Key]string: a JSON object of string values. Like Go's json (v2), duplicate
    // names are an error.
    private static Dictionary<string, string> UnmarshalStringMap(byte[] data)
    {
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("expected a JSON object");
        }
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (true)
        {
            if (!reader.Read())
            {
                throw new JsonException("unexpected end of JSON input");
            }
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }
            string key = reader.GetString()!;
            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException("expected a JSON string for " + key);
            }
            if (!result.TryAdd(key, reader.GetString()!))
            {
                throw new JsonException("duplicate name \"" + key + "\" in object");
            }
        }
        if (reader.Read())
        {
            throw new JsonException("invalid character after top-level value");
        }
        return result;
    }
}
