// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/buildInfo.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go encodes these types with encoding/json/v2 struct tags (`omitzero`) and custom MarshalJSON/UnmarshalJSON methods;
// here every type implements MarshalerTo/UnmarshalerFrom by hand with the same field order and omission rules
// (a Go nil slice is a C# null array/list; an empty non-null one is still written).
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Json;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Token = TsSharp.Json.Token;

namespace TsSharp.Execute.Incremental;

/// <summary>
/// Go: <c>incremental.BuildInfoRoot</c>. buildInfoRoot is
/// - for incremental program buildinfo
///   - start and end of FileId for consecutive fileIds to be included as root
///   - start - single fileId that is root
/// - for non incremental program buildinfo
///   - string that is the root file name
/// </summary>
public sealed class BuildInfoRoot : MarshalerTo, UnmarshalerFrom
{
    public int Start; // BuildInfoFileId
    public int End; // BuildInfoFileId
    public string NonIncremental = ""; // BuildInfoPath: Root of a non incremental program

    public void MarshalJSONTo(Encoder enc)
    {
        if (Start != 0)
        {
            if (End != 0)
            {
                enc.WriteToken(Token.BeginArray);
                enc.WriteToken(Token.Int(Start));
                enc.WriteToken(Token.Int(End));
                enc.WriteToken(Token.EndArray);
            }
            else
            {
                enc.WriteToken(Token.Int(Start));
            }
        }
        else
        {
            enc.WriteToken(Token.String(NonIncremental));
        }
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        switch (dec.PeekKind())
        {
            case JsonKind.BeginArray:
                var ints = BuildInfoJson.ReadIntArray(dec);
                if (ints == null || ints.Length != 2)
                {
                    throw new JsonError("invalid BuildInfoRoot");
                }
                Start = ints[0];
                End = ints[1];
                return;
            case JsonKind.Number:
                Start = BuildInfoJson.ReadInt(dec);
                return;
            case JsonKind.String:
                NonIncremental = dec.ReadToken().String();
                return;
            default:
                throw new JsonError("invalid BuildInfoRoot");
        }
    }
}

/// <summary>Go: <c>incremental.buildInfoFileInfoNoSignature</c>.</summary>
internal sealed class buildInfoFileInfoNoSignature
{
    internal string Version = ""; // json:"version,omitzero"
    internal bool NoSignature; // json:"noSignature,omitzero"
    internal bool AffectsGlobalScope; // json:"affectsGlobalScope,omitzero"
    internal ModuleKind ImpliedNodeFormat; // json:"impliedNodeFormat,omitzero"

    internal void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteString(enc, "version", Version);
        BuildInfoJson.WriteBool(enc, "noSignature", NoSignature);
        BuildInfoJson.WriteBool(enc, "affectsGlobalScope", AffectsGlobalScope);
        BuildInfoJson.WriteInt(enc, "impliedNodeFormat", (long)ImpliedNodeFormat);
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>
/// Go: <c>incremental.buildInfoFileInfoWithSignature</c>. Signature is
///   - undefined if FileInfo.version === FileInfo.signature
///   - string actual signature
/// </summary>
internal sealed class buildInfoFileInfoWithSignature
{
    internal string Version = ""; // json:"version,omitzero"
    internal string Signature = ""; // json:"signature,omitzero"
    internal bool AffectsGlobalScope; // json:"affectsGlobalScope,omitzero"
    internal ModuleKind ImpliedNodeFormat; // json:"impliedNodeFormat,omitzero"

    internal void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteString(enc, "version", Version);
        BuildInfoJson.WriteString(enc, "signature", Signature);
        BuildInfoJson.WriteBool(enc, "affectsGlobalScope", AffectsGlobalScope);
        BuildInfoJson.WriteInt(enc, "impliedNodeFormat", (long)ImpliedNodeFormat);
        enc.WriteToken(Token.EndObject);
    }
}

/// <summary>Go: <c>incremental.BuildInfoFileInfo</c>.</summary>
public sealed class BuildInfoFileInfo : MarshalerTo, UnmarshalerFrom
{
    internal string signature = "";
    internal buildInfoFileInfoNoSignature noSignature;
    internal buildInfoFileInfoWithSignature fileInfo;

    internal static BuildInfoFileInfo newBuildInfoFileInfo(FileInfo fileInfo)
    {
        if (fileInfo.version == fileInfo.signature)
        {
            if (!fileInfo.affectsGlobalScope && fileInfo.impliedNodeFormat == ModuleKind.CommonJS)
            {
                return new BuildInfoFileInfo { signature = fileInfo.signature };
            }
        }
        else if (fileInfo.signature == "")
        {
            return new BuildInfoFileInfo
            {
                noSignature = new buildInfoFileInfoNoSignature
                {
                    Version = fileInfo.version,
                    NoSignature = true,
                    AffectsGlobalScope = fileInfo.affectsGlobalScope,
                    ImpliedNodeFormat = fileInfo.impliedNodeFormat,
                },
            };
        }
        return new BuildInfoFileInfo
        {
            fileInfo = new buildInfoFileInfoWithSignature
            {
                Version = fileInfo.version,
                Signature = fileInfo.signature == fileInfo.version ? "" : fileInfo.signature,
                AffectsGlobalScope = fileInfo.affectsGlobalScope,
                ImpliedNodeFormat = fileInfo.impliedNodeFormat,
            },
        };
    }

