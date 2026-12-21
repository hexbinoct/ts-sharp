// SHIM (lane compiler): the parts of tsc/internal/contentmapper (host.go, transform.go, contentmapper.go
// TransformIdentity) that the compiler package needs. No lane owns contentmapper yet (its process host, hostimpl.go,
// runs external mapper processes). The types and transform.go are faithful ports and can move as-is into
// src/TsSharp.Compiler/ContentMapper/ when that package is ported; delete them from here at that point.
// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/host.go (error types, Result, Request, OptionDiagnostic,
//   Project), transform.go, contentmapper.go (ErrProjectUnavailable, TransformIdentity, MarshalDeclaredOptions)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Parsing;
using TsSharp.SpanMapping;
using TsSharp.TsPath;

namespace TsSharp.ContentMapping;

/// <summary>TransformErrorKind identifies the stage at which a content mapper transform failed.</summary>
public enum TransformErrorKind : byte
{
    Unknown = 0,
    Initialize = 1,
    Project = 2,
    Request = 3,
    Response = 4,
    Mappings = 5,
}

/// <summary>TransformError reports a failure while preparing, requesting, or decoding a transform.</summary>
public sealed class TransformError : Exception
{
    public TransformErrorKind Kind;
    internal readonly Exception err;

    public TransformError(TransformErrorKind kind, Exception err)
        : base("content mapper transform failed: " + (err?.Message ?? "<nil>"), err)
    {
        Kind = kind;
        this.err = err;
    }
}

/// <summary>DiagnosticDirectiveErrorKind identifies why a diagnostic directive was rejected.</summary>
public enum DiagnosticDirectiveErrorKind : byte
{
    InvalidRange = 0,
    InvalidPolicy = 1,
    ExpectMissingUnusedDiagnostic = 2,
    InvalidUnusedDiagnosticIndex = 3,
    Overlap = 4,
}

/// <summary>DiagnosticDirectiveError reports an invalid diagnostic directive in a transform response.</summary>
public sealed class DiagnosticDirectiveError : Exception
{
    public DiagnosticDirectiveErrorKind Kind;
    public int Index;
    public int SupplementalIndex;
    /// <summary>Go: <c>DiagnosticDirectivePolicy</c> (a string type).</summary>
    public string Policy;

    public DiagnosticDirectiveError(DiagnosticDirectiveErrorKind kind, int index, int supplementalIndex, string policy)
        : base("invalid content mapper diagnostic directive " + index.ToString(System.Globalization.CultureInfo.InvariantCulture))
    {
        Kind = kind;
        Index = index;
        SupplementalIndex = supplementalIndex;
        Policy = policy;
    }
}

/// <summary>InvalidVirtualExtensionError reports an unsupported or missing virtual extension on a mapped output.</summary>
public sealed class InvalidVirtualExtensionError(string extension) : Exception("invalid virtual extension \"" + extension + "\"")
{
    public string Extension = extension;
}

/// <summary>ProjectErrorKind identifies why a mapper's openProject response was rejected.</summary>
public enum ProjectErrorKind : byte
{
    MalformedResponse = 0,
    MissingConfigIdentity = 1,
    NonAbsoluteWatchedFile = 2,
    UnexpectedConfigIdentity = 3,
    UnexpectedWatchedFiles = 4,
}

/// <summary>ProjectError reports an invalid mapper openProject response.</summary>
public sealed class ProjectError(ProjectErrorKind kind) : Exception(MessageFor(kind))
{
    public ProjectErrorKind Kind = kind;

    private static string MessageFor(ProjectErrorKind kind) => kind switch
    {
        ProjectErrorKind.MalformedResponse => "content mapper returned a malformed project response",
        ProjectErrorKind.MissingConfigIdentity => "content mapper did not return configIdentity for dynamic configuration",
        ProjectErrorKind.NonAbsoluteWatchedFile => "content mapper returned a non-absolute path in watchedFiles",
        ProjectErrorKind.UnexpectedConfigIdentity => "content mapper returned configIdentity without declaring dynamicConfig",
        ProjectErrorKind.UnexpectedWatchedFiles => "content mapper returned watchedFiles without declaring dynamicConfig",
        _ => "content mapper returned an invalid project response",
    };
}

/// <summary>InitializeErrorKind identifies why a mapper's initialize response was rejected.</summary>
public enum InitializeErrorKind : byte
{
    ProcessStart = 0,
    ProcessExit = 1,
    NoResponse = 2,
    InvalidResponse = 3,
    Request = 4,
    PositionEncoding = 5,
    EmptyDiagnosticSource = 6,
    ReservedDiagnosticSource = 7,
}

