// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/host.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go error types are Exceptions (returned as values, never thrown); Go's Unwrap is the InnerException. Go's
// time.Duration is kept as long nanoseconds.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Localization;
using TsSharp.Semver;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Locale = TsSharp.Localization.Locale;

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
        : base("content mapper transform failed: " + GoErrors.Error(err), err)
    {
        Kind = kind;
        this.err = err;
    }

    /// <summary>Go: <c>(*TransformError).Unwrap</c>.</summary>
    public Exception Unwrap() => err;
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
    public DiagnosticDirectivePolicy Policy;

    public DiagnosticDirectiveError(DiagnosticDirectiveErrorKind kind, int index, int supplementalIndex, DiagnosticDirectivePolicy policy = default)
    {
        Kind = kind;
        Index = index;
        SupplementalIndex = supplementalIndex;
        Policy = policy;
    }

    public override string Message => "invalid content mapper diagnostic directive " + Index.ToString(CultureInfo.InvariantCulture);
}

/// <summary>InvalidVirtualExtensionError reports an unsupported or missing virtual extension on a mapped output.</summary>
public sealed class InvalidVirtualExtensionError(string extension) : Exception("invalid virtual extension " + SemverUtil.GoQuote(extension))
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
public sealed class ProjectError(ProjectErrorKind kind) : Exception
{
    public ProjectErrorKind Kind = kind;

    public override string Message => Kind switch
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
    /// <summary>Go: <c>PositionEncoding</c> (a string type; see <see cref="ContentMapperUtil.PositionEncodingUTF8"/>).</summary>
    public string PositionEncoding = "";
    public string DiagnosticSource = "";

    public override string Message => Kind switch
    {
        InitializeErrorKind.ProcessStart => "could not start content mapper command " + SemverUtil.GoQuote(Command) + ": " + Detail,
        InitializeErrorKind.ProcessExit => "content mapper process exited before initialization with code " + ExitCode.ToString(CultureInfo.InvariantCulture),
        InitializeErrorKind.NoResponse => "content mapper did not respond to the initialize request",
        InitializeErrorKind.InvalidResponse => "content mapper returned an invalid initialize response: " + Detail,
        InitializeErrorKind.Request => "content mapper initialize request failed: " + Detail,
        InitializeErrorKind.PositionEncoding => "unsupported position encoding " + SemverUtil.GoQuote(PositionEncoding),
        InitializeErrorKind.EmptyDiagnosticSource => "diagnostic source must not be empty",
        InitializeErrorKind.ReservedDiagnosticSource => "diagnostic source " + SemverUtil.GoQuote(DiagnosticSource) + " is reserved by TypeScript",
        _ => "content mapper initialization failed",
    };
}

/// <summary>SupplementalFileCollisionError reports a compiler-assigned supplemental filename that already exists.</summary>
public sealed class SupplementalFileCollisionError(RootedFilePath fileName)
    : Exception("content mapper supplemental output file " + SemverUtil.GoQuote(fileName.AsString()) + " already exists")
{
    public RootedFilePath FileName = fileName;
}

/// <summary>Result is the outcome of transforming a content-mapped source file into virtual TypeScript.</summary>
public struct Result
{
    /// <summary>Text is the virtual TypeScript source text that is parsed into the program.</summary>
    public string Text;
    /// <summary>
    /// VirtualExtension determines how Text is parsed. Its module format must match the declaration output determined by
    /// OutputExtensions and the declaration's package.json scope.
    /// </summary>
    public string VirtualExtension;
    /// <summary>Diagnostics are syntax errors in the original content.</summary>
    public Ast.Diagnostic[] Diagnostics;
    /// <summary>
    /// Mappings maps positions in Text back to the original content, so that diagnostics the compiler produces against
    /// the virtual text can be reported at their original locations. A successful transform must return a non-nil map;
    /// an empty map describes fully synthesized output.
    /// </summary>
    public SpanMap Mappings;
    /// <summary>DiagnosticDirectives control TypeScript diagnostics produced in virtual ranges.</summary>
    public Ast.MappedDiagnosticDirective[] DiagnosticDirectives;
    /// <summary>Supplemental contains additional unnamed outputs associated with the canonical result.</summary>
    public MappedResult[] Supplemental;
}

/// <summary>MappedResult is one virtual source file and its mapping to the original input.</summary>
public struct MappedResult
{
    public string Text;
    public string VirtualExtension;
    public SpanMap Mappings;
    public Ast.MappedDiagnosticDirective[] DiagnosticDirectives;
}

/// <summary>Request carries the inputs for transforming one content-mapped source file.</summary>
public struct Request
{
    /// <summary>FileName is the content-mapped source file being transformed.</summary>
    public RootedFilePath FileName;
    /// <summary>Content is the content-mapped source file's text.</summary>
    public string Content;
}

/// <summary>ProjectSpec describes the project configuration visible to its content mappers.</summary>
public struct ProjectSpec
{
    /// <summary>ConfigFileName is the absolute project configuration file name, or empty for a project without one.</summary>
    public RootedFilePath ConfigFileName;
    /// <summary>Mappers are the resolved content mapper entries configured for the project.</summary>
    public Mapper[] Mappers;
    /// <summary>CompilerOptions are the project's effective compiler options.</summary>
    public CompilerOptions CompilerOptions;
}