    public FileInfo GetFileInfo()
    {
        if (signature != "")
        {
            return new FileInfo
            {
                version = signature,
                signature = signature,
                impliedNodeFormat = ModuleKind.CommonJS,
            };
        }
        if (noSignature != null)
        {
            return new FileInfo
            {
                version = noSignature.Version,
                affectsGlobalScope = noSignature.AffectsGlobalScope,
                impliedNodeFormat = noSignature.ImpliedNodeFormat,
            };
        }
        return new FileInfo
        {
            version = fileInfo.Version,
            signature = fileInfo.Signature == "" ? fileInfo.Version : fileInfo.Signature,
            affectsGlobalScope = fileInfo.AffectsGlobalScope,
            impliedNodeFormat = fileInfo.ImpliedNodeFormat,
        };
    }

    public bool HasSignature() => signature != "";

    public void MarshalJSONTo(Encoder enc)
    {
        if (signature != "")
        {
            enc.WriteToken(Token.String(signature));
            return;
        }
        if (noSignature != null)
        {
            noSignature.MarshalJSONTo(enc);
            return;
        }
        if (fileInfo == null)
        {
            enc.WriteToken(Token.Null);
            return;
        }
        fileInfo.MarshalJSONTo(enc);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        if (dec.PeekKind() == JsonKind.String)
        {
            signature = dec.ReadToken().String();
            return;
        }
        if (dec.PeekKind() != JsonKind.BeginObject)
        {
            throw new JsonError("invalid BuildInfoFileInfo");
        }
        string version = "", sig = "";
        bool noSig = false, affectsGlobalScope = false;
        long impliedNodeFormat = 0;
        BuildInfoJson.ReadObject(dec, name =>
        {
            switch (name)
            {
                case "version":
                    version = BuildInfoJson.ReadString(dec);
                    return true;
                case "signature":
                    sig = BuildInfoJson.ReadString(dec);
                    return true;
                case "noSignature":
                    noSig = BuildInfoJson.ReadBool(dec);
                    return true;
                case "affectsGlobalScope":
                    affectsGlobalScope = BuildInfoJson.ReadBool(dec);
                    return true;
                case "impliedNodeFormat":
                    impliedNodeFormat = BuildInfoJson.ReadInt(dec);
                    return true;
            }
            return false;
        });
        if (noSig)
        {
            noSignature = new buildInfoFileInfoNoSignature
            {
                Version = version,
                NoSignature = true,
                AffectsGlobalScope = affectsGlobalScope,
                ImpliedNodeFormat = (ModuleKind)impliedNodeFormat,
            };
            return;
        }
        fileInfo = new buildInfoFileInfoWithSignature
        {
            Version = version,
            Signature = sig,
            AffectsGlobalScope = affectsGlobalScope,
            ImpliedNodeFormat = (ModuleKind)impliedNodeFormat,
        };
    }
}

/// <summary>Go: <c>incremental.BuildInfoReferenceMapEntry</c>.</summary>
public sealed class BuildInfoReferenceMapEntry : MarshalerTo, UnmarshalerFrom
{
    public int FileId;
    public int FileIdListId;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.Int(FileId));
        enc.WriteToken(Token.Int(FileIdListId));
        enc.WriteToken(Token.EndArray);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        var v = BuildInfoJson.ReadIntArray(dec);
        if (v == null || v.Length != 2)
        {
            throw new JsonError("invalid BuildInfoReferenceMapEntry");
        }
        FileId = v[0];
        FileIdListId = v[1];
    }
}

/// <summary>Go: <c>incremental.BuildInfoDiagnostic</c>.</summary>
public sealed class BuildInfoDiagnostic : MarshalerTo, UnmarshalerFrom
{
    // BuildInfoFileId if it is for a File thats other than its stored for
    public int File; // json:"file,omitzero"
    public bool NoFile; // json:"noFile,omitzero"
    public int Pos; // json:"pos,omitzero"
    public int End; // json:"end,omitzero"
    public int Code; // json:"code,omitzero"
    public Category Category; // json:"category,omitzero"
    public string Source = ""; // json:"source,omitzero"
    public string MessageText = ""; // json:"messageText,omitzero"
    public string MessageKey = ""; // json:"messageKey,omitzero"
    public string[] MessageArgs; // json:"messageArgs,omitzero"
    public BuildInfoDiagnostic[] MessageChain; // json:"messageChain,omitzero"
    public BuildInfoDiagnostic[] RelatedInformation; // json:"relatedInformation,omitzero"
    public bool ReportsUnnecessary; // json:"reportsUnnecessary,omitzero"
    public bool ReportsDeprecated; // json:"reportsDeprecated,omitzero"
    public bool SkippedOnNoEmit; // json:"skippedOnNoEmit,omitzero"
    public BuildInfoRepopulateInfo RepopulateInfo; // json:"repopulateInfo,omitzero"

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteInt(enc, "file", File);
        BuildInfoJson.WriteBool(enc, "noFile", NoFile);
        BuildInfoJson.WriteInt(enc, "pos", Pos);
        BuildInfoJson.WriteInt(enc, "end", End);
        BuildInfoJson.WriteInt(enc, "code", Code);
        BuildInfoJson.WriteInt(enc, "category", (long)Category);
        BuildInfoJson.WriteString(enc, "source", Source);
        BuildInfoJson.WriteString(enc, "messageText", MessageText);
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

