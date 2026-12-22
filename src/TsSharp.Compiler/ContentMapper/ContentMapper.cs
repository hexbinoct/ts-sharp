// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/contentmapper.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Package contentmapper defines the types describing an external content mapper: a plugin that transforms otherwise
// unsupported file content (e.g. .vue) into virtual TypeScript during program construction.
//
// A mapper is declared in tsconfig (Definition), its implementation is described by fields in its npm package's
// package.json (Manifest), and the two are combined once the package is resolved (Mapper). Resolution itself lives in
// the tsoptions package (it needs node module resolution).
//
// The package also drives the configured content mappers at build time (Host): it spawns each mapper's package as a
// child process and talks to it over a JSON-RPC connection (reusing ipc), turning content-mapped source files into
// virtual TypeScript. Processes are consolidated by mapper identity, so many projects that use the same mapper version
// share a single process.
//
// Go's json.Value fields (Definition.Options) are raw JSON text in a string (null for Go's nil).
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.TsPath;
using Decoder = TsSharp.Json.Decoder;
using Encoder = TsSharp.Json.Encoder;

namespace TsSharp.ContentMapping;

/// <summary>
/// Go: <c>contentmapper.Definition</c> — a content mapper as declared in a tsconfig's "contentMappers": the npm package
/// that implements the mapper, its effective file extensions, and an optional project-relative include filter.
/// A struct (Go value type) so <c>mapper.Definition.Extensions = …</c> mutates in place, as in Go.
/// </summary>
public struct Definition : MarshalerTo, UnmarshalerFrom
{
    public string Package; // json:"package"
    public string[]? Extensions; // json:"extensions"
    public string[]? Include; // json:"include,omitzero"
    /// <summary>
    /// OutputExtensions contains the resolved mapping after applying manifest defaults and project overrides. It
    /// determines declaration filenames and their module format; canonical virtual outputs must agree.
    /// </summary>
    public Dictionary<string, string>? OutputExtensions; // json:"outputExtensions,omitzero"
    /// <summary>Go: <c>json.Value</c> (raw JSON text); null when absent.</summary>
    public string? Options; // json:"options,omitempty"

    public readonly void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("package"));
        enc.WriteToken(Token.String(Package ?? ""));
        enc.WriteToken(Token.String("extensions"));
        JsonUtil.MarshalValue(enc, Extensions ?? []);
        if (Include is not null)
        {
            enc.WriteToken(Token.String("include"));
            JsonUtil.MarshalValue(enc, Include);
        }
        if (OutputExtensions is not null)
        {
            enc.WriteToken(Token.String("outputExtensions"));
            JsonUtil.MarshalValue(enc, OutputExtensions);
        }
        if (!string.IsNullOrEmpty(Options))
        {
            enc.WriteToken(Token.String("options"));
            enc.WriteRawValue(Options);
        }
        enc.WriteToken(Token.EndObject);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        Definition d = this;
        JsonUtil.ReadObject(dec, "contentmapper.Definition", name =>
        {
            switch (name)
            {
                case "package":
                    d.Package = JsonUtil.ReadString(dec, d.Package ?? "");
                    break;
                case "extensions":
                    d.Extensions = JsonUtil.ReadStringSlice(dec);
                    break;
                case "include":
                    d.Include = JsonUtil.ReadStringSlice(dec);
                    break;
                case "outputExtensions":
                    d.OutputExtensions = ContentMapperUtil.ReadStringMap(dec);
                    break;
                case "options":
                    d.Options = dec.ReadValue();
                    break;
                default:
                    dec.SkipValue();
                    break;
            }
        });
        this = d;
    }
}

/// <summary>
/// Go: <c>contentmapper.Manifest</c> — the content-mapper information read from a package's package.json: its name and
/// version (which form the mapper's identity), the argv used to run it, and the compiler options it declares it depends on.
/// </summary>
public struct Manifest
{
    public string Name;
    public string Version;
    public string[]? Exec;
    public string[]? CompilerOptions;
    public bool DynamicConfig;
    public Dictionary<string, string>? DefaultOutputExtensions;
    public string[]? DefaultExtensions;
}

/// <summary>
/// Go: <c>contentmapper.Mapper</c> — a resolved content mapper: its tsconfig Definition combined with the Manifest
/// resolved from the package's package.json, plus the package directory used as the mapper's working directory.
/// (Go embeds Definition and Manifest; their promoted fields are forwarded as properties.)
/// </summary>
public sealed class Mapper
{
    public Definition Definition;
    public Manifest Manifest; // json:"-"
    /// <summary>The real path directory returned by package resolution for package-based mappers.</summary>
    public RootedDirectoryPath PackageDirectory; // json:"-"
    /// <summary>Provided by an LSP client extension for inferred project content mappers.</summary>
    public string ContributionID = ""; // json:"-"