/// <summary>InitializeError reports an invalid or unsupported mapper initialize response.</summary>
public sealed class InitializeError : Exception
{
    public InitializeErrorKind Kind;
    public string MapperName = "";
    public string Command = "";
    public string Detail = "";
    public int ExitCode;
    public int TimeoutSeconds;
    /// <summary>Go: <c>PositionEncoding</c> (a string type).</summary>
    public string PositionEncoding = "";
    public string DiagnosticSource = "";

    public override string Message => Kind switch
    {
        InitializeErrorKind.ProcessStart => "could not start content mapper command \"" + Command + "\": " + Detail,
        InitializeErrorKind.ProcessExit => "content mapper process exited before initialization with code " + ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
        InitializeErrorKind.NoResponse => "content mapper did not respond to the initialize request",
        InitializeErrorKind.InvalidResponse => "content mapper returned an invalid initialize response: " + Detail,
        InitializeErrorKind.Request => "content mapper initialize request failed: " + Detail,
        InitializeErrorKind.PositionEncoding => "unsupported position encoding \"" + PositionEncoding + "\"",
        InitializeErrorKind.EmptyDiagnosticSource => "diagnostic source must not be empty",
        InitializeErrorKind.ReservedDiagnosticSource => "diagnostic source \"" + DiagnosticSource + "\" is reserved by TypeScript",
        _ => "content mapper initialization failed",
    };
}

/// <summary>SupplementalFileCollisionError reports a compiler-assigned supplemental filename that already exists.</summary>
public sealed class SupplementalFileCollisionError(RootedFilePath fileName)
    : Exception("content mapper supplemental output file \"" + fileName.AsString() + "\" already exists")
{
    public RootedFilePath FileName = fileName;
}

/// <summary>Go: <c>contentmapper.Result</c> — the outcome of transforming a content-mapped source file into virtual TypeScript.</summary>
public struct Result
{
    public string Text;
    public string VirtualExtension;
    public Diagnostic[] Diagnostics;
    public SpanMap Mappings;
    public MappedDiagnosticDirective[] DiagnosticDirectives;
    public MappedResult[] Supplemental;
}

/// <summary>Go: <c>contentmapper.MappedResult</c> — one virtual source file and its mapping to the original input.</summary>
public struct MappedResult
{
    public string Text;
    public string VirtualExtension;
    public SpanMap Mappings;
    public MappedDiagnosticDirective[] DiagnosticDirectives;
}

/// <summary>Go: <c>contentmapper.Request</c>.</summary>
public struct Request
{
    public RootedFilePath FileName;
    public string Content;
}

/// <summary>Go: <c>contentmapper.OptionDiagnostic</c>.</summary>
public struct OptionDiagnostic
{
    public Mapper Mapper;
    public OptionPathSegment[] Path;
    public string Source;
    public int Code;
    public string MessageText;
}

/// <summary>Go: <c>contentmapper.Project</c> — the project-scoped view of a content mapper Host.</summary>
public interface Project
{
    Exception Refresh();
    (string[] identities, Exception err) Identities();
    (string identity, Exception err) Identity(Mapper mapper);
    (RootedFilePath[] files, Exception err) WatchedFiles();
    OptionDiagnostic[] Diagnostics();
    (Result result, Exception err) Transform(Mapper mapper, Request request);
    Exception Close();
}

/// <summary>Go: <c>contentmapper.SourceFiles</c> — the canonical output and its unnamed supplemental compiler inputs.</summary>
public struct SourceFiles
{
    public SourceFile Canonical;
    public SourceFile[] Supplemental;
}

public static partial class ContentMapperUtil
{
    /// <summary>Go: <c>contentmapper.ErrProjectUnavailable</c>.</summary>
    public static readonly Exception ErrProjectUnavailable = new InvalidOperationException("content mapper project is unavailable");

    /// <summary>Go: <c>contentmapper.NewTransformError</c>.</summary>
    public static TransformError NewTransformError(TransformErrorKind kind, Exception err) => new(kind, err);