    public void UnmarshalJSONFrom(Decoder dec)
    {
        BuildInfoJson.ReadObject(dec, name =>
        {
            switch (name)
            {
                case "file":
                    File = BuildInfoJson.ReadInt(dec);
                    return true;
                case "noFile":
                    NoFile = BuildInfoJson.ReadBool(dec);
                    return true;
                case "pos":
                    Pos = BuildInfoJson.ReadInt(dec);
                    return true;
                case "end":
                    End = BuildInfoJson.ReadInt(dec);
                    return true;
                case "code":
                    Code = BuildInfoJson.ReadInt(dec);
                    return true;
                case "category":
                    Category = (Category)BuildInfoJson.ReadInt(dec);
                    return true;
                case "source":
                    Source = BuildInfoJson.ReadString(dec);
                    return true;
                case "messageText":
                    MessageText = BuildInfoJson.ReadString(dec);
                    return true;
                case "messageKey":
                    MessageKey = BuildInfoJson.ReadString(dec);
                    return true;
                case "messageArgs":
                    MessageArgs = BuildInfoJson.ReadStringArray(dec);
                    return true;
                case "messageChain":
                    MessageChain = BuildInfoJson.ReadArray<BuildInfoDiagnostic>(dec);
                    return true;
                case "relatedInformation":
                    RelatedInformation = BuildInfoJson.ReadArray<BuildInfoDiagnostic>(dec);
                    return true;
                case "reportsUnnecessary":
                    ReportsUnnecessary = BuildInfoJson.ReadBool(dec);
                    return true;
                case "reportsDeprecated":
                    ReportsDeprecated = BuildInfoJson.ReadBool(dec);
                    return true;
                case "skippedOnNoEmit":
                    SkippedOnNoEmit = BuildInfoJson.ReadBool(dec);
                    return true;
                case "repopulateInfo":
                    RepopulateInfo = BuildInfoJson.ReadNullable<BuildInfoRepopulateInfo>(dec);
                    return true;
            }
            return false;
        });
    }
}

/// <summary>Go: <c>incremental.BuildInfoRepopulateInfo</c>.</summary>
public sealed class BuildInfoRepopulateInfo : MarshalerTo, UnmarshalerFrom
{
    public RepopulateDiagnosticKind Kind; // json:"kind"
    public string ModuleReference = ""; // json:"moduleReference,omitzero"
    public ModuleKind Mode; // json:"mode,omitzero"
    public string PackageName = ""; // json:"packageName,omitzero"

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        enc.WriteToken(Token.String("kind"));
        enc.WriteToken(Token.Int((long)Kind));
        BuildInfoJson.WriteString(enc, "moduleReference", ModuleReference);
        BuildInfoJson.WriteInt(enc, "mode", (long)Mode);
        BuildInfoJson.WriteString(enc, "packageName", PackageName);
        enc.WriteToken(Token.EndObject);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        BuildInfoJson.ReadObject(dec, name =>
        {
            switch (name)
            {
                case "kind":
                    Kind = (RepopulateDiagnosticKind)BuildInfoJson.ReadInt(dec);
                    return true;
                case "moduleReference":
                    ModuleReference = BuildInfoJson.ReadString(dec);
                    return true;
                case "mode":
                    Mode = (ModuleKind)BuildInfoJson.ReadInt(dec);
                    return true;
                case "packageName":
                    PackageName = BuildInfoJson.ReadString(dec);
                    return true;
            }
            return false;
        });
    }
}

/// <summary>Go: <c>incremental.BuildInfoDiagnosticsOfFile</c>.</summary>
public sealed class BuildInfoDiagnosticsOfFile : MarshalerTo, UnmarshalerFrom
{
    public int FileId;
    public BuildInfoDiagnostic[] Diagnostics;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.Int(FileId));
        BuildInfoJson.WriteArrayValue(enc, Diagnostics);
        enc.WriteToken(Token.EndArray);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        if (dec.ReadToken().Kind() != JsonKind.BeginArray)
        {
            throw new JsonError("invalid BuildInfoDiagnosticsOfFile");
        }
        FileId = BuildInfoJson.ReadInt(dec);
        Diagnostics = BuildInfoJson.ReadArray<BuildInfoDiagnostic>(dec);
        if (dec.ReadToken().Kind() != JsonKind.EndArray)
        {
            throw new JsonError("invalid BuildInfoDiagnosticsOfFile: expected 2 elements");
        }
    }
}

/// <summary>Go: <c>incremental.BuildInfoSemanticDiagnostic</c>.</summary>
public sealed class BuildInfoSemanticDiagnostic : MarshalerTo, UnmarshalerFrom
{
    public int FileId; // File is not in changedSet and still doesnt have cached diagnostics
    public BuildInfoDiagnosticsOfFile Diagnostics; // Diagnostics for file

    public void MarshalJSONTo(Encoder enc)
    {
        if (FileId != 0)
        {
            enc.WriteToken(Token.Int(FileId));
            return;
        }
        if (Diagnostics == null)
        {
            enc.WriteToken(Token.Null);
            return;
        }
        Diagnostics.MarshalJSONTo(enc);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        if (dec.PeekKind() == JsonKind.Number)
        {
            FileId = BuildInfoJson.ReadInt(dec);
            return;
        }
        Diagnostics = new BuildInfoDiagnosticsOfFile();
        Diagnostics.UnmarshalJSONFrom(dec);
    }
}

/// <summary>
/// Go: <c>incremental.BuildInfoFilePendingEmit</c>.
/// fileId if pending emit is same as what compilerOptions suggest
/// [fileId] if pending emit is only dts file emit
/// [fileId, emitKind] if any other type emit is pending
/// </summary>
public sealed class BuildInfoFilePendingEmit : MarshalerTo, UnmarshalerFrom
{
    public int FileId;
    public FileEmitKind EmitKind;

