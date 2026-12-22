// Ported from TypeScript v7.1.2: tsc/internal/execute/tsctests/readablebuildinfo.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Incremental;
using TsSharp.Json;
using Token = TsSharp.Json.Token;
using Encoder = TsSharp.Json.Encoder;

namespace TsSharp.Baselines.Tsc;

/// <summary>Go: <c>tsctests.readableBuildInfo</c>.</summary>
internal sealed class ReadableBuildInfo : MarshalerTo
{
    private BuildInfo buildInfo;
    private string Version = "";

    // Common between incremental and tsc -b buildinfo for non incremental programs
    private bool Errors;
    private bool CheckPending;
    private List<readableBuildInfoRoot> Root;
    private string[] PackageJsons;
    private string[] MissingPackageJsons;

    // IncrementalProgram info
    private string[] FileNames;
    private List<readableBuildInfoFileInfo> FileInfos;
    private List<string[]> FileIdsList;
    private OrderedMap<string, object> Options;
    private OrderedMap<string, string[]> ReferencedMap;
    private List<readableBuildInfoSemanticDiagnostic> SemanticDiagnosticsPerFile;
    private List<readableBuildInfoDiagnosticsOfFile> EmitDiagnosticsPerFile;
    private string[] ChangeFileSet; // List of changed files in the program, not the whole set of files
    private List<readableBuildInfoFilePendingEmit> AffectedFilesPendingEmit;
    private string LatestChangedDtsFile = ""; // Because this is only output file in the program, we dont need fileId to deduplicate name
    private List<readableBuildInfoEmitSignature> EmitSignatures;
    private List<readableBuildInfoResolvedRoot> ResolvedRoot;
    private int Size; // Size of the build info file

