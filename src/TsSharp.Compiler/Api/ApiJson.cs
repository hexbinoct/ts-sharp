// Ported from TypeScript v7.1.2: tsc/internal/api/proto.go (the types that decode themselves), and what Go's
// encoding/json/v2 makes of the types of other packages that messages have.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Execute.Tsc;
using TsSharp.Json;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Api;

internal static class ApiJson
{
    public static SyntheticProjectID ReadSyntheticProjectID(ref LspReader r)
    {
        r.Mark();
        string value = r.ReadString();
        return SyntheticProjectID.Parse(value) is (var id, true) ? id : throw r.Failure("project.SyntheticProjectID", "invalid synthetic project ID: " + value);
    }

    public static UserPreferences ReadUserPreferences(ref LspReader r)
    {
        if (r.PeekKind() is not (JsonKind.BeginObject or JsonKind.Null))
        {
            r.BeginMap("map[string]interface {}"); // throws
        }
        return UserPreferences.FromConfig(r.ReadAny() as Dictionary<string, object?> ?? []);
    }

    public static RawCompilerOptions ReadRawCompilerOptions(ref LspReader r)
    {
        var options = new RawCompilerOptions();
        JsonValue value = r.ReadValue();
        return JsonUtil.Unmarshal(value.Text!, options) is { } err ? throw r.Failure("tsoptions.RawCompilerOptions", err.Message) : options;
    }

    /// <summary>
    /// Any value, with the order of its properties. Go reads a <c>packagejson.JSONValue</c> and then makes this of it
    /// (<c>jsonValueToAny</c>).
    /// </summary>
    public static object? ReadOrdered(ref LspReader r)
    {
        switch (r.PeekKind())
        {
            case JsonKind.BeginArray:
                return r.ReadItems("[]packagejson.JSONValue", ReadOrdered);
            case JsonKind.BeginObject:
                var map = new OrderedMap<string, object?>();
                LspObject o = r.BeginMap("packagejson.JSONValue");
                while (r.NextKey(ref o, out string? key))
                {
                    map.Set(key, ReadOrdered(ref r));
                }
                return map;
            default:
                return r.ReadAny();
        }
    }

    private static ReadOnlySpan<byte> ProjectReferenceFields => "\u0001\u0000\u0000\u0004path\u0000\u000coriginalPath\u0000\u0008circular"u8;

    public static ProjectReference ReadProjectReference(ref LspReader r)
    {
        var v = new ProjectReference();
        if (r.TryNull())
        {
            return v;
        }
        LspObject o = r.BeginObject(ProjectReferenceFields, "core.ProjectReference");
        while (true)
        {
            switch (r.NextField(ProjectReferenceFields, ref o))
            {
                case 0:
                    v.Path = (RootedPath)r.ReadString("tspath.RootedPath");
                    break;
                case 1:
                    v.OriginalPath = r.ReadString();
                    break;
                case 2:
                    v.Circular = r.ReadBool();
                    break;
                default:
                    return v;
            }
        }
    }

    public static void Write(LspWriter w, ProjectReference? v)
    {
        if (v is null)
        {
            w.Null();
            return;
        }
        w.BeginObject();
        w.Name("\"path\":"u8);
        w.String(v.Path.AsString());
        if (v.OriginalPath != "")
        {
            w.Name("\"originalPath\":"u8);
            w.String(v.OriginalPath);
        }
        w.Name("\"circular\":"u8); // omitempty, which leaves out no false
        w.Bool(v.Circular);
        w.EndObject();
    }

    public static PluginImport ReadPluginImport(ref LspReader r)
    {
        string name = "";
        if (!r.TryNull())
        {
            LspObject o = r.BeginMap("core.PluginImport");
            while (r.NextKey(ref o, out string? key))
            {
                if (key == "name")
                {
                    name = r.ReadString();
                }
                else
                {
                    r.SkipValue();
                }
            }
        }
        return new PluginImport(name);
    }

    public static OrderedMap<string, string[]?>? ReadPaths(ref LspReader r)
    {
        if (r.TryNull())
        {
            return null;
        }
        r.Mark();
        if (r.PeekKind() != JsonKind.BeginObject)
        {
            r.SkipValue();
            throw r.Failure("collections.OrderedMap[string,[]string]", "cannot unmarshal non-object JSON value into Map");
        }
        var map = new OrderedMap<string, string[]?>();
        LspObject o = r.BeginMap("collections.OrderedMap[string,[]string]");
        while (r.NextKey(ref o, out string? key))
        {
            map.Set(key, r.TryNull() ? null : r.ReadStrings());
        }
        return map;
    }

    /// <summary>A struct without tags: the names are Go's, and it has fields that are not public.</summary>
    public static void Write(LspWriter w, Statistics v)
    {
        w.BeginObject();
        w.Name("\"Projects\":"u8);
        w.Integer(v.Projects);
        w.Name("\"ProjectsBuilt\":"u8);
        w.Integer(v.ProjectsBuilt);
        w.Name("\"TimestampUpdates\":"u8);
        w.Integer(v.TimestampUpdates);
        w.EndObject();
    }

    public static void Write(LspWriter w, RelationCacheSizes v)
    {
        w.BeginObject();
        w.Name("\"assignable\":"u8);
        w.Integer(v.Assignable);
        w.Name("\"identity\":"u8);
        w.Integer(v.Identity);
        w.Name("\"subtype\":"u8);
        w.Integer(v.Subtype);
        w.Name("\"strictSubtype\":"u8);
        w.Integer(v.StrictSubtype);
        w.EndObject();
    }
}