    public void MarshalJSONTo(Encoder enc)
    {
        if (EmitKind == 0)
        {
            enc.WriteToken(Token.Int(FileId));
            return;
        }
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.Int(FileId));
        if (EmitKind != FileEmitKind.Dts)
        {
            enc.WriteToken(Token.Int((long)EmitKind));
        }
        enc.WriteToken(Token.EndArray);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        if (dec.PeekKind() == JsonKind.Number)
        {
            FileId = BuildInfoJson.ReadInt(dec);
            return;
        }
        var intTuple = BuildInfoJson.ReadIntArray(dec);
        if (intTuple == null || intTuple.Length == 0)
        {
            throw new JsonError("invalid BuildInfoFilePendingEmit");
        }
        switch (intTuple.Length)
        {
            case 1:
                FileId = intTuple[0];
                EmitKind = FileEmitKind.Dts;
                return;
            case 2:
                FileId = intTuple[0];
                EmitKind = (FileEmitKind)intTuple[1];
                return;
            default:
                throw new JsonError("invalid BuildInfoFilePendingEmit: expected 1 or 2 integers");
        }
    }
}

/// <summary>
/// Go: <c>incremental.BuildInfoEmitSignature</c>.
/// [fileId, signature] if different from file's signature
/// fileId if file wasnt emitted
/// </summary>
public sealed class BuildInfoEmitSignature : MarshalerTo, UnmarshalerFrom
{
    public int FileId;
    public string Signature = ""; // Signature if it is different from file's Signature
    public bool DiffersOnlyInDtsMap; // true if signature is different only in dtsMap value
    public bool DiffersInOptions; // true if signature is different in options used to emit file

    internal bool noEmitSignature() => Signature == "" && !DiffersOnlyInDtsMap && !DiffersInOptions;

    internal emitSignature toEmitSignature(PathKey path, SyncMap<PathKey, emitSignature> emitSignatures)
    {
        string signature = "";
        string[] signatureWithDifferentOptions = null;
        if (DiffersOnlyInDtsMap)
        {
            var (info, _) = emitSignatures.Load(path);
            signatureWithDifferentOptions = [info.signature];
        }
        else if (DiffersInOptions)
        {
            signatureWithDifferentOptions = [Signature];
        }
        else
        {
            signature = Signature;
        }
        return new emitSignature
        {
            signature = signature,
            signatureWithDifferentOptions = signatureWithDifferentOptions,
        };
    }

    public void MarshalJSONTo(Encoder enc)
    {
        if (noEmitSignature())
        {
            enc.WriteToken(Token.Int(FileId));
            return;
        }
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.Int(FileId));
        if (DiffersOnlyInDtsMap)
        {
            enc.WriteToken(Token.BeginArray);
            enc.WriteToken(Token.EndArray);
        }
        else if (DiffersInOptions)
        {
            enc.WriteToken(Token.BeginArray);
            enc.WriteToken(Token.String(Signature));
            enc.WriteToken(Token.EndArray);
        }
        else
        {
            enc.WriteToken(Token.String(Signature));
        }
        enc.WriteToken(Token.EndArray);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        if (dec.PeekKind() == JsonKind.Number)
        {
            FileId = BuildInfoJson.ReadInt(dec);
            return;
        }
        if (dec.ReadToken().Kind() != JsonKind.BeginArray)
        {
            throw new JsonError("invalid BuildInfoEmitSignature");
        }
        FileId = BuildInfoJson.ReadInt(dec);
        if (dec.PeekKind() == JsonKind.String)
        {
            Signature = dec.ReadToken().String();
        }
        else
        {
            var signatureList = BuildInfoJson.ReadStringArray(dec) ?? [];
            switch (signatureList.Length)
            {
                case 0:
                    DiffersOnlyInDtsMap = true;
                    break;
                case 1:
                    Signature = signatureList[0];
                    DiffersInOptions = true;
                    break;
                default:
                    throw new JsonError("invalid signature in BuildInfoEmitSignature: expected string or []string with 0 or 1 element");
            }
        }
        if (dec.ReadToken().Kind() != JsonKind.EndArray)
        {
            throw new JsonError("invalid BuildInfoEmitSignature: expected 2 elements");
        }
    }
}

/// <summary>Go: <c>incremental.BuildInfoResolvedRoot</c>.</summary>
public sealed class BuildInfoResolvedRoot : MarshalerTo, UnmarshalerFrom
{
    public int Resolved;
    public int Root;

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginArray);
        enc.WriteToken(Token.Int(Resolved));
        enc.WriteToken(Token.Int(Root));
        enc.WriteToken(Token.EndArray);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        var v = BuildInfoJson.ReadIntArray(dec);
        if (v == null || v.Length != 2)
        {
            throw new JsonError("invalid BuildInfoResolvedRoot");
        }
        Resolved = v[0];
        Root = v[1];
    }
}

/// <summary>Go: <c>incremental.BuildInfoCompilerOptions</c> (embeds <c>collections.OrderedMap[string, any]</c>).</summary>
public sealed class BuildInfoCompilerOptions : MarshalerTo, UnmarshalerFrom
{
    public OrderedMap<string, object> OrderedMap = new();

    public void Set(string key, object value) => OrderedMap.Set(key, value);

    public void MarshalJSONTo(Encoder enc) => JsonUtil.MarshalOrderedMap(enc, OrderedMap);

    public void UnmarshalJSONFrom(Decoder dec)
    {
        var err = TsOptionsUtil.UnmarshalRawCompilerOptions(dec, OrderedMap);
        if (err != null)
        {
            throw err as JsonError ?? new JsonError(err.Message);
        }
    }
}

/// <summary>Go: <c>incremental.BuildInfo</c>.</summary>
public sealed class BuildInfo : MarshalerTo, UnmarshalerFrom
{
    public string Version = ""; // json:"version,omitzero"

    // Common between incremental and tsc -b buildinfo for non incremental programs
    public bool Errors; // json:"errors,omitzero"
    public bool CheckPending; // json:"checkPending,omitzero"
    public List<BuildInfoRoot> Root; // json:"root,omitzero"
    public string[] PackageJsons; // json:"packageJsons,omitzero"
    public string[] MissingPackageJsons; // json:"missingPackageJsons,omitzero"
    public string[] ContentMapperIdentities; // json:"contentMapperIdentities,omitzero"

