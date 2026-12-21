// Ported from TypeScript v7.1.2: tsc/internal/packagejson/packagejson.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Namespace note: Go's package `packagejson` has a type `PackageJson`, so (per PORTING.md's namespace rule) the
// namespace is TsSharp.PackageJsonParsing. Go embeds HeaderFields/PathFields/DependencyFields in Fields (and Fields
// in PackageJson); the promoted members are forwarded by properties.
using System;
using System.Collections.Generic;
using TsSharp.Collections;

namespace TsSharp.PackageJsonParsing;

/// <summary>Go: <c>packagejson.HeaderFields</c>.</summary>
public struct HeaderFields
{
    public Expected<string> Name;    // json:"name"
    public Expected<string> Version; // json:"version"
    public Expected<string> Type;    // json:"type"
}

/// <summary>Go: <c>packagejson.PathFields</c>.</summary>
public struct PathFields
{
    public Expected<string> TSConfig;  // json:"tsconfig"
    public Expected<string> Main;      // json:"main"
    public Expected<string> Types;     // json:"types"
    public Expected<string> Typings;   // json:"typings"
    public JSONValue TypesVersions;    // json:"typesVersions"
    public ExportsOrImports Imports;   // json:"imports"
    public ExportsOrImports Exports;   // json:"exports"
}

/// <summary>Go: <c>packagejson.DependencyFields</c>.</summary>
public struct DependencyFields
{
    public Expected<Dictionary<string, string>> Dependencies;         // json:"dependencies"
    public Expected<Dictionary<string, string>> DevDependencies;      // json:"devDependencies"
    public Expected<Dictionary<string, string>> PeerDependencies;     // json:"peerDependencies"
    public Expected<Dictionary<string, string>> OptionalDependencies; // json:"optionalDependencies"

    /// <summary>Returns true if the package.json has a dependency with the given name under any of the dependency
    /// fields (dependencies, devDependencies, peerDependencies, optionalDependencies).</summary>
    public readonly bool HasDependency(string name)
    {
        if (Dependencies.TryGetValue(out Dictionary<string, string> deps) && deps is not null && deps.ContainsKey(name)) return true;
        if (DevDependencies.TryGetValue(out Dictionary<string, string> devDeps) && devDeps is not null && devDeps.ContainsKey(name)) return true;
        if (PeerDependencies.TryGetValue(out Dictionary<string, string> peerDeps) && peerDeps is not null && peerDeps.ContainsKey(name)) return true;
        if (OptionalDependencies.TryGetValue(out Dictionary<string, string> optDeps) && optDeps is not null && optDeps.ContainsKey(name)) return true;
        return false;
    }

    /// <summary>Go: <c>RangeDependencies</c>. Map iteration order is unspecified, as in Go.</summary>
    public readonly void RangeDependencies(Func<string, string, string, bool> f)
    {
        if (!Range(Dependencies, "dependencies", f)) return;
        if (!Range(DevDependencies, "devDependencies", f)) return;
        if (!Range(PeerDependencies, "peerDependencies", f)) return;
        Range(OptionalDependencies, "optionalDependencies", f);
    }

    private static bool Range(Expected<Dictionary<string, string>> field, string fieldName, Func<string, string, string, bool> f)
    {
        if (field.TryGetValue(out Dictionary<string, string> deps) && deps is not null)
        {
            foreach ((string name, string version) in deps)
            {
                if (!f(name, version, fieldName)) return false;
            }
        }
        return true;
    }

    public readonly Set<string> GetRuntimeDependencyNames()
    {
        // Go ignores the ok result here, so a partially decoded (invalid) map still contributes its entries.
        Dictionary<string, string>? deps = Dependencies.Value;
        Dictionary<string, string>? peerDeps = PeerDependencies.Value;
        Dictionary<string, string>? optDeps = OptionalDependencies.Value;
        int count = (deps?.Count ?? 0) + (peerDeps?.Count ?? 0) + (optDeps?.Count ?? 0);
        Set<string> names = CollectionsUtil.NewSetWithSizeHint<string>(count);
        if (deps is not null) foreach (string name in deps.Keys) names.Add(name);
        if (peerDeps is not null) foreach (string name in peerDeps.Keys) names.Add(name);
        if (optDeps is not null) foreach (string name in optDeps.Keys) names.Add(name);
        return names;
    }
}