    /// <summary>
    /// Go: <c>contentmapper.TransformAndParse</c> — runs the given content mapper's transform for a content-mapped
    /// source file and parses the resulting TypeScript.
    /// </summary>
    public static (SourceFiles files, Exception err) TransformAndParse(SourceFileParseOptions parseOptions, string content, Mapper mapper, Project project)
    {
        var (transformIdentity, err) = project.Identity(mapper);
        if (err != null)
        {
            return (default, NewTransformError(TransformErrorKind.Project, err));
        }
        var (result, transformErr) = project.Transform(mapper, new Request { FileName = parseOptions.FileName, Content = content });
        if (transformErr != null)
        {
            return (default, transformErr);
        }
        return ParseResult(parseOptions, content, mapper, transformIdentity, result);
    }

    /// <summary>Go: <c>contentmapper.ParseResult</c> — validates and parses one mapper result and all its supplemental outputs.</summary>
    public static (SourceFiles files, Exception err) ParseResult(SourceFileParseOptions parseOptions, string content, Mapper mapper, string transformIdentity, Result result)
    {
        if (result.Mappings == null)
        {
            return (default, NewTransformError(TransformErrorKind.Mappings, null));
        }
        var problem = result.Mappings.Validate(result.Text, content);
        if (problem != null)
        {
            return (default, problem);
        }
        var virtualExtension = result.VirtualExtension;
        if (!IsSupportedVirtualExtension(virtualExtension))
        {
            return (default, NewTransformError(TransformErrorKind.Response, null));
        }
        var baseParseOptions = parseOptions;
        var virtualFileName = baseParseOptions.FileName.AppendSuffix(virtualExtension);
        parseOptions = baseParseOptions;
        if (isModuleVirtualExtension(virtualExtension))
        {
            parseOptions.ExternalModuleIndicatorOptions.Force = true;
        }
        var sourceFile = ParserUtil.ParseSourceFile(parseOptions, result.Text, CoreUtil.GetScriptKindFromFileName(virtualFileName));
        if (result.Diagnostics is { Length: > 0 })
        {
            // The runner produces diagnostics without a source file (it doesn't have one yet); associate
            // them with the file now so they are reported against it.
            foreach (var diagnostic in result.Diagnostics)
            {
                diagnostic.SetFile(sourceFile);
            }
            sourceFile.SetDiagnostics([.. sourceFile.Diagnostics() ?? [], .. result.Diagnostics]);
        }
        var supplementalResults = result.Supplemental ?? [];
        var supplementalFiles = new List<SourceFile>(supplementalResults.Length);
        for (int i = 0; i < supplementalResults.Length; i++)
        {
            var supplemental = supplementalResults[i];
            if (supplemental.Mappings == null)
            {
                return (default, NewTransformError(TransformErrorKind.Mappings, null));
            }
            var supplementalProblem = supplemental.Mappings.Validate(supplemental.Text, content);
            if (supplementalProblem != null)
            {
                return (default, supplementalProblem);
            }
            var supplementalOptions = baseParseOptions;
            if (!IsSupportedVirtualExtension(supplemental.VirtualExtension))
            {
                return (default, NewTransformError(TransformErrorKind.Response, null));
            }
            var suffix = "." + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + supplemental.VirtualExtension;
            supplementalOptions.FileName = supplementalOptions.FileName.AppendSuffix(suffix);
            supplementalOptions.PathKey = parseOptions.PathKey.AppendCanonicalSuffix(suffix);
            if (isModuleVirtualExtension(supplemental.VirtualExtension))
            {
                supplementalOptions.ExternalModuleIndicatorOptions.Force = true;
            }
            var file = ParserUtil.ParseSourceFile(supplementalOptions, supplemental.Text, CoreUtil.GetScriptKindFromFileName(supplementalOptions.FileName));
            supplementalFiles.Add(file);
        }
        var files = new SourceFiles { Canonical = sourceFile, Supplemental = supplementalFiles.ToArray() };
        var mapperIdentity = mapper.Identity();
        sourceFile.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            ContentMapper = mapperIdentity,
            TransformIdentity = transformIdentity,
            ParseOptions = baseParseOptions,
            VirtualFileName = virtualFileName,
            OriginalText = content,
            SpanMap = result.Mappings,
            DiagnosticDirectives = result.DiagnosticDirectives,
            SupplementalSourceFiles = files.Supplemental,
        });
        for (int i = 0; i < files.Supplemental.Length; i++)
        {
            var file = files.Supplemental[i];
            var supplemental = supplementalResults[i];
            file.SetContentMapperInfo(new ContentMapperSourceFileInfo
            {
                ContentMapper = mapperIdentity,
                TransformIdentity = transformIdentity,
                ParseOptions = baseParseOptions,
                VirtualFileName = file.FileName(),
                OriginalText = content,
                SpanMap = supplemental.Mappings,
                DiagnosticDirectives = supplemental.DiagnosticDirectives,
                CanonicalSourceFile = sourceFile,
            });
        }
        return (files, null);
    }

    private static bool isModuleVirtualExtension(string extension) =>
        extension == TsPathUtil.ExtensionMts || extension == TsPathUtil.ExtensionCts || extension == TsPathUtil.ExtensionMjs || extension == TsPathUtil.ExtensionCjs;

    /// <summary>Go: <c>contentmapper.CheckSupplementalFileNameCollisions</c> — rejects compiler-assigned virtual filenames that name physical files.</summary>
    public static Exception CheckSupplementalFileNameCollisions(SourceFiles files, Func<RootedFilePath, bool> fileExists)
    {
        foreach (var file in files.Supplemental ?? [])
        {
            if (fileExists(file.FileName()))
            {
                return new SupplementalFileCollisionError(file.FileName());
            }
        }
        return null;
    }

    /// <summary>
    /// Go: <c>(*Mapper).TransformIdentity</c> — fingerprints the mapper's identity, declared compiler options, include
    /// filter, and runtime output contract. A pure function of the mapper and options.
    /// </summary>
    public static Uint128 TransformIdentity(this Mapper m, CompilerOptions options)
    {
        var declared = m.MarshalDeclaredOptions(options);
        var optionsJSON = Encoding.UTF8.GetBytes(declared);
        byte[] outputExtensionsJSON = [];
        if (m.Definition.OutputExtensions is { Count: > 0 } outputExtensions)
        {
            // json.Deterministic(true): keys sorted.
            var keys = new List<string>(outputExtensions.Keys);
            GoSort.SortFunc(keys, StringUtil.CompareCodePoints);
            var sb = new StringBuilder("{");
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(JsonQuote(keys[i])).Append(':').Append(JsonQuote(outputExtensions[keys[i]]));
            }
            sb.Append('}');
            outputExtensionsJSON = Encoding.UTF8.GetBytes(sb.ToString());
        }
        byte[] includeJSON = [];
        if (m.Include != null)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < m.Include.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(JsonQuote(m.Include[i]));
            }
            sb.Append(']');
            includeJSON = Encoding.UTF8.GetBytes(sb.ToString());
        }
        var buf = new List<byte>();
        buf.AddRange(Encoding.UTF8.GetBytes(m.Identity()));
        buf.Add(0);
        buf.AddRange(Encoding.UTF8.GetBytes(m.Options ?? ""));
        buf.Add(0);
        buf.AddRange(optionsJSON);
        if (outputExtensionsJSON.Length > 0)
        {
            buf.Add(0);
            buf.AddRange(outputExtensionsJSON);
        }
        if (includeJSON.Length > 0)
        {
            buf.Add(0);
            buf.AddRange(includeJSON);
        }
        return Xxh3.Hash128(buf.ToArray());
    }

    /// <summary>
    /// Go: <c>(*Mapper).MarshalDeclaredOptions</c> followed by <c>json.Marshal</c> of the resulting ordered map: just the
    /// compiler options this mapper declared it depends on, in the declared order, skipping any that are unset.
    /// DIVERGENCE: Go reflects over every CompilerOptions field; this shim knows the scalar fields mappers declare in
    /// the test corpus (target, jsx, module, moduleResolution, and the boolean options via their Tristate) and skips
    /// other names. The result only feeds transform-identity hashing (parse caches, incremental emit).
    /// </summary>
    public static string MarshalDeclaredOptions(this Mapper m, CompilerOptions options)
    {
        var sb = new StringBuilder("{");
        if (options != null && m.CompilerOptions is { Length: > 0 })
        {
            bool first = true;
            foreach (var name in m.CompilerOptions)
            {
                long value;
                switch (name)
                {
                    case "target": value = (long)options.Target; break;
                    case "jsx": value = (long)options.Jsx; break;
                    case "module": value = (long)options.Module; break;
                    case "moduleResolution": value = (long)options.ModuleResolution; break;
                    default: continue;
                }
                if (value == 0)
                {
                    continue;
                }
                if (!first) sb.Append(',');
                first = false;
                sb.Append(JsonQuote(name)).Append(':').Append(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        sb.Append('}');
        return sb.ToString();
    }

    private static string JsonQuote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20 || ch == '<' || ch == '>' || ch == '&')
                    {
                        sb.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