    // IncrementalProgram info
    public List<string> FileNames; // json:"fileNames,omitzero"
    public BuildInfoFileInfo[] FileInfos; // json:"fileInfos,omitzero"
    public List<int[]> FileIdsList; // json:"fileIdsList,omitzero"
    public BuildInfoCompilerOptions Options; // json:"options,omitzero"
    public BuildInfoReferenceMapEntry[] ReferencedMap; // json:"referencedMap,omitzero"
    public List<BuildInfoSemanticDiagnostic> SemanticDiagnosticsPerFile; // json:"semanticDiagnosticsPerFile,omitzero"
    public BuildInfoDiagnosticsOfFile[] EmitDiagnosticsPerFile; // json:"emitDiagnosticsPerFile,omitzero"
    public int[] ChangeFileSet; // json:"changeFileSet,omitzero"
    public List<BuildInfoFilePendingEmit> AffectedFilesPendingEmit; // json:"affectedFilesPendingEmit,omitzero"
    public string LatestChangedDtsFile = ""; // json:"latestChangedDtsFile,omitzero" — Because this is only output file in the program, we dont need fileId to deduplicate name
    public List<BuildInfoEmitSignature> EmitSignatures; // json:"emitSignatures,omitzero"
    public List<BuildInfoResolvedRoot> ResolvedRoot; // json:"resolvedRoot,omitzero"

    // NonIncrementalProgram info
    public bool SemanticErrors; // json:"semanticErrors,omitzero"

    public void MarshalJSONTo(Encoder enc)
    {
        enc.WriteToken(Token.BeginObject);
        BuildInfoJson.WriteString(enc, "version", Version);
        BuildInfoJson.WriteBool(enc, "errors", Errors);
        BuildInfoJson.WriteBool(enc, "checkPending", CheckPending);
        BuildInfoJson.WriteArray(enc, "root", Root);
        BuildInfoJson.WriteStrings(enc, "packageJsons", PackageJsons);
        BuildInfoJson.WriteStrings(enc, "missingPackageJsons", MissingPackageJsons);
        BuildInfoJson.WriteStrings(enc, "contentMapperIdentities", ContentMapperIdentities);
        BuildInfoJson.WriteStrings(enc, "fileNames", FileNames);
        BuildInfoJson.WriteArray(enc, "fileInfos", FileInfos);
        if (FileIdsList != null)
        {
            enc.WriteToken(Token.String("fileIdsList"));
            enc.WriteToken(Token.BeginArray);
            foreach (var ids in FileIdsList)
            {
                BuildInfoJson.WriteIntArrayValue(enc, ids);
            }
            enc.WriteToken(Token.EndArray);
        }
        if (Options != null)
        {
            enc.WriteToken(Token.String("options"));
            Options.MarshalJSONTo(enc);
        }
        BuildInfoJson.WriteArray(enc, "referencedMap", ReferencedMap);
        BuildInfoJson.WriteArray(enc, "semanticDiagnosticsPerFile", SemanticDiagnosticsPerFile);
        BuildInfoJson.WriteArray(enc, "emitDiagnosticsPerFile", EmitDiagnosticsPerFile);
        if (ChangeFileSet != null)
        {
            enc.WriteToken(Token.String("changeFileSet"));
            BuildInfoJson.WriteIntArrayValue(enc, ChangeFileSet);
        }
        BuildInfoJson.WriteArray(enc, "affectedFilesPendingEmit", AffectedFilesPendingEmit);
        BuildInfoJson.WriteString(enc, "latestChangedDtsFile", LatestChangedDtsFile);
        BuildInfoJson.WriteArray(enc, "emitSignatures", EmitSignatures);
        BuildInfoJson.WriteArray(enc, "resolvedRoot", ResolvedRoot);
        BuildInfoJson.WriteBool(enc, "semanticErrors", SemanticErrors);
        enc.WriteToken(Token.EndObject);
    }

    public void UnmarshalJSONFrom(Decoder dec)
    {
        BuildInfoJson.ReadObject(dec, name =>
        {
            switch (name)
            {
                case "version":
                    Version = BuildInfoJson.ReadString(dec);
                    return true;
                case "errors":
                    Errors = BuildInfoJson.ReadBool(dec);
                    return true;
                case "checkPending":
                    CheckPending = BuildInfoJson.ReadBool(dec);
                    return true;
                case "root":
                    Root = BuildInfoJson.ReadList<BuildInfoRoot>(dec);
                    return true;
                case "packageJsons":
                    PackageJsons = BuildInfoJson.ReadStringArray(dec);
                    return true;
                case "missingPackageJsons":
                    MissingPackageJsons = BuildInfoJson.ReadStringArray(dec);
                    return true;
                case "contentMapperIdentities":
                    ContentMapperIdentities = BuildInfoJson.ReadStringArray(dec);
                    return true;
                case "fileNames":
                    var names = BuildInfoJson.ReadStringArray(dec);
                    FileNames = names == null ? null : [.. names];
                    return true;
                case "fileInfos":
                    FileInfos = BuildInfoJson.ReadArray<BuildInfoFileInfo>(dec);
                    return true;
                case "fileIdsList":
                    if (dec.PeekKind() == JsonKind.Null)
                    {
                        dec.ReadToken();
                        FileIdsList = null;
                        return true;
                    }
                    dec.ReadToken();
                    FileIdsList = [];
                    while (dec.PeekKind() != JsonKind.EndArray)
                    {
                        FileIdsList.Add(BuildInfoJson.ReadIntArray(dec));
                    }
                    dec.ReadToken();
                    return true;
                case "options":
                    if (dec.PeekKind() == JsonKind.Null)
                    {
                        dec.ReadToken();
                        Options = null;
                        return true;
                    }
                    Options = new BuildInfoCompilerOptions();
                    Options.UnmarshalJSONFrom(dec);
                    return true;
                case "referencedMap":
                    ReferencedMap = BuildInfoJson.ReadArray<BuildInfoReferenceMapEntry>(dec);
                    return true;
                case "semanticDiagnosticsPerFile":
                    SemanticDiagnosticsPerFile = BuildInfoJson.ReadList<BuildInfoSemanticDiagnostic>(dec);
                    return true;
                case "emitDiagnosticsPerFile":
                    EmitDiagnosticsPerFile = BuildInfoJson.ReadArray<BuildInfoDiagnosticsOfFile>(dec);
                    return true;
                case "changeFileSet":
                    ChangeFileSet = BuildInfoJson.ReadIntArray(dec);
                    return true;
                case "affectedFilesPendingEmit":
                    AffectedFilesPendingEmit = BuildInfoJson.ReadList<BuildInfoFilePendingEmit>(dec);
                    return true;
                case "latestChangedDtsFile":
                    LatestChangedDtsFile = BuildInfoJson.ReadString(dec);
                    return true;
                case "emitSignatures":
                    EmitSignatures = BuildInfoJson.ReadList<BuildInfoEmitSignature>(dec);
                    return true;
                case "resolvedRoot":
                    ResolvedRoot = BuildInfoJson.ReadList<BuildInfoResolvedRoot>(dec);
                    return true;
                case "semanticErrors":
                    SemanticErrors = BuildInfoJson.ReadBool(dec);
                    return true;
            }
            return false;
        });
    }

