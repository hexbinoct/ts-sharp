// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/rawcompileroptions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>
/// Go: <c>RawCompilerOptions</c> — the JSON/API representation of compiler options. Filesystem paths remain strings
/// until Finalize resolves them against a base directory and constructs a CompilerOptions with typed path guarantees.
/// </summary>
public sealed class RawCompilerOptions : MarshalerTo, UnmarshalerFrom
{
    private OrderedMap<string, object?>? _values;

    public RawCompilerOptions()
    {
    }

    public RawCompilerOptions(OrderedMap<string, object?>? values) => _values = values;

    public void MarshalJSONTo(Encoder enc)
    {
        // Go: an empty OrderedMap marshals as {}.
        JsonUtil.MarshalOrderedMap(enc, _values ?? new OrderedMap<string, object?>());
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        _values ??= CollectionsUtil.NewOrderedMapWithSizeHint<string, object?>(0);
        Exception? err = TsOptionsUtil.UnmarshalRawCompilerOptions(dec, _values);
        if (err is not null)
        {
            throw err as JsonError ?? new JsonError(err.Message);
        }
    }

    /// <summary>Go: <c>(*RawCompilerOptions).Finalize</c>.</summary>
    public (CompilerOptions options, List<Diagnostic>? diagnostics) Finalize(RootedDirectoryPath basePath)
    {
        var options = new CompilerOptions();
        if (_values is null)
        {
            return (options, null);
        }
        List<Diagnostic>? diagnostics = null;
        foreach (KeyValuePair<string, object?> entry in _values.Entries())
        {
            string key = entry.Key;
            object? value = entry.Value;
            CommandLineOption? option = TsOptionsUtil.CommandLineCompilerOptionsMap.Get(key);
            if (option is not null && key != option.Name)
            {
                continue;
            }
            CommandLineOptionPathKind pathKind = CommandLineOptionPathKind.None;
            if (option is not null)
            {
                pathKind = option.PathKind;
                if (option.Kind == CommandLineOptionKind.List)
                {
                    if (option.Elements() is { } element)
                    {
                        pathKind = element.PathKind;
                    }
                }
            }
            else if (key == "configFilePath")
            {
                pathKind = CommandLineOptionPathKind.File;
            }
            else if (key == "pathsBasePath")
            {
                pathKind = CommandLineOptionPathKind.Directory;
            }
            else if (key != "allowNonTsExtensions" && key != "suppressOutputPathCheck")
            {
                continue;
            }
            if (pathKind.IsRooted())
            {
                if (option is not null && option.Kind == CommandLineOptionKind.List)
                {
                    value = CoreUtil.Map(TsOptionsUtil.ParseStringArray(value), (string path) =>
                    {
                        if (TsOptionsUtil.StartsWithConfigDirTemplate(path))
                        {
                            return (object?)TsOptionsUtil.GetSubstitutedPathWithConfigDirTemplate(path, basePath);
                        }
                        return TsPathUtil.GetNormalizedAbsolutePath(path, basePath);
                    });
                }
                else if (value is string path && path != "")
                {
                    if (TsOptionsUtil.StartsWithConfigDirTemplate(path))
                    {
                        value = TsOptionsUtil.GetSubstitutedPathWithConfigDirTemplate(path, basePath);
                    }
                    else
                    {
                        value = TsPathUtil.GetNormalizedAbsolutePath(path, basePath);
                    }
                }
            }
            TsOptionsUtil.ParseCompilerOptions(key, value, options);
        }
        return (options, diagnostics);
    }
}

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>UnmarshalRawCompilerOptions</c>.</summary>
    public static Exception? UnmarshalRawCompilerOptions(Decoder dec, OrderedMap<string, object?> values)
    {
        try
        {
            Token token = dec.ReadToken();
            if (token.Kind() == JsonKind.Null)
            {
                return null;
            }
            if (token.Kind() != JsonKind.BeginObject)
            {
                return new JsonError("cannot unmarshal non-object JSON value into RawCompilerOptions");
            }
            while (dec.PeekKind() != JsonKind.EndObject)
            {
                Exception? decodeErr = JsonUtil.UnmarshalDecode(dec, out string key);
                if (decodeErr is not null)
                {
                    return decodeErr;
                }
                object? value;
                if (key == "paths" && dec.PeekKind() == JsonKind.BeginObject)
                {
                    var paths = CollectionsUtil.NewOrderedMapWithSizeHint<string, object?>(0);
                    decodeErr = JsonUtil.UnmarshalDecode(dec, paths);
                    if (decodeErr is not null)
                    {
                        return decodeErr;
                    }
                    value = paths;
                }
                else
                {
                    decodeErr = JsonUtil.UnmarshalDecode(dec, out value);
                    if (decodeErr is not null)
                    {
                        return decodeErr;
                    }
                }
                values.Set(key, value);
            }
            dec.ReadToken();
            return null;
        }
        catch (JsonError e)
        {
            return e;
        }
    }
}
