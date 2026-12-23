// Ported from TypeScript v7.1.2: tsc/internal/ls/lsconv/converters.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;
using TsSharp.Bundled;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;

namespace TsSharp.LanguageServices.LsConv;

public static partial class LsConvUtil
{
    public static ScriptKind LanguageKindToScriptKind(LanguageKind languageID) => languageID.ToString() switch
    {
        "typescript" => ScriptKind.TS,
        "typescriptreact" => ScriptKind.TSX,
        "javascript" => ScriptKind.JS,
        "javascriptreact" => ScriptKind.JSX,
        "json" => ScriptKind.JSON,
        _ => ScriptKind.Unknown,
    };

    public static DocumentUri FileNameToDocumentURI(RootedFilePath fileName) => PathToDocumentURI(fileName.AsPath());

    public static DocumentUri PathToDocumentURI(RootedPath rootedPath)
    {
        string path = rootedPath.AsString();
        if (BundledUtil.IsBundled(path))
        {
            return new DocumentUri(path);
        }
        if (rootedPath.IsDynamic())
        {
            return LsProtoUtil.DynamicFileNameToDocumentUri(rootedPath);
        }

        var uri = new StringBuilder("file://", path.Length + 16);
        (string volume, path, _) = TsPathUtil.SplitVolumePath(path);
        if (volume != "")
        {
            uri.Append('/').Append(Uri.EscapeDataString(volume));
        }

        ReadOnlySpan<char> rest = path;
        if (rest.StartsWith("//"))
        {
            rest = rest[2..];
        }

        // Go escapes each part with url.PathEscape and then what vscode-uri escapes and Go doesn't
        // (https://github.com/microsoft/vscode-uri/blob/edfdccd976efaf4bb8fdeca87e97c47257721729/src/uri.ts#L455).
        // Together that is everything but the unreserved characters, which is what EscapeDataString does.
        bool first = true;
        foreach (System.Range part in rest.Split('/'))
        {
            if (!first)
            {
                uri.Append('/');
            }
            first = false;
            uri.Append(Uri.EscapeDataString(rest[part]));
        }
        return new DocumentUri(uri.ToString());
    }
}