    public bool IsValidVersion() => Version == CoreUtil.Version();

    /// <summary>ContentMapperIdentitiesMatch reports whether the content mapper identities recorded in this build info
    /// match the given current identities (as produced by ContentMapperIdentities).</summary>
    public bool ContentMapperIdentitiesMatch(string[] current) => BuildInfoJson.SlicesEqual(ContentMapperIdentities, current);

    public bool IsIncremental() => FileNames != null && FileNames.Count != 0;

    internal string fileName(int fileId)
    {
        if (fileId < 1 || FileNames == null || fileId > FileNames.Count)
        {
            return "";
        }
        return FileNames[fileId - 1];
    }

    internal BuildInfoFileInfo fileInfo(int fileId)
    {
        if (fileId < 1 || FileInfos == null || fileId > FileInfos.Length)
        {
            return null;
        }
        return FileInfos[fileId - 1];
    }

    public CompilerOptions GetCompilerOptions(RootedDirectoryPath buildInfoDirectory)
    {
        var options = new CompilerOptions();
        if (Options == null)
        {
            return options;
        }
        foreach (var entry in Options.OrderedMap.Entries())
        {
            string option = entry.Key;
            object value = entry.Value;
            if (option == "pathsBasePath")
            {
                string path = TsOptionsUtil.ParseString(value);
                if (path != "" && !buildInfoDirectory.IsEmpty)
                {
                    options.PathsBasePath = buildInfoDirectory.ResolveDirectory(path);
                }
                continue;
            }
            var optionDeclaration = TsOptionsUtil.CommandLineCompilerOptionsMap.Get(option);
            if (buildInfoDirectory.IsEmpty && optionDeclaration != null)
            {
                var pathKind = optionDeclaration.PathKind;
                if (optionDeclaration.Kind == CommandLineOptionKind.List)
                {
                    var element = optionDeclaration.Elements();
                    if (element != null)
                    {
                        pathKind = element.PathKind;
                    }
                }
                if (pathKind.IsRooted())
                {
                    continue;
                }
            }
            if (!buildInfoDirectory.IsEmpty)
            {
                var (result, ok) = TsOptionsUtil.ConvertOptionToAbsolutePath(option, value, TsOptionsUtil.CommandLineCompilerOptionsMap, buildInfoDirectory);
                if (ok)
                {
                    TsOptionsUtil.ParseCompilerOptions(option, result, options);
                    continue;
                }
            }
            TsOptionsUtil.ParseCompilerOptions(option, value, options);
        }
        return options;
    }

    public bool IsEmitPending(ParsedCommandLine resolved, RootedDirectoryPath buildInfoDirectory)
    {
        // Some of the emit files like source map or dts etc are not yet done
        if (!resolved.CompilerOptions().NoEmit.IsTrue() || resolved.CompilerOptions().GetEmitDeclarations())
        {
            var pendingEmit = IncrementalUtil.getPendingEmitKindWithOptions(resolved.CompilerOptions(), GetCompilerOptions(buildInfoDirectory));
            if (resolved.CompilerOptions().NoEmit.IsTrue())
            {
                pendingEmit &= FileEmitKind.DtsErrors;
            }
            return pendingEmit != 0;
        }
        return false;
    }

    public IEnumerable<RootedFilePath> GetPackageJsons(RootedDirectoryPath buildInfoDirectory) =>
        IncrementalUtil.getBuildInfoFileNames(PackageJsons, buildInfoDirectory);

    public IEnumerable<RootedFilePath> GetMissingPackageJsons(RootedDirectoryPath buildInfoDirectory) =>
        IncrementalUtil.getBuildInfoFileNames(MissingPackageJsons, buildInfoDirectory);