    // NonIncrementalProgram info
    private bool SemanticErrors;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteString(enc, "version", Version);
        BuildInfoJson.WriteBool(enc, "errors", Errors);
        BuildInfoJson.WriteBool(enc, "checkPending", CheckPending);
        BuildInfoJson.WriteArray(enc, "root", Root);
        BuildInfoJson.WriteStrings(enc, "packageJsons", PackageJsons);
        BuildInfoJson.WriteStrings(enc, "missingPackageJsons", MissingPackageJsons);
        BuildInfoJson.WriteStrings(enc, "fileNames", FileNames);
        BuildInfoJson.WriteArray(enc, "fileInfos", FileInfos);
        if (FileIdsList != null)
        {
            enc.WriteToken(Token.String("fileIdsList"));
            enc.WriteToken(Token.BeginArray);
            foreach (var ids in FileIdsList)
            {
                writeStringArrayValue(enc, ids);
            }
            enc.WriteToken(Token.EndArray);
        }
        if (Options != null)
        {
            enc.WriteToken(Token.String("options"));
            JsonUtil.MarshalOrderedMap(enc, Options);
        }
        if (ReferencedMap != null)
        {
            enc.WriteToken(Token.String("referencedMap"));
            enc.WriteToken(Token.BeginObject);
            foreach (var entry in ReferencedMap.Entries())
            {
                enc.WriteToken(Token.String(entry.Key));
                writeStringArrayValue(enc, entry.Value);
            }
            enc.WriteToken(Token.EndObject);
        }
        BuildInfoJson.WriteArray(enc, "semanticDiagnosticsPerFile", SemanticDiagnosticsPerFile);
        BuildInfoJson.WriteArray(enc, "emitDiagnosticsPerFile", EmitDiagnosticsPerFile);
        BuildInfoJson.WriteStrings(enc, "changeFileSet", ChangeFileSet);
        BuildInfoJson.WriteArray(enc, "affectedFilesPendingEmit", AffectedFilesPendingEmit);
        BuildInfoJson.WriteString(enc, "latestChangedDtsFile", LatestChangedDtsFile);
        BuildInfoJson.WriteArray(enc, "emitSignatures", EmitSignatures);
        BuildInfoJson.WriteArray(enc, "resolvedRoot", ResolvedRoot);
        BuildInfoJson.WriteInt(enc, "size", Size);
        BuildInfoJson.WriteBool(enc, "semanticErrors", SemanticErrors);
        enc.WriteToken(Token.EndObject);
    }

    internal static void writeStringArrayValue(Encoder enc, string[] values)
    {
        enc.WriteToken(Token.BeginArray);
        foreach (var v in values ?? [])
        {
            enc.WriteToken(Token.String(v));
        }
        enc.WriteToken(Token.EndArray);
    }

    internal static string ToReadableBuildInfo(BuildInfo buildInfo, string buildInfoText)
    {
        var readable = new ReadableBuildInfo
        {
            buildInfo = buildInfo,
            Version = buildInfo.Version,
            Errors = buildInfo.Errors,
            CheckPending = buildInfo.CheckPending,
            FileNames = buildInfo.FileNames?.ToArray(),
            LatestChangedDtsFile = buildInfo.LatestChangedDtsFile,
            SemanticErrors = buildInfo.SemanticErrors,
            PackageJsons = buildInfo.PackageJsons,
            MissingPackageJsons = buildInfo.MissingPackageJsons,
            Size = Encoding.UTF8.GetByteCount(buildInfoText),
        };
        if (buildInfo.Options != null)
        {
            readable.Options = buildInfo.Options.OrderedMap;
        }
        readable.setFileInfos();
        readable.setRoot();
        readable.setFileIdsList();
        readable.setReferencedMap();
        readable.setChangeFileSet();
        readable.setSemanticDiagnostics();
        readable.setEmitDiagnostics();
        readable.setAffectedFilesPendingEmit();
        readable.setEmitSignatures();
        readable.setResolvedRoot();
        var (contents, err) = JsonUtil.MarshalIndent(readable, "", "  ");
        if (err != null)
        {
            throw new InvalidOperationException("readableBuildInfo: failed to marshal readable build info: " + err.Message);
        }
        return contents;
    }

    private string toFilePath(int fileId) => buildInfo.FileNames[fileId - 1];

    private string[] toFilePathSet(int fileIdListId) => FileIdsList[fileIdListId - 1];

    private readableBuildInfoDiagnostic[] toReadableBuildInfoDiagnostic(BuildInfoDiagnostic[] diagnostics) =>
        CoreUtil.Map(diagnostics, d => new readableBuildInfoDiagnostic
        {
            File = d.File != 0 ? toFilePath(d.File) : "",
            NoFile = d.NoFile,
            Pos = d.Pos,
            End = d.End,
            Code = d.Code,
            Category = d.Category,
            MessageKey = d.MessageKey,
            MessageArgs = d.MessageArgs,
            MessageChain = toReadableBuildInfoDiagnostic(d.MessageChain),
            RelatedInformation = toReadableBuildInfoDiagnostic(d.RelatedInformation),
            ReportsUnnecessary = d.ReportsUnnecessary,
            ReportsDeprecated = d.ReportsDeprecated,
            SkippedOnNoEmit = d.SkippedOnNoEmit,
            RepopulateInfo = d.RepopulateInfo,
        });

    private readableBuildInfoDiagnosticsOfFile toReadableBuildInfoDiagnosticsOfFile(BuildInfoDiagnosticsOfFile diagnostics) => new()
    {
        file = toFilePath(diagnostics.FileId),
        diagnostics = toReadableBuildInfoDiagnostic(diagnostics.Diagnostics),
    };

    private void setFileInfos()
    {
        var infos = buildInfo.FileInfos;
        if (infos == null)
        {
            return;
        }
        FileInfos = [];
        for (int index = 0; index < infos.Length; index++)
        {
            var original = infos[index];
            var fileInfo = original.GetFileInfo();
            // Dont set original for string encoding
            if (original.HasSignature())
            {
                original = null;
            }
            FileInfos.Add(new readableBuildInfoFileInfo
            {
                FileName = toFilePath(index + 1),
                Version = fileInfo.Version(),
                Signature = fileInfo.Signature(),
                AffectsGlobalScope = fileInfo.AffectsGlobalScope(),
                ImpliedNodeFormat = fileInfo.ImpliedNodeFormat().String(),
                Original = original,
            });
        }
    }

    private void setRoot()
    {
        if (buildInfo.Root == null)
        {
            return;
        }
        Root = [];
        foreach (var original in buildInfo.Root)
        {
            string[] files;
            if (original.NonIncremental != "")
            {
                files = [original.NonIncremental];
            }
            else if (original.End == 0)
            {
                files = [toFilePath(original.Start)];
            }
            else
            {
                var list = new List<string>(original.End - original.Start + 1);
                for (int i = original.Start; i <= original.End; i++)
                {
                    list.Add(toFilePath(i));
                }
                files = [.. list];
            }
            Root.Add(new readableBuildInfoRoot { Files = files, Original = original });
        }
    }

    private void setFileIdsList()
    {
        if (buildInfo.FileIdsList == null)
        {
            return;
        }
        FileIdsList = [];
        foreach (var ids in buildInfo.FileIdsList)
        {
            FileIdsList.Add(CoreUtil.Map(ids, toFilePath));
        }
    }

    private void setReferencedMap()
    {
        if (buildInfo.ReferencedMap != null)
        {
            ReferencedMap = new OrderedMap<string, string[]>();
            foreach (var entry in buildInfo.ReferencedMap)
            {
                ReferencedMap.Set(toFilePath(entry.FileId), toFilePathSet(entry.FileIdListId));
            }
        }
    }

    private void setChangeFileSet() => ChangeFileSet = CoreUtil.Map(buildInfo.ChangeFileSet, toFilePath);

    private void setSemanticDiagnostics()
    {
        if (buildInfo.SemanticDiagnosticsPerFile == null)
        {
            return;
        }
        SemanticDiagnosticsPerFile = [];
        foreach (var diagnostics in buildInfo.SemanticDiagnosticsPerFile)
        {
            if (diagnostics.FileId != 0)
            {
                SemanticDiagnosticsPerFile.Add(new readableBuildInfoSemanticDiagnostic { file = toFilePath(diagnostics.FileId) });
            }
            else
            {
                SemanticDiagnosticsPerFile.Add(new readableBuildInfoSemanticDiagnostic { diagnostics = toReadableBuildInfoDiagnosticsOfFile(diagnostics.Diagnostics) });
            }
        }
    }

    private void setEmitDiagnostics()
    {
        if (buildInfo.EmitDiagnosticsPerFile == null)
        {
            return;
        }
        EmitDiagnosticsPerFile = [];
        foreach (var d in buildInfo.EmitDiagnosticsPerFile)
        {
            EmitDiagnosticsPerFile.Add(toReadableBuildInfoDiagnosticsOfFile(d));
        }
    }

    private void setAffectedFilesPendingEmit()
    {
        if (buildInfo.AffectedFilesPendingEmit == null)
        {
            return;
        }
        var fullEmitKind = IncrementalUtil.GetFileEmitKind(buildInfo.GetCompilerOptions(default));
        AffectedFilesPendingEmit = [];
        foreach (var pendingEmit in buildInfo.AffectedFilesPendingEmit)
        {
            var emitKind = pendingEmit.EmitKind == 0 ? fullEmitKind : pendingEmit.EmitKind;
            AffectedFilesPendingEmit.Add(new readableBuildInfoFilePendingEmit
            {
                file = toFilePath(pendingEmit.FileId),
                emitKind = toReadableFileEmitKind(emitKind),
                original = pendingEmit,
            });
        }
    }

    private static string toReadableFileEmitKind(FileEmitKind fileEmitKind)
    {
        var builder = new StringBuilder();
        void addFlags(string flags)
        {
            if (builder.Length == 0)
            {
                builder.Append(flags);
            }
            else
            {
                builder.Append('|').Append(flags);
            }
        }
        if (fileEmitKind != 0)
        {
            if ((fileEmitKind & FileEmitKind.Js) != 0)
            {
                addFlags("Js");
            }
            if ((fileEmitKind & FileEmitKind.JsMap) != 0)
            {
                addFlags("JsMap");
            }
            if ((fileEmitKind & FileEmitKind.JsInlineMap) != 0)
            {
                addFlags("JsInlineMap");
            }
            if ((fileEmitKind & FileEmitKind.Dts) == FileEmitKind.Dts)
            {
                addFlags("Dts");
            }
            else
            {
                if ((fileEmitKind & FileEmitKind.DtsEmit) != 0)
                {
                    addFlags("DtsEmit");
                }
                if ((fileEmitKind & FileEmitKind.DtsErrors) != 0)
                {
                    addFlags("DtsErrors");
                }
            }
            if ((fileEmitKind & FileEmitKind.DtsMap) != 0)
            {
                addFlags("DtsMap");
            }
        }
        if (builder.Length != 0)
        {
            return builder.ToString();
        }
        return "None";
    }

    private void setEmitSignatures()
    {
        if (buildInfo.EmitSignatures == null)
        {
            return;
        }
        EmitSignatures = [];
        foreach (var signature in buildInfo.EmitSignatures)
        {
            EmitSignatures.Add(new readableBuildInfoEmitSignature
            {
                File = toFilePath(signature.FileId),
                Signature = signature.Signature,
                DiffersOnlyInDtsMap = signature.DiffersOnlyInDtsMap,
                DiffersInOptions = signature.DiffersInOptions,
                Original = signature,
            });
        }
    }

    private void setResolvedRoot()
    {
        if (buildInfo.ResolvedRoot == null)
        {
            return;
        }
        ResolvedRoot = [];
        foreach (var original in buildInfo.ResolvedRoot)
        {
            ResolvedRoot.Add(new readableBuildInfoResolvedRoot
            {
                Resolved = toFilePath(original.Resolved),
                Root = toFilePath(original.Root),
            });
        }
    }
}