    // Promoted fields (Go struct embedding).
    public string Package { get => Definition.Package ?? ""; set => Definition.Package = value; }
    public string[]? Extensions { get => Definition.Extensions; set => Definition.Extensions = value; }
    public string[]? Include { get => Definition.Include; set => Definition.Include = value; }
    public string? Options { get => Definition.Options; set => Definition.Options = value; }
    public string Name { get => Manifest.Name ?? ""; set => Manifest.Name = value; }
    public string Version { get => Manifest.Version ?? ""; set => Manifest.Version = value; }
    public string[]? Exec { get => Manifest.Exec; set => Manifest.Exec = value; }
    public string[]? CompilerOptions { get => Manifest.CompilerOptions; set => Manifest.CompilerOptions = value; }
    public bool DynamicConfig { get => Manifest.DynamicConfig; set => Manifest.DynamicConfig = value; }
    public string[]? DefaultExtensions { get => Manifest.DefaultExtensions; set => Manifest.DefaultExtensions = value; }

    /// <summary>DiagnosticName returns the best available user-facing name, including when manifest resolution failed.</summary>
    public string DiagnosticName()
    {
        if (Name != "")
        {
            return Name;
        }
        if (Package != "")
        {
            return Package;
        }
        return ContributionID;
    }

    /// <summary>
    /// Identity returns the mapper's "name@version" identity, or just the name when it declares no version, or an empty
    /// string when the mapper has not been resolved to a name.
    /// </summary>
    public string Identity()
    {
        if (ContributionID != "")
        {
            return ContributionID + " (" + manifestIdentity() + ")";
        }
        return manifestIdentity();
    }

    private string manifestIdentity()
    {
        if (Name == "")
        {
            return "";
        }
        if (Version == "")
        {
            return Name;
        }
        return Name + "@" + Version;
    }

    /// <summary>Go: <c>(*Mapper).Equals</c> — compares the complete mapper configuration, not just its advertised identity.</summary>
    public static bool AreEqual(Mapper? m, Mapper? other)
    {
        if (ReferenceEquals(m, other))
        {
            return true;
        }
        if (m is null || other is null)
        {
            return false;
        }
        return m.Package == other.Package &&
            SliceEqual(m.Extensions, other.Extensions) &&
            SliceEqual(m.Include, other.Include) &&
            MapEqual(m.Definition.OutputExtensions, other.Definition.OutputExtensions) &&
            (m.Options is null) == (other.Options is null) &&
            (m.Options ?? "") == (other.Options ?? "") &&
            m.Name == other.Name &&
            m.Version == other.Version &&
            SliceEqual(m.Exec, other.Exec) &&
            SliceEqual(m.CompilerOptions, other.CompilerOptions) &&
            m.DynamicConfig == other.DynamicConfig &&
            SliceEqual(m.DefaultExtensions, other.DefaultExtensions) &&
            MapEqual(m.Manifest.DefaultOutputExtensions, other.Manifest.DefaultOutputExtensions) &&
            m.PackageDirectory == other.PackageDirectory &&
            m.ContributionID == other.ContributionID;
    }

    /// <summary>Go: <c>(*Mapper).Equals</c>.</summary>
    public bool Equals(Mapper? other) => AreEqual(this, other);

    private static bool SliceEqual(string[]? a, string[]? b) =>
        (a is null) == (b is null) && a.AsSpan().SequenceEqual(b.AsSpan());