    public BuildInfoRootInfoReader GetBuildInfoRootInfoReader(RootedDirectoryPath buildInfoDirectory, CaseSensitivity caseSensitivity)
    {
        int n = FileNames?.Count ?? 0;
        var resolvedRootFileInfos = new Dictionary<PathKey, BuildInfoFileInfo>(n);
        var resolvedRootFileNames = new Dictionary<PathKey, RootedFilePath>(n);
        var rootFileNames = new Dictionary<PathKey, RootedFilePath>(n);
        // Roots of the File
        var rootToResolved = CollectionsUtil.NewOrderedMapWithSizeHint<PathKey, PathKey>(n);
        var resolvedToRoot = new Dictionary<PathKey, PathKey>(ResolvedRoot?.Count ?? 0);
        RootedFilePath toFileName(string fileName) => TsPathUtil.ToRootedFilePath(fileName, buildInfoDirectory);

        // Create map from resolvedRoot to Root
        foreach (var resolved in ResolvedRoot ?? [])
        {
            var resolvedRoot = fileName(resolved.Resolved);
            var root = fileName(resolved.Root);
            if (resolvedRoot != "" && root != "")
            {
                var rootFileName = toFileName(root);
                var rootPath = caseSensitivity.PathKey(rootFileName.AsPath());
                resolvedToRoot[caseSensitivity.PathKey(toFileName(resolvedRoot).AsPath())] = rootPath;
                rootFileNames[rootPath] = rootFileName;
            }
        }

        void addRoot(string resolvedRoot, BuildInfoFileInfo fileInfo)
        {
            if (resolvedRoot == "")
            {
                return;
            }
            var resolvedRootFileName = toFileName(resolvedRoot);
            var resolvedRootPath = caseSensitivity.PathKey(resolvedRootFileName.AsPath());
            resolvedRootFileNames[resolvedRootPath] = resolvedRootFileName;
            if (resolvedToRoot.TryGetValue(resolvedRootPath, out var rootPath))
            {
                rootToResolved.Set(rootPath, resolvedRootPath);
            }
            else
            {
                rootToResolved.Set(resolvedRootPath, resolvedRootPath);
                rootFileNames[resolvedRootPath] = resolvedRootFileName;
            }
            if (fileInfo != null)
            {
                resolvedRootFileInfos[resolvedRootPath] = fileInfo;
            }
        }

        foreach (var root in Root ?? [])
        {
            if (root.NonIncremental != "")
            {
                addRoot(root.NonIncremental, null);
            }
            else if (root.End == 0)
            {
                addRoot(fileName(root.Start), fileInfo(root.Start));
            }
            else
            {
                for (int i = root.Start; i <= root.End; i++)
                {
                    addRoot(fileName(i), fileInfo(i));
                }
            }
        }

        return new BuildInfoRootInfoReader
        {
            resolvedRootFileInfos = resolvedRootFileInfos,
            resolvedRootFileNames = resolvedRootFileNames,
            rootFileNames = rootFileNames,
            rootToResolved = rootToResolved,
        };
    }
}

/// <summary>Go: <c>incremental.BuildInfoRootInfoReader</c>.</summary>
public sealed class BuildInfoRootInfoReader
{
    internal Dictionary<PathKey, BuildInfoFileInfo> resolvedRootFileInfos;
    internal Dictionary<PathKey, RootedFilePath> resolvedRootFileNames;
    internal Dictionary<PathKey, RootedFilePath> rootFileNames;
    internal OrderedMap<PathKey, PathKey> rootToResolved;

    public (BuildInfoFileInfo info, RootedFilePath fileName) GetBuildInfoFileInfo(PathKey inputFilePath)
    {
        if (resolvedRootFileInfos.TryGetValue(inputFilePath, out var info))
        {
            return (info, resolvedRootFileNames.GetValueOrDefault(inputFilePath));
        }
        var (resolved, ok) = rootToResolved.Get(inputFilePath);
        if (ok)
        {
            return (resolvedRootFileInfos.GetValueOrDefault(resolved), resolvedRootFileNames.GetValueOrDefault(resolved));
        }
        return (null, default);
    }

    public IEnumerable<PathKey> Roots()
    {
        foreach (var key in rootToResolved.Keys())
        {
            yield return key;
        }
    }

    public bool HasRoot(PathKey path) => rootToResolved.Has(path);

    public RootedFilePath RootFileName(PathKey path)
    {
        if (!rootFileNames.TryGetValue(path, out var fileName))
        {
            throw new InvalidOperationException("root file name not found");
        }
        return fileName;
    }
}

public static partial class IncrementalUtil
{
    /// <summary>ContentMapperIdentities returns the project's sorted mapper transform identities. A null project means
    /// the compiler host has no configured content mappers.</summary>
    public static (string[] identities, Exception err) ContentMapperIdentities(Project project)
    {
        if (project == null)
        {
            return (null, null);
        }
        return project.Identities();
    }

    public static bool IsBuildInfoFileNameDefaultLibrary(string fileName) =>
        !TsPathUtil.PathIsRelative(fileName) && !TsPathUtil.PathIsAbsolute(fileName);

    public static RootedFilePath ResolveBuildInfoFileName(string fileName, RootedDirectoryPath buildInfoDirectory, RootedDirectoryPath defaultLibraryPath)
    {
        if (IsBuildInfoFileNameDefaultLibrary(fileName))
        {
            return defaultLibraryPath.ResolveFile(fileName);
        }
        return TsPathUtil.ToRootedFilePath(fileName, buildInfoDirectory);
    }

    internal static IEnumerable<RootedFilePath> getBuildInfoFileNames(string[] paths, RootedDirectoryPath buildInfoDirectory)
    {
        foreach (var path in paths ?? [])
        {
            yield return buildInfoDirectory.ResolveFile(path);
        }
    }
}