/// <summary>Go: <c>packagejson.ContentMapperFields</c>.</summary>
public struct ContentMapperFields
{
    public Expected<string[]> Extensions;                       // json:"extensions"
    public Expected<string[]> Exec;                             // json:"exec"
    public Expected<string[]> CompilerOptions;                  // json:"compilerOptions"
    public Expected<bool> DynamicConfig;                        // json:"dynamicConfig"
    public Expected<Dictionary<string, string>> OutputExtensions; // json:"outputExtensions"
}

/// <summary>Go: <c>packagejson.typeScriptFields</c>.</summary>
internal struct TypeScriptFields
{
    public Expected<ContentMapperFields> ContentMapper; // json:"contentMapper"
}

/// <summary>Go: <c>packagejson.Fields</c>.</summary>
public struct Fields
{
    public HeaderFields HeaderFields;
    public PathFields PathFields;
    public DependencyFields DependencyFields;
    public Expected<ContentMapperFields> ContentMapper; // json:"-"

    // Promoted fields (Go struct embedding).
    public readonly Expected<string> Name => HeaderFields.Name;
    public readonly Expected<string> Version => HeaderFields.Version;
    public readonly Expected<string> Type => HeaderFields.Type;
    public readonly Expected<string> TSConfig => PathFields.TSConfig;
    public readonly Expected<string> Main => PathFields.Main;
    public readonly Expected<string> Types => PathFields.Types;
    public readonly Expected<string> Typings => PathFields.Typings;
    public readonly JSONValue TypesVersions => PathFields.TypesVersions;
    public readonly ExportsOrImports Imports => PathFields.Imports;
    public readonly ExportsOrImports Exports => PathFields.Exports;
    public readonly Expected<Dictionary<string, string>> Dependencies => DependencyFields.Dependencies;
    public readonly Expected<Dictionary<string, string>> DevDependencies => DependencyFields.DevDependencies;
    public readonly Expected<Dictionary<string, string>> PeerDependencies => DependencyFields.PeerDependencies;
    public readonly Expected<Dictionary<string, string>> OptionalDependencies => DependencyFields.OptionalDependencies;

    public readonly bool HasDependency(string name) => DependencyFields.HasDependency(name);

    public readonly void RangeDependencies(Func<string, string, string, bool> f) => DependencyFields.RangeDependencies(f);

    public readonly Set<string> GetRuntimeDependencyNames() => DependencyFields.GetRuntimeDependencyNames();
}

public static partial class PackageJsonUtil
{
    /// <summary>
    /// Go: <c>packagejson.Parse</c> — <c>json.Unmarshal(data, &amp;parsed, json.AllowDuplicateNames(true))</c> into
    /// the header, path and dependency fields plus <c>typescript.contentMapper</c>. On any error the result is the
    /// zero <see cref="Fields"/>.
    /// </summary>
    public static (Fields fields, Exception? err) Parse(string data)
    {
        (JsonNode? node, Exception? err) = JsonParser.Parse(data);
        if (err is not null) return (default, err);
        return Decode(node!);
    }

    /// <summary>Go: <c>packagejson.Parse</c> over UTF-8 bytes.</summary>
    public static (Fields fields, Exception? err) Parse(ReadOnlySpan<byte> data)
    {
        (JsonNode? node, Exception? err) = JsonParser.Parse(data);
        if (err is not null) return (default, err);
        return Decode(node!);
    }

    private static (Fields fields, Exception? err) Decode(JsonNode node)
    {
        // Go v2: JSON null into a struct is a no-op; any other non-object is a semantic error.
        if (node.Kind == JsonKind.Null) return (default, null);
        if (node.Kind != JsonKind.Object) return (default, JsonParser.Mismatch(node, "struct"));

        Fields parsed = default;
        Expected<TypeScriptFields> typeScript = default;
        foreach ((string name, JsonNode value) in node.Members!)
        {
            Exception? err = null;
            switch (name)
            {
                case "name": parsed.HeaderFields.Name.Unmarshal(value, DecodeString); break;
                case "version": parsed.HeaderFields.Version.Unmarshal(value, DecodeString); break;
                case "type": parsed.HeaderFields.Type.Unmarshal(value, DecodeString); break;
                case "tsconfig": parsed.PathFields.TSConfig.Unmarshal(value, DecodeString); break;
                case "main": parsed.PathFields.Main.Unmarshal(value, DecodeString); break;
                case "types": parsed.PathFields.Types.Unmarshal(value, DecodeString); break;
                case "typings": parsed.PathFields.Typings.Unmarshal(value, DecodeString); break;
                case "typesVersions":
                    (parsed.PathFields.TypesVersions, err) = JSONValue.Decode(value, allowDuplicateNames: true);
                    break;
                case "imports":
                    (parsed.PathFields.Imports, err) = ExportsOrImports.Decode(value, allowDuplicateNames: true);
                    break;
                case "exports":
                    (parsed.PathFields.Exports, err) = ExportsOrImports.Decode(value, allowDuplicateNames: true);
                    break;
                case "dependencies": parsed.DependencyFields.Dependencies.Unmarshal(value, DecodeStringMap); break;
                case "devDependencies": parsed.DependencyFields.DevDependencies.Unmarshal(value, DecodeStringMap); break;
                case "peerDependencies": parsed.DependencyFields.PeerDependencies.Unmarshal(value, DecodeStringMap); break;
                case "optionalDependencies": parsed.DependencyFields.OptionalDependencies.Unmarshal(value, DecodeStringMap); break;
                case "typescript": typeScript.Unmarshal(value, DecodeTypeScriptFields); break;
            }
            // Go v2 errors are fatal: Unmarshal fails and Parse returns Fields{}.
            if (err is not null) return (default, err);
        }

        (TypeScriptFields ts, _) = typeScript.GetValue();
        parsed.ContentMapper = ts.ContentMapper;
        return (parsed, null);
    }