internal sealed class readableBuildInfoRoot : MarshalerTo
{
    internal string[] Files; // json:"files,omitzero"
    internal BuildInfoRoot Original; // json:"original,omitzero"

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteStrings(enc, "files", Files);
        if (Original != null)
        {
            enc.WriteToken(Token.String("original"));
            Original.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndObject);
    }
}

internal sealed class readableBuildInfoFileInfo : MarshalerTo
{
    internal string FileName = "";
    internal string Version = "";
    internal string Signature = "";
    internal bool AffectsGlobalScope;
    internal string ImpliedNodeFormat = "";
    internal BuildInfoFileInfo Original; // Original file path, if available

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteString(enc, "fileName", FileName);
        BuildInfoJson.WriteString(enc, "version", Version);
        BuildInfoJson.WriteString(enc, "signature", Signature);
        BuildInfoJson.WriteBool(enc, "affectsGlobalScope", AffectsGlobalScope);
        BuildInfoJson.WriteString(enc, "impliedNodeFormat", ImpliedNodeFormat);
        if (Original != null)
        {
            enc.WriteToken(Token.String("original"));
            Original.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndObject);
    }
}

internal sealed class readableBuildInfoDiagnostic : MarshalerTo
{
    internal string File = "";
    internal bool NoFile;
    internal int Pos;
    internal int End;
    internal int Code;
    internal Category Category;
    internal string MessageKey = "";
    internal string[] MessageArgs;
    internal readableBuildInfoDiagnostic[] MessageChain;
    internal readableBuildInfoDiagnostic[] RelatedInformation;
    internal bool ReportsUnnecessary;
    internal bool ReportsDeprecated;
    internal bool SkippedOnNoEmit;
    internal BuildInfoRepopulateInfo RepopulateInfo;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteString(enc, "file", File);
        BuildInfoJson.WriteBool(enc, "noFile", NoFile);
        BuildInfoJson.WriteInt(enc, "pos", Pos);
        BuildInfoJson.WriteInt(enc, "end", End);
        BuildInfoJson.WriteInt(enc, "code", Code);
        BuildInfoJson.WriteInt(enc, "category", (long)Category);
        BuildInfoJson.WriteString(enc, "messageKey", MessageKey);
        BuildInfoJson.WriteStrings(enc, "messageArgs", MessageArgs);
        BuildInfoJson.WriteArray(enc, "messageChain", MessageChain);
        BuildInfoJson.WriteArray(enc, "relatedInformation", RelatedInformation);
        BuildInfoJson.WriteBool(enc, "reportsUnnecessary", ReportsUnnecessary);
        BuildInfoJson.WriteBool(enc, "reportsDeprecated", ReportsDeprecated);
        BuildInfoJson.WriteBool(enc, "skippedOnNoEmit", SkippedOnNoEmit);
        if (RepopulateInfo != null)
        {
            enc.WriteToken(Token.String("repopulateInfo"));
            RepopulateInfo.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndObject);
    }
}