/// <summary>Go: <c>contentmapper.OptionPathSegment</c>.</summary>
public struct OptionPathSegment
{
    public string Property;
    public int Index;
    public bool IsIndex;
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

/// <summary>OperationTiming is the cumulative wall time (nanoseconds) and invocation count for one mapper operation.</summary>
public struct OperationTiming
{
    public ulong Count;
    /// <summary>Go: <c>time.Duration</c> (nanoseconds).</summary>
    public long Duration;
}

/// <summary>MapperTimings is cumulative process and protocol activity for one resolved mapper identity.</summary>
public struct MapperTimings
{
    public OperationTiming Spawn;
    public OperationTiming Initialize;
    public OperationTiming OpenProject;
    public OperationTiming CloseProject;
    public OperationTiming Transform;
}

/// <summary>Timings is a cumulative snapshot of content mapper process and protocol activity.</summary>
public struct Timings
{
    public Dictionary<string, MapperTimings> Mappers;
    /// <summary>Go: <c>time.Duration</c> (nanoseconds).</summary>
    public long RequestWait;

    /// <summary>Since returns the non-negative operation delta since previous.</summary>
    public readonly Timings Since(Timings previous)
    {
        var result = new Timings
        {
            Mappers = new Dictionary<string, MapperTimings>(Mappers?.Count ?? 0, StringComparer.Ordinal),
            RequestWait = Math.Max(RequestWait - previous.RequestWait, 0),
        };
        foreach (var (identity, current) in Mappers ?? [])
        {
            MapperTimings before = default;
            previous.Mappers?.TryGetValue(identity, out before);
            result.Mappers[identity] = new MapperTimings
            {
                Spawn = ContentMapperUtil.operationTimingSince(current.Spawn, before.Spawn),
                Initialize = ContentMapperUtil.operationTimingSince(current.Initialize, before.Initialize),
                OpenProject = ContentMapperUtil.operationTimingSince(current.OpenProject, before.OpenProject),
                CloseProject = ContentMapperUtil.operationTimingSince(current.CloseProject, before.CloseProject),
                Transform = ContentMapperUtil.operationTimingSince(current.Transform, before.Transform),
            };
        }
        return result;
    }
}

/// <summary>
/// Project is the project-scoped view of a Host. It owns mapper configuration handles and provides the identities and
/// watch dependencies needed for caching and incremental builds. Mapper projects are opened lazily when a transform is
/// requested, or earlier when dynamic configuration is needed.
/// </summary>
public interface Project
{
    /// <summary>Refresh closes opened mapper projects so they are reopened on the next transform or configuration identity query.</summary>
    Exception Refresh();

    /// <summary>
    /// Identities returns sorted transform identities for all configured mappers. It returns an error if dynamic project
    /// configuration cannot be opened or validated.
    /// </summary>
    (string[] identities, Exception err) Identities();

    /// <summary>
    /// Identity returns the transform identity for mapper, or an empty string if mapper is not in this project. It returns
    /// an error if dynamic project configuration cannot be opened or validated.
    /// </summary>
    (string identity, Exception err) Identity(Mapper mapper);

    /// <summary>
    /// WatchedFiles returns the absolute files reported by mappers whose package.json declares dynamicConfig. It returns
    /// an error if project configuration cannot be opened or validated.
    /// </summary>
    (RootedFilePath[] files, Exception err) WatchedFiles();

    /// <summary>Diagnostics returns option diagnostics cached by mapper projects that have already been opened.</summary>
    OptionDiagnostic[] Diagnostics();

    /// <summary>Transform transforms one content-mapped source file using mapper in this project's configuration.</summary>
    (Result result, Exception err) Transform(Mapper mapper, Request request);

    /// <summary>Close releases this project reference and closes mapper project handles when no references remain.</summary>
    Exception Close();
}

/// <summary>
/// Host transforms otherwise unsupported file content into virtual TypeScript during program construction, by driving
/// the configured content mappers. Create one with NewHost; Close tears down every mapper it spawned.
/// </summary>
public interface Host
{
    /// <summary>Timings returns a cumulative snapshot of mapper process and protocol activity.</summary>
    Timings Timings();

    /// <summary>
    /// Project returns a retained project-scoped view for spec. Equivalent specs share underlying mapper configuration
    /// state; the caller must close the returned Project. It returns null if the host is closed.
    /// </summary>
    Project Project(ProjectSpec spec);

    /// <summary>
    /// Acquire retains the processes for the given mapper identities until the returned lease is released. Acquiring a
    /// mapper does not start its process; processes remain lazy until Transform is called.
    /// </summary>
    Action Acquire(Mapper[] mappers);

    /// <summary>
    /// SetLocale updates the locale used to initialize mapper processes. Existing processes are stopped and respawned
    /// lazily so subsequent transforms use the new locale.
    /// </summary>
    void SetLocale(Locale locale);

    /// <summary>
    /// Transform maps a content-mapped source file to virtual TypeScript using the given content mapper in a short-lived
    /// project with default compiler options. A non-nil error indicates the mapper itself failed to produce a result — for
    /// example the host hit a broken pipe, a process crash, or could not deserialize the mapper's response.
    /// </summary>
    (Result result, Exception err) Transform(Mapper mapper, Request request);

    /// <summary>Close shuts down every mapper process the host spawned.</summary>
    Exception Close();
}

public static partial class ContentMapperUtil
{
    /// <summary>NewTransformError creates a transform error for the given stage and underlying error.</summary>
    public static TransformError NewTransformError(TransformErrorKind kind, Exception err) => new(kind, err);

    internal static OperationTiming operationTimingSince(OperationTiming current, OperationTiming previous) => new()
    {
        Count = current.Count - Math.Min(current.Count, previous.Count),
        Duration = Math.Max(current.Duration - previous.Duration, 0),
    };
}