/// <summary>Hand-written encoding/json/v2 helpers for the build info types (omitzero fields, tuples, unions).</summary>
public static class BuildInfoJson
{
    public static void WriteString(Encoder enc, string name, string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            enc.WriteToken(Token.String(name));
            enc.WriteToken(Token.String(value));
        }
    }

    public static void WriteBool(Encoder enc, string name, bool value)
    {
        if (value)
        {
            enc.WriteToken(Token.String(name));
            enc.WriteToken(Token.True);
        }
    }

    public static void WriteInt(Encoder enc, string name, long value)
    {
        if (value != 0)
        {
            enc.WriteToken(Token.String(name));
            enc.WriteToken(Token.Int(value));
        }
    }

    public static void WriteStrings(Encoder enc, string name, IReadOnlyList<string> values)
    {
        if (values != null)
        {
            enc.WriteToken(Token.String(name));
            enc.WriteToken(Token.BeginArray);
            foreach (var v in values)
            {
                enc.WriteToken(Token.String(v));
            }
            enc.WriteToken(Token.EndArray);
        }
    }

    public static void WriteArray<T>(Encoder enc, string name, IReadOnlyList<T> values) where T : MarshalerTo
    {
        if (values != null)
        {
            enc.WriteToken(Token.String(name));
            WriteArrayValue(enc, values);
        }
    }

    public static void WriteArrayValue<T>(Encoder enc, IReadOnlyList<T> values) where T : MarshalerTo
    {
        enc.WriteToken(Token.BeginArray);
        foreach (var v in values ?? [])
        {
            if (v == null)
            {
                enc.WriteToken(Token.Null);
            }
            else
            {
                v.MarshalJSONTo(enc);
            }
        }
        enc.WriteToken(Token.EndArray);
    }

    public static void WriteIntArrayValue(Encoder enc, IReadOnlyList<int> values)
    {
        enc.WriteToken(Token.BeginArray);
        foreach (var v in values ?? [])
        {
            enc.WriteToken(Token.Int(v));
        }
        enc.WriteToken(Token.EndArray);
    }

    /// <summary>Reads an object, calling <paramref name="field"/> for every member name; unknown members (false) are skipped.</summary>
    public static void ReadObject(Decoder dec, Func<string, bool> field)
    {
        var t = dec.ReadToken();
        if (t.Kind() == JsonKind.Null)
        {
            return;
        }
        if (t.Kind() != JsonKind.BeginObject)
        {
            throw new JsonError("json: cannot unmarshal into object");
        }
        while (dec.PeekKind() != JsonKind.EndObject)
        {
            string name = dec.ReadToken().String();
            if (!field(name))
            {
                dec.SkipValue();
            }
        }
        dec.ReadToken();
    }

    public static string ReadString(Decoder dec)
    {
        var t = dec.ReadToken();
        return t.Kind() switch
        {
            JsonKind.Null => "",
            JsonKind.String => t.String(),
            _ => throw new JsonError("json: cannot unmarshal into string"),
        };
    }

    public static bool ReadBool(Decoder dec)
    {
        var t = dec.ReadToken();
        return t.Kind() switch
        {
            JsonKind.Null => false,
            JsonKind.True => true,
            JsonKind.False => false,
            _ => throw new JsonError("json: cannot unmarshal into bool"),
        };
    }

    public static int ReadInt(Decoder dec)
    {
        var t = dec.ReadToken();
        return t.Kind() switch
        {
            JsonKind.Null => 0,
            JsonKind.Number => (int)t.Float(),
            _ => throw new JsonError("json: cannot unmarshal into int"),
        };
    }

    public static int[] ReadIntArray(Decoder dec)
    {
        var t = dec.ReadToken();
        if (t.Kind() == JsonKind.Null)
        {
            return null;
        }
        if (t.Kind() != JsonKind.BeginArray)
        {
            throw new JsonError("json: cannot unmarshal into []int");
        }
        var list = new List<int>();
        while (dec.PeekKind() != JsonKind.EndArray)
        {
            list.Add(ReadInt(dec));
        }
        dec.ReadToken();
        return [.. list];
    }

    public static string[] ReadStringArray(Decoder dec)
    {
        var t = dec.ReadToken();
        if (t.Kind() == JsonKind.Null)
        {
            return null;
        }
        if (t.Kind() != JsonKind.BeginArray)
        {
            throw new JsonError("json: cannot unmarshal into []string");
        }
        var list = new List<string>();
        while (dec.PeekKind() != JsonKind.EndArray)
        {
            list.Add(ReadString(dec));
        }
        dec.ReadToken();
        return [.. list];
    }

    public static T ReadNullable<T>(Decoder dec) where T : UnmarshalerFrom, new()
    {
        if (dec.PeekKind() == JsonKind.Null)
        {
            dec.ReadToken();
            return default;
        }
        var v = new T();
        v.UnmarshalJSONFrom(dec);
        return v;
    }

    public static List<T> ReadList<T>(Decoder dec) where T : UnmarshalerFrom, new()
    {
        var t = dec.ReadToken();
        if (t.Kind() == JsonKind.Null)
        {
            return null;
        }
        if (t.Kind() != JsonKind.BeginArray)
        {
            throw new JsonError("json: cannot unmarshal into slice");
        }
        var list = new List<T>();
        while (dec.PeekKind() != JsonKind.EndArray)
        {
            list.Add(ReadNullable<T>(dec));
        }
        dec.ReadToken();
        return list;
    }

    public static T[] ReadArray<T>(Decoder dec) where T : UnmarshalerFrom, new()
    {
        var list = ReadList<T>(dec);
        return list == null ? null : [.. list];
    }

    /// <summary>Go: <c>slices.Equal</c> (nil and empty are equal).</summary>
    public static bool SlicesEqual(string[] a, string[] b)
    {
        int la = a?.Length ?? 0, lb = b?.Length ?? 0;
        if (la != lb)
        {
            return false;
        }
        for (int i = 0; i < la; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }
}