internal sealed class readableBuildInfoDiagnosticsOfFile : MarshalerTo
{
    internal string file = "";
    internal readableBuildInfoDiagnostic[] diagnostics;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.String(file));
        BuildInfoJson.WriteArrayValue(enc, diagnostics);
        enc.WriteToken(Token.EndArray);
    }
}

internal sealed class readableBuildInfoSemanticDiagnostic : MarshalerTo
{
    internal string file = ""; // File is not in changedSet and still doesnt have cached diagnostics
    internal readableBuildInfoDiagnosticsOfFile diagnostics; // Diagnostics for file

    public void MarshalJSONTo(Encoder enc)
    {
        if (file != "")
        {
            enc.WriteToken(Token.String(file));
            return;
        }
        diagnostics.MarshalJSONTo(enc);
    }
}

internal sealed class readableBuildInfoFilePendingEmit : MarshalerTo
{
    internal string file = "";
    internal string emitKind = "";
    internal BuildInfoFilePendingEmit original;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.String(file));
        enc.WriteToken(Token.String(emitKind));
        original.MarshalJSONTo(enc);
        enc.WriteToken(Token.EndArray);
    }
}

internal sealed class readableBuildInfoEmitSignature : MarshalerTo
{
    internal string File = "";
    internal string Signature = "";
    internal bool DiffersOnlyInDtsMap;
    internal bool DiffersInOptions;
    internal BuildInfoEmitSignature Original;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteString(enc, "file", File);
        BuildInfoJson.WriteString(enc, "signature", Signature);
        BuildInfoJson.WriteBool(enc, "differsOnlyInDtsMap", DiffersOnlyInDtsMap);
        BuildInfoJson.WriteBool(enc, "differsInOptions", DiffersInOptions);
        if (Original != null)
        {
            enc.WriteToken(Token.String("original"));
            Original.MarshalJSONTo(enc);
        }
        enc.WriteToken(Token.EndObject);
    }
}

internal sealed class readableBuildInfoResolvedRoot : MarshalerTo
{
    internal string Resolved = "";
    internal string Root = "";

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.String(Resolved));
        enc.WriteToken(Token.String(Root));
        enc.WriteToken(Token.EndArray);
    }
}