    // DIVERGENCE: Go v2 merges a repeated object member into an existing map; a repeated "dependencies" etc. member
    // replaces the map here.
    private static (string, Exception?) DecodeString(JsonNode node, string _) => JsonParser.DecodeString(node);

    private static (bool, Exception?) DecodeBool(JsonNode node, bool _) => JsonParser.DecodeBool(node);

    private static (string[], Exception?) DecodeStringSlice(JsonNode node, string[] _)
    {
        (string[]? value, Exception? err) = JsonParser.DecodeStringSlice(node);
        return (value!, err);
    }

    private static (Dictionary<string, string>, Exception?) DecodeStringMap(JsonNode node, Dictionary<string, string> _)
    {
        (Dictionary<string, string>? value, Exception? err) = JsonParser.DecodeStringMap(node);
        return (value!, err);
    }

    /// <summary>Go: strict <c>json.Unmarshal</c> into <c>typeScriptFields</c> (decoded in place).</summary>
    private static (TypeScriptFields, Exception?) DecodeTypeScriptFields(JsonNode node, TypeScriptFields current)
    {
        if (node.Kind != JsonKind.Object) return (current, JsonParser.Mismatch(node, "packagejson.typeScriptFields"));
        foreach ((string name, JsonNode value) in node.Members!)
        {
            if (name == "contentMapper") current.ContentMapper.Unmarshal(value, DecodeContentMapperFields);
        }
        return (current, null);
    }

    /// <summary>Go: strict <c>json.Unmarshal</c> into <c>ContentMapperFields</c> (decoded in place).</summary>
    private static (ContentMapperFields, Exception?) DecodeContentMapperFields(JsonNode node, ContentMapperFields current)
    {
        if (node.Kind != JsonKind.Object) return (current, JsonParser.Mismatch(node, "packagejson.ContentMapperFields"));
        foreach ((string name, JsonNode value) in node.Members!)
        {
            switch (name)
            {
                case "extensions": current.Extensions.Unmarshal(value, DecodeStringSlice); break;
                case "exec": current.Exec.Unmarshal(value, DecodeStringSlice); break;
                case "compilerOptions": current.CompilerOptions.Unmarshal(value, DecodeStringSlice); break;
                case "dynamicConfig": current.DynamicConfig.Unmarshal(value, DecodeBool); break;
                case "outputExtensions": current.OutputExtensions.Unmarshal(value, DecodeStringMap); break;
            }
        }
        return (current, null);
    }

    /// <summary>Strict (Go default options) <c>json.Unmarshal(text, &amp;JSONValue)</c>; exposed for tests and callers
    /// that decode standalone JSON values.</summary>
    public static (JSONValue value, Exception? err) UnmarshalJSONValue(string text, bool allowDuplicateNames = false)
    {
        (JsonNode? node, Exception? err) = JsonParser.Parse(text);
        if (err is not null) return (default, err);
        return JSONValue.Decode(node!, allowDuplicateNames);
    }

    /// <summary>Strict <c>json.Unmarshal(text, &amp;ExportsOrImports)</c>.</summary>
    public static (ExportsOrImports value, Exception? err) UnmarshalExportsOrImports(string text, bool allowDuplicateNames = false)
    {
        (JsonNode? node, Exception? err) = JsonParser.Parse(text);
        if (err is not null) return (default, err);
        return ExportsOrImports.Decode(node!, allowDuplicateNames);
    }
}