    private static bool MapEqual(Dictionary<string, string>? a, Dictionary<string, string>? b)
    {
        if ((a is null) != (b is null))
        {
            return false;
        }
        if (a is null || b is null)
        {
            return true;
        }
        if (a.Count != b.Count)
        {
            return false;
        }
        foreach (KeyValuePair<string, string> entry in a)
        {
            if (!b.TryGetValue(entry.Key, out string? value) || value != entry.Value)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// TransformIdentity fingerprints the mapper's identity, declared compiler options, include filter, and runtime
    /// output contract so both transformed-file caches and incremental emit are invalidated when these change. It is a
    /// pure function of the mapper and options and never starts the mapper process.
    /// </summary>
    public Uint128 TransformIdentity(CompilerOptions? options)
    {
        var (declared, _) = MarshalDeclaredOptions(options);
        var (optionsJSON, _) = JsonUtil.Marshal(new orderedValues(declared));
        string outputExtensionsJSON = "";
        if (Definition.OutputExtensions is { Count: > 0 })
        {
            (outputExtensionsJSON, _) = JsonUtil.Marshal(Definition.OutputExtensions, JsonUtil.Deterministic(true));
        }
        string includeJSON = "";
        if (Include is not null)
        {
            (includeJSON, _) = JsonUtil.Marshal(Include);
        }
        var buf = new List<byte>();
        buf.AddRange(Encoding.UTF8.GetBytes(Identity()));
        buf.Add(0);
        buf.AddRange(Encoding.UTF8.GetBytes(Options ?? ""));
        buf.Add(0);
        buf.AddRange(Encoding.UTF8.GetBytes(optionsJSON ?? ""));
        if (outputExtensionsJSON.Length > 0)
        {
            buf.Add(0);
            buf.AddRange(Encoding.UTF8.GetBytes(outputExtensionsJSON));
        }
        if (includeJSON.Length > 0)
        {
            buf.Add(0);
            buf.AddRange(Encoding.UTF8.GetBytes(includeJSON));
        }
        return Xxh3.Hash128(buf.ToArray());
    }

    /// <summary>
    /// MarshalDeclaredOptions marshals just the compiler options this mapper declared it depends on, in the declared
    /// order, skipping any that are unset. Marshaling only the declared fields avoids serializing the whole
    /// CompilerOptions when a mapper depends on few options (or none).
    /// </summary>
    public (OrderedMap<string, JsonValue>? declared, Exception? err) MarshalDeclaredOptions(CompilerOptions? options)
    {
        string[]? compilerOptions = CompilerOptions;
        var @out = new OrderedMap<string, JsonValue>(compilerOptions?.Length ?? 0);
        if (options is null || compilerOptions is null || compilerOptions.Length == 0)
        {
            return (@out, null);
        }
        var (fields, err) = ContentMapperUtil.compilerOptionFields(options);
        if (err is not null)
        {
            return (null, err);
        }
        foreach (string name in compilerOptions)
        {
            // Go reflects over the CompilerOptions struct: a name that is no option's json tag is skipped, and so is
            // an option whose value is zero. CompilerOptions marshals with omitzero, so the members of its JSON
            // encoding are exactly the named options with non-zero values, each encoded as json.Marshal(field) does.
            if (!fields!.TryGetValue(name, out string? raw))
            {
                continue;
            }
            @out.Set(name, new JsonValue(raw));
        }
        return (@out, null);
    }

    /// <summary>Marshals an OrderedMap of raw values (Go: <c>json.Marshal(*collections.OrderedMap[string, json.Value])</c>).</summary>
    private readonly struct orderedValues(OrderedMap<string, JsonValue>? map) : MarshalerTo
    {
        public void MarshalJSONTo(Encoder enc) => JsonUtil.MarshalOrderedMap(enc, map ?? new OrderedMap<string, JsonValue>());
    }
}

public static partial class ContentMapperUtil
{
    /// <summary>Go: <c>contentmapper.ErrProjectUnavailable</c>.</summary>
    public static readonly Exception ErrProjectUnavailable = GoErrors.New("content mapper project is unavailable");

    /// <summary>Go: <c>contentmapper.IsSupportedVirtualExtension</c>.</summary>
    public static bool IsSupportedVirtualExtension(string extension) => extension switch
    {
        ".js" or ".jsx" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".mts" or ".cts" or ".json" => true,
        _ => false,
    };

    /// <summary>Go: <c>contentmapper.IsValidExtension</c>.</summary>
    public static bool IsValidExtension(string extension) =>
        extension.Length > 1 && extension[0] == '.' && extension.AsSpan().IndexOfAny('/', '\\') < 0;

    /// <summary>Go: <c>contentmapper.HasReservedSourceExtension</c>.</summary>
    public static bool HasReservedSourceExtension(string extension)
    {
        foreach (string[] extensions in TsPathUtil.AllSupportedExtensionsWithJson)
        {
            foreach (string nativeExtension in extensions)
            {
                // UTF16: Go slices by byte length; the native extensions are ASCII, so the UTF-16 suffix is the same text.
                if (extension.Length >= nativeExtension.Length &&
                    StringUtil.EqualFold(extension.AsSpan(extension.Length - nativeExtension.Length), nativeExtension))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Go: <c>contentmapper.compilerOptionFields</c> maps each CompilerOptions option name (its json tag) to its struct
    /// field index, for reflection. Without reflection, this returns each set option's name with the raw JSON of its
    /// value, from the generated CompilerOptions marshaler (fields in declaration order, zero values omitted).
    /// </summary>
    internal static (Dictionary<string, string>? fields, Exception? err) compilerOptionFields(CompilerOptions options)
    {
        var (text, err) = JsonUtil.Marshal(options);
        if (err is not null)
        {
            return (null, err);
        }
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var dec = JsonUtil.NewDecoder(text);
        try
        {
            JsonUtil.ReadObject(dec, "core.CompilerOptions", name => fields[name] = dec.ReadValue());
        }
        catch (JsonError e)
        {
            return (null, e);
        }
        return (fields, null);
    }

    /// <summary>Go: unmarshal into a <c>map[string]string</c> field (null yields nil; <c>{}</c> an empty, non-nil map).</summary>
    internal static Dictionary<string, string>? ReadStringMap(Decoder dec)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!JsonUtil.ReadObject(dec, "map[string]string", name => map[name] = JsonUtil.ReadString(dec, "")))
        {
            return null;
        }
        return map;
    }
}
