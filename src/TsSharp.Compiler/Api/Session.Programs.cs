// Ported from TypeScript v7.1.2: tsc/internal/api/session.go (what needs no checker of the request's own)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Build;
using TsSharp.Execute.Tsc;
using TsSharp.Json;
using TsSharp.Projects;
using TsSharp.Semver;
using TsSharp.Transpiling;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Api;

public sealed partial class Session
{
    private object? AnswerProgramRequest(Context ctx, string method, JsonValue json) => method switch
    {
        "createModuleResolver" => CreateModuleResolver(Read<CreateModuleResolverParams>(json)),
        "releaseModuleResolver" => ReleaseModuleResolver(Read<ReleaseModuleResolverParams>(json)),
        "resolveModuleName" => ResolveModuleName(ctx, Read<ResolveModuleNameParams>(json)),
        "resolveTypeReferenceDirective" => ResolveTypeReferenceDirective(ctx, Read<ResolveTypeReferenceDirectiveParams>(json)),
        "getEffectiveTypeRoots" => Text(Read<CompilerOptionsParams>(json).CompilerOptions.GetEffectiveTypeRoots(GetCurrentDirectory()).result, static root => root.AsString()),
        "getTsBuildInfoEmitOutputFilePath" => GetTsBuildInfoEmitOutputFilePath(Read<CompilerOptionsParams>(json)),

        "parseCommandLine" => Responses.ConfigFile(TsOptionsUtil.ParseCommandLine(Read<ParseCommandLineParams>(json).CommandLine, snapshotHost.hostFS, GetCurrentDirectory())),
        "readConfigFile" => ReadConfigFile(Read<ReadConfigFileParams>(json)),
        "parseConfigFileTextToJson" => ParseConfigFileTextToJson(Read<ParseConfigFileTextToJsonParams>(json)),
        "parseJsonConfigFileContent" => ParseJsonConfigFileContent(Read<ParseJsonConfigFileContentParams>(json)),
        "parseConfigFile" => ParseConfigFile(Read<ParseConfigFileParams>(json)),

        "createBuildOrchestrator" => CreateBuildOrchestrator(Read<CreateBuildOrchestratorParams>(json)),
        "disposeBuildOrchestrator" => DisposeBuildOrchestrator(Read<DisposeBuildOrchestratorParams>(json)),
        "build" => Build(Read<BuildParams>(json), "while building", (orchestrator, project) => orchestrator.Build(ctx, project)),
        "buildReferences" => Build(Read<BuildParams>(json), "for building references for", (orchestrator, project) => orchestrator.BuildReferences(ctx, project)),
        "cleanBuild" => Clean(Read<CleanBuildParams>(json), "while cleaning", (orchestrator, project) => orchestrator.Clean(ctx, project)),
        "cleanReferences" => Clean(Read<CleanBuildParams>(json), "while cleaning references for", (orchestrator, project) => orchestrator.CleanReferences(ctx, project)),

        "createSourceFile" => CreateSourceFile(Read<CreateSourceFileParams>(json)),
        "createSourceFileFromFile" => CreateSourceFileFromFile(Read<CreateSourceFileFromFileParams>(json)),
        "retainSourceFile" => RetainSourceFile(Read<RetainSourceFileParams>(json)),
        "releaseSourceFile" => ReleaseSourceFile(Read<ReleaseSourceFileParams>(json)),
        "getCachedSourceFile" => GetCachedSourceFile(Read<GetCachedSourceFileParams>(json)),
        "getSymbolOfDeclaration" => GetSymbolOfDeclaration(Read<GetSymbolOfDeclarationParams>(json)),

        "transpileModule" => Transpile(ctx, Read<TranspileParams>(json), false),
        "transpileModuleFromFile" => TranspileFromFile(ctx, Read<TranspileFromFileParams>(json), false),
        "transpileDeclaration" => Transpile(ctx, Read<TranspileParams>(json), true),
        "transpileDeclarationFromFile" => TranspileFromFile(ctx, Read<TranspileFromFileParams>(json), true),

        "getSourceFile" => GetSourceFile(Read<GetSourceFileParams>(json)),
        "getSourceFileNames" => Text(GetProgram(Read<GetSourceFileNamesParams>(json)).GetSourceFiles(), static file => file.FileName().AsString()),
        "getSourceFileMetadata" => GetSourceFileMetadata(Read<GetSourceFileParams>(json)),
        "getConfigFileNames" => GetConfigFileNames(Read<GetProjectDiagnosticsParams>(json)),
        "getConfigSourceFile" => GetConfigSourceFile(Read<GetSourceFileParams>(json)),
        "getModeForUsageLocation" => GetModeForUsageLocation(Read<GetModeForUsageLocationParams>(json)),
        "getModeForResolutionAtIndex" => GetModeForResolutionAtIndex(Read<GetModeForResolutionAtIndexParams>(json)),
        "getResolvedModule" => GetResolvedModule(Read<GetResolvedModuleParams>(json)),
        "getResolvedModuleFromModuleSpecifier" => GetResolvedModuleFromModuleSpecifier(Read<GetResolvedModuleFromModuleSpecifierParams>(json)),
        "getResolvedTypeReferenceDirective" => GetResolvedTypeReferenceDirective(Read<GetResolvedTypeReferenceDirectiveParams>(json)),
        "getResolvedTypeReferenceDirectiveFromTypeReferenceDirective" =>
            GetResolvedTypeReferenceDirectiveFromReference(Read<GetResolvedTypeReferenceDirectiveFromReferenceParams>(json)),

        "getSyntacticDiagnostics" => GetDiagnostics(ctx, Read<GetDiagnosticsParams>(json), static (program, ctx, file) => program.GetSyntacticDiagnostics(ctx, file!)),
        "getBindDiagnostics" => GetDiagnostics(ctx, Read<GetDiagnosticsParams>(json), static (program, ctx, file) => program.GetBindDiagnostics(ctx, file!)),
        "getSemanticDiagnostics" => GetDiagnostics(ctx, Read<GetDiagnosticsParams>(json), static (program, ctx, file) => program.GetSemanticDiagnostics(ctx, file!)),
        "getSuggestionDiagnostics" => GetDiagnostics(ctx, Read<GetDiagnosticsParams>(json), static (program, ctx, file) => program.GetSuggestionDiagnostics(ctx, file!)),
        "getDeclarationDiagnostics" => GetDiagnostics(ctx, Read<GetDiagnosticsParams>(json), static (program, ctx, file) => program.GetDeclarationDiagnostics(ctx, file!)),
        "getProgramDiagnostics" => Responses.Diagnostics(GetProgram(Read<GetProjectDiagnosticsParams>(json)).GetProgramDiagnostics()),
        "getGlobalDiagnostics" => GetGlobalDiagnostics(ctx, Read<GetProjectDiagnosticsParams>(json)),
        "getConfigFileParsingDiagnostics" => Responses.Diagnostics(GetProgram(Read<GetProjectDiagnosticsParams>(json)).GetConfigFileParsingDiagnostics()),

        "emit" => Emit(ctx, Read<EmitParams>(json)),
        "emitToString" => EmitToString(ctx, Read<EmitParams>(json)),
        "getJavaScriptEmit" => EmitSelectedFiles(ctx, Read<SelectedFilesEmitParams>(json), EmitOnly.Js),
        "getDeclarationEmit" => EmitSelectedFiles(ctx, Read<SelectedFilesEmitParams>(json), EmitOnly.Dts),
        "printNode" => PrintNode(Read<PrintNodeParams>(json)),
        "formatNodeForInsertion" => FormatNodeForInsertion(ctx, Read<FormatNodeForInsertionParams>(json)),
        _ => s_unknown,
    };

    private static string[] Text<T>(ReadOnlySpan<T> items, Func<T, string> text)
    {
        var result = new string[items.Length];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = text(items[i]);
        }
        return result;
    }

    private string? GetTsBuildInfoEmitOutputFilePath(CompilerOptionsParams @params)
    {
        RootedFilePath path = OutputPathing.OutputPathsUtil.GetBuildInfoFileName(@params.CompilerOptions, caseSensitivity);
        return path.IsEmpty ? null : path.AsString();
    }

    private ReadConfigFileResponse ReadConfigFile(ReadConfigFileParams @params)
    {
        RootedFilePath fileName = ToFileName(@params.File);
        return snapshotHost.hostFS.ReadFile(fileName) is (var text, true)
            ? ParseConfigText(fileName, text)
            : new ReadConfigFileResponse
            {
                Config = new Dictionary<string, object?>(),
                Error = Responses.Diagnostic(AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_read_file_0, fileName)),
            };
    }

    private ReadConfigFileResponse ParseConfigFileTextToJson(ParseConfigFileTextToJsonParams @params) =>
        ParseConfigText(TsPathUtil.ToRootedFilePath(@params.FileName, GetCurrentDirectory()), @params.JSONText);

    private ReadConfigFileResponse ParseConfigText(RootedFilePath fileName, string text)
    {
        (object? config, List<Diagnostic>? errors) = TsOptionsUtil.ParseConfigFileTextToJson(fileName, PathKey(fileName), text);
        return new ReadConfigFileResponse { Config = config, Error = errors is { Count: not 0 } ? Responses.Diagnostic(errors[0]) : null };
    }

    private ConfigFileResponse ParseJsonConfigFileContent(ParseJsonConfigFileContentParams @params)
    {
        if (@params.ConfigDirectory is null == @params.ConfigFileName is null)
        {
            throw RequestException.Client("exactly one of configDirectory or configFileName is required");
        }
        RootedFilePath configFileName = @params.ConfigFileName is { } file ? ToFileName(file) : default;
        RootedDirectoryPath basePath = @params.ConfigDirectory is { } directory ? TsPathUtil.ToRootedDirectoryPath(directory, GetCurrentDirectory()) : configFileName.Directory();
        return Responses.ConfigFile(TsOptionsUtil.ParseJsonConfigFileContent(
            @params.JSON, TsOptionsUtil.NewDefaultParseConfigHost(snapshotHost.hostFS), basePath, null, configFileName, null, null));
    }

    private ConfigFileResponse ParseConfigFile(ParseConfigFileParams @params)
    {
        RootedFilePath configFileName = ToFileName(@params.File);
        TsConfigSourceFile sourceFile = TsOptionsUtil.NewTsconfigSourceFileFromFilePath(configFileName, PathKey(configFileName), ReadFile(configFileName));
        return Responses.ConfigFile(TsOptionsUtil.ParseJsonSourceFileConfigFileContent(
            sourceFile, TsOptionsUtil.NewDefaultParseConfigHost(snapshotHost.hostFS), configFileName.Directory(), null, null, null, null));
    }

    private string ReadFile(RootedFilePath fileName) =>
        snapshotHost.hostFS.ReadFile(fileName) is (var text, true) ? text : throw RequestException.Client($"could not read file {SemverUtil.GoQuote(fileName.AsString())}");

    /// <summary>The system of a build: the files of the session, and no output.</summary>
    private sealed class BuildSystem(Session session, RootedDirectoryPath currentDirectory) : ISystem
    {
        private readonly long start = TimeProvider.System.GetTimestamp();

        public TextWriter Writer() => TextWriter.Null;

        public TextWriter ErrorWriter() => TextWriter.Null;

        public IFS FS() => session.snapshotHost.hostFS;

        public RootedDirectoryPath DefaultLibraryPath() => session.DefaultLibraryPath();

        public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;

        public bool WriteOutputIsTTY() => false;

        public int GetWidthOfTerminal() => 0;

        public (string value, bool ok) GetEnvironmentVariable(string name) => ("", false);

        public DateTime Now() => DateTime.UtcNow;

        public TimeSpan SinceStart() => TimeProvider.System.GetElapsedTime(start);

        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) =>
            (null!, GoErrors.New("spawning processes is not supported by the API build orchestrator"));
    }

    private CreateBuildOrchestratorResponse CreateBuildOrchestrator(CreateBuildOrchestratorParams @params)
    {
        var system = new BuildSystem(this, @params.Cwd.IsEmpty ? GetCurrentDirectory() : @params.Cwd);
        ParsedBuildCommandLine command = TsOptionsUtil.ParseBuildCommandLine(@params.RootNames, system.FS(), system.GetCurrentDirectory());
        command.CompilerOptions = @params.CompilerOptions ?? command.CompilerOptions;
        command.BuildOptions = @params.BuildOptions ?? command.BuildOptions;
        Orchestrator orchestrator = BuildUtil.NewOrchestrator(new Options { Sys = system, Command = command });
        ulong orchestratorID = Interlocked.Increment(ref s_buildOrchestratorID);
        lock (buildOrchestrators)
        {
            buildOrchestrators.Add(orchestratorID, orchestrator);
        }
        return new CreateBuildOrchestratorResponse { BuildOrchestratorID = orchestratorID };
    }

    private object DisposeBuildOrchestrator(DisposeBuildOrchestratorParams @params)
    {
        lock (buildOrchestrators)
        {
            return buildOrchestrators.Remove(@params.BuildOrchestratorID) ? true : throw new RequestException(GoErrors.New("build orchestrator not found while disposing"));
        }
    }

    private OrchestratorResult RunBuild(ulong orchestratorID, string project, string action, Func<Orchestrator, string, OrchestratorResult> run)
    {
        lock (buildOrchestrators)
        {
            return buildOrchestrators.TryGetValue(orchestratorID, out Orchestrator? orchestrator)
                ? run(orchestrator, project)
                : throw new RequestException(GoErrors.New($"build orchestrator not found {action} {project}"));
        }
    }

    private BuildResponse Build(BuildParams @params, string action, Func<Orchestrator, string, OrchestratorResult> run)
    {
        OrchestratorResult result = RunBuild(@params.BuildOrchestratorID, @params.Project, action, run);
        return new BuildResponse { Status = result.Result.Status, Diagnostics = Responses.Diagnostics(result.Errors), Statistics = result.Statistics };
    }

    private CleanBuildResponse Clean(CleanBuildParams @params, string action, Func<Orchestrator, string, OrchestratorResult> run)
    {
        OrchestratorResult result = RunBuild(@params.BuildOrchestratorID, @params.Project, action, run);
        return new CleanBuildResponse
        {
            Status = result.Result.Status,
            Diagnostics = Responses.Diagnostics(result.Errors),
            Statistics = result.Statistics,
            FilesDeleted = result.FilesToDelete?.ToArray() ?? [],
        };
    }

    private SourceFileResponse CreateSourceFile(CreateSourceFileParams @params) =>
        Response(AcquireSourceFile(SourceFileName(@params.FileName), static (_, _, text) => text, @params.SourceText, @params.Options));

    private SourceFileResponse CreateSourceFileFromFile(CreateSourceFileFromFileParams @params) =>
        Response(AcquireSourceFile(SourceFileName(@params.FileName), static (session, fileName, _) => session.ReadFile(fileName), "", @params.Options));

    private RootedFilePath SourceFileName(string fileName) =>
        fileName != "" ? GetCurrentDirectory().ResolveFile(fileName) : throw RequestException.Client("fileName must not be empty");

    private SourceFileLease AcquireSourceFile(RootedFilePath fileName, Func<Session, RootedFilePath, string, string> read, string given, CreateSourceFileOptions options)
    {
        string text = read(this, fileName, given);
        ScriptKind scriptKind = options.ScriptKind == ScriptKind.Unknown ? CoreUtil.EnsureScriptKindFromFileName(fileName) : options.ScriptKind;
        return HasSyntaxTree(scriptKind)
            ? snapshotHost.AcquireSourceFile(new SourceFileParseOptions { FileName = fileName, PathKey = PathKey(fileName) }, text, scriptKind)
            : throw RequestException.Client($"invalid scriptKind {(int)scriptKind}");
    }

    private static bool HasSyntaxTree(ScriptKind scriptKind) => scriptKind is ScriptKind.JS or ScriptKind.JSX or ScriptKind.TS or ScriptKind.TSX or ScriptKind.JSON;

    /// <summary>The tree of a file, which stays in the cache until the client releases the lease that is in the response.</summary>
    private SourceFileResponse Response(SourceFileLease lease)
    {
        EncodedTree tree = EncoderUtil.EncodeSourceFile(lease.SourceFile);
        tree.SourceFileID = Responses.SourceFileNodeID(lease.SourceFile);
        tree.SourceFileLease = Register(lease);
        return new SourceFileResponse(tree);
    }

    private static SourceFileResponse Response(SourceFile? sourceFile)
    {
        if (sourceFile is null)
        {
            return SourceFileResponse.None;
        }
        EncodedTree tree = EncoderUtil.EncodeSourceFile(sourceFile);
        tree.SourceFileID = Responses.SourceFileNodeID(sourceFile);
        return new SourceFileResponse(tree);
    }

    private ulong Register(SourceFileLease lease)
    {
        ulong leaseID = Interlocked.Increment(ref sourceFileLeaseID);
        sourceFileLeases[leaseID] = lease;
        return leaseID;
    }

    private RetainSourceFileResponse RetainSourceFile(RetainSourceFileParams @params) => new() { Lease = Register(AcquireCachedSourceFile(@params.File)) };

    private object ReleaseSourceFile(ReleaseSourceFileParams @params)
    {
        if (@params.Lease == 0)
        {
            throw RequestException.Client("empty source file lease");
        }
        if (!sourceFileLeases.TryRemove(@params.Lease, out SourceFileLease? lease))
        {
            throw RequestException.Client($"source file lease {@params.Lease} not found");
        }
        lease.Dispose();
        return true;
    }

    private SourceFileResponse GetCachedSourceFile(GetCachedSourceFileParams @params)
    {
        using SourceFileLease lease = AcquireCachedSourceFile(@params.File);
        return Response(lease.SourceFile);
    }

    private SymbolResponse? GetSymbolOfDeclaration(GetSymbolOfDeclarationParams @params)
    {
        using SourceFileLease lease = AcquireCachedSourceFile(@params.File);
        ReadOnlySpan<Node> nodes = EncoderUtil.GetNodeIndexTable(lease.SourceFile).Nodes;
        if (@params.Index == 0 || @params.Index >= (uint)nodes.Length)
        {
            throw RequestException.Client($"declaration node index {@params.Index} is out of range");
        }
        Node? node = nodes[(int)@params.Index] ?? throw RequestException.Client($"node index {@params.Index} is not a node");
        return node.Symbol() is { } symbol ? Responses.FileSymbol(symbol) : null;
    }

    /// <summary>
    /// Holds the syntax tree that a client has a description of. Nothing is parsed for it. The caller releases it.
    /// </summary>
    private SourceFileLease AcquireCachedSourceFile(SourceFileDescriptor descriptor)
    {
        SourceFileLease lease = snapshotHost.AcquireExistingSourceFile(ParseCacheKey(descriptor)) ?? throw RequestException.Client("source file is not available");
        // The same key may be that of a new tree when the old one was dropped from the cache. The node ID tells them apart.
        if (lease.SourceFile.IsDescribedBy(descriptor))
        {
            return lease;
        }
        lease.Dispose();
        throw RequestException.Client("source file descriptor no longer identifies the cached source file");
    }

    private static ParseCacheKey ParseCacheKey(SourceFileDescriptor descriptor)
    {
        if (descriptor.ContentHash.Length != 32)
        {
            throw Invalid("content hash must contain 32 hexadecimal digits");
        }
        if (!UInt128.TryParse(descriptor.ContentHash, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out UInt128 hash))
        {
            ReadOnlySpan<char> half = descriptor.ContentHash.AsSpan(0, 16);
            half = half.ContainsAnyExcept(s_hexDigits) ? half : descriptor.ContentHash.AsSpan(16);
            throw Invalid($"invalid content hash: strconv.ParseUint: parsing {SemverUtil.GoQuote(half.ToString())}: invalid syntax");
        }
        if (!uint.TryParse(descriptor.ParseOptionsKey, NumberStyles.None, CultureInfo.InvariantCulture, out uint parseOptionsKey) || parseOptionsKey > 3)
        {
            throw Invalid($"invalid parse options key {SemverUtil.GoQuote(descriptor.ParseOptionsKey)}");
        }
        if (!HasSyntaxTree(descriptor.ScriptKind))
        {
            throw Invalid($"invalid script kind {(int)descriptor.ScriptKind}");
        }
        var options = new SourceFileParseOptions
        {
            FileName = descriptor.FileName,
            PathKey = descriptor.Path,
            ExternalModuleIndicatorOptions = new ExternalModuleIndicatorOptions { JSX = (parseOptionsKey & 1) != 0, Force = (parseOptionsKey & 2) != 0 },
        };
        return new ParseCacheKey(options, hash, descriptor.ScriptKind);

        static RequestException Invalid(string message) => RequestException.Client("invalid source file descriptor: " + message);
    }

    private static readonly System.Buffers.SearchValues<char> s_hexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    private TranspileOutputResponse Transpile(Context ctx, TranspileParams @params, bool declaration) => Transpile(ctx, @params.Input, @params.Options, @params.Options.FileName, declaration);

    private TranspileOutputResponse TranspileFromFile(Context ctx, TranspileFromFileParams @params, bool declaration)
    {
        RootedFilePath fileName = TsPathUtil.ToRootedFilePath(@params.FileName, GetCurrentDirectory());
        return Transpile(ctx, ReadFile(fileName), @params.Options, fileName.AsString(), declaration);
    }

    private TranspileOutputResponse Transpile(Context ctx, string input, TranspileOptions options, string fileName, bool declaration)
    {
        CompilerOptions? compilerOptions = null;
        List<Diagnostic>? diagnostics = null;
        if (options.CompilerOptionsInput is not null)
        {
            (compilerOptions, diagnostics) = options.CompilerOptionsInput.Finalize(GetCurrentDirectory());
        }
        var transpileOptions = new Transpiling.TranspileOptions { CompilerOptions = compilerOptions, FileName = fileName, ReportDiagnostics = options.ReportDiagnostics };
        TranspileOutput output = (declaration ? Transpiler.TranspileDeclaration(ctx, input, transpileOptions) : Transpiler.TranspileModule(ctx, input, transpileOptions))
            ?? throw (ctx.Err() is null ? new RequestException(GoErrors.New("transpilation produced no output")) : ContextError(ctx));
        return new TranspileOutputResponse
        {
            OutputText = output.OutputText,
            Diagnostics = [.. Responses.Diagnostics(diagnostics), .. Responses.Diagnostics(output.Diagnostics)],
            SourceMapText = output.SourceMapText,
        };
    }

    private static SourceFile? FindSourceFile(Program program, DocumentIdentifier file) => program.GetSourceFile(file.ToFileName(program.BaseDirectory()));

    private static SourceFile RequireSourceFile(Program program, DocumentIdentifier file) => FindSourceFile(program, file) ?? throw NoSourceFile(file);

    private static RequestException NoSourceFile(DocumentIdentifier file) => RequestException.Client($"source file not found: {file}");

    private SourceFileResponse GetSourceFile(GetSourceFileParams @params) => Response(FindSourceFile(GetProgram(@params), @params.File));

    private SourceFileMetadata? GetSourceFileMetadata(GetSourceFileParams @params)
    {
        Program program = GetProgram(@params);
        if (FindSourceFile(program, @params.File) is not { } sourceFile)
        {
            return null;
        }
        SourceFileMetaData metadata = program.GetSourceFileMetaData(sourceFile.PathKey());
        return new SourceFileMetadata
        {
            IsDefaultLibrary = program.IsSourceFileDefaultLibrary(sourceFile.PathKey()),
            IsFromExternalLibrary = program.IsSourceFileFromExternalLibrary(sourceFile),
            PackageJsonType = metadata.PackageJsonType ?? "",
            PackageJsonDirectory = metadata.PackageJsonDirectory,
            ImpliedNodeFormat = metadata.ImpliedNodeFormat,
        };
    }

    private object GetConfigFileNames(GetProjectDiagnosticsParams @params)
    {
        ParsedCommandLine? commandLine = GetProgram(@params).CommandLine();
        return commandLine?.ConfigFile?.SourceFile is { } sourceFile
            ? Text<RootedFilePath>([sourceFile.FileName(), .. commandLine.ExtendedSourceFiles() ?? []], static fileName => fileName.AsString())
            : Array.Empty<string>();
    }

    private SourceFileResponse GetConfigSourceFile(GetSourceFileParams @params)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot);
        Program program = data.GetProgram(@params.Project);
        ParsedCommandLine? commandLine = program.CommandLine();
        if (commandLine?.ConfigFile?.SourceFile is not { } rootFile)
        {
            return SourceFileResponse.None;
        }
        PathKey path = program.PathKeyForFileName(@params.File.ToFileName(program.BaseDirectory()));
        if (rootFile.PathKey() == path)
        {
            return Response(rootFile);
        }
        foreach (RootedFilePath fileName in commandLine.ExtendedSourceFiles() ?? [])
        {
            if (program.PathKeyForFileName(fileName) == path)
            {
                return data.Snapshot.ReadFile(fileName) is (var text, true)
                    ? Response(TsOptionsUtil.NewTsconfigSourceFileFromFilePath(fileName, path, text).SourceFile)
                    : SourceFileResponse.None;
            }
        }
        return SourceFileResponse.None;
    }

    private object GetModeForUsageLocation(GetModeForUsageLocationParams @params)
    {
        Program program = GetProgram(@params);
        SourceFile sourceFile = RequireSourceFile(program, @params.File);
        return (int)program.GetModeForUsageLocation(sourceFile, StringLiteral(program, @params.Usage, "usage"));
    }

    private static Node StringLiteral(Program program, string handle, string name)
    {
        Node node = SnapshotData.ResolveNode(program, handle);
        return AstUtil.IsStringLiteralLike(node) ? node : throw RequestException.Client($"{name} must be a StringLiteralLike node");
    }

    private object GetModeForResolutionAtIndex(GetModeForResolutionAtIndexParams @params)
    {
        Program program = GetProgram(@params);
        SourceFile sourceFile = RequireSourceFile(program, @params.File);
        int count = sourceFile.Imports().Length;
        foreach (Node augmentation in sourceFile.ModuleAugmentations ?? [])
        {
            count += augmentation.Kind == Kind.StringLiteral ? 1 : 0;
        }
        return @params.Index >= 0 && @params.Index < count
            ? (int)program.GetModeForResolutionAtIndex(sourceFile, @params.Index)
            : throw RequestException.Client("invalid resolution index");
    }

    private ResolvedModule? GetResolvedModule(GetResolvedModuleParams @params)
    {
        Program program = GetProgram(@params);
        return Response(program.GetResolvedModule(RequireSourceFile(program, @params.File), @params.ModuleName, @params.Mode));
    }

    private ResolvedModule? GetResolvedModuleFromModuleSpecifier(GetResolvedModuleFromModuleSpecifierParams @params)
    {
        Program program = GetProgram(@params);
        Node specifier = StringLiteral(program, @params.ModuleSpecifier, "moduleSpecifier");
        SourceFile sourceFile = @params.SourceFile is { } file ? RequireSourceFile(program, file) : AstUtil.GetSourceFileOfNode(specifier);
        return Response(program.GetResolvedModuleFromModuleSpecifier(sourceFile, specifier));
    }

    private ResolvedTypeReferenceDirective? GetResolvedTypeReferenceDirective(GetResolvedTypeReferenceDirectiveParams @params)
    {
        Program program = GetProgram(@params);
        return Response(program.GetResolvedTypeReferenceDirective(RequireSourceFile(program, @params.File), @params.TypeDirectiveName, @params.Mode));
    }

    private ResolvedTypeReferenceDirective? GetResolvedTypeReferenceDirectiveFromReference(GetResolvedTypeReferenceDirectiveFromReferenceParams @params)
    {
        Program program = GetProgram(@params);
        SourceFile sourceFile = RequireSourceFile(program, @params.SourceFile);
        ModuleKind mode = @params.ResolutionMode == ModuleKind.None ? program.GetDefaultResolutionModeForFile(sourceFile) : @params.ResolutionMode;
        return Response(program.GetResolvedTypeReferenceDirective(sourceFile, @params.TypeDirectiveName, mode));
    }

    private DiagnosticResponse[] GetDiagnostics(Context ctx, GetDiagnosticsParams @params, Func<Program, Context, SourceFile?, Diagnostic[]> get)
    {
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        Program program = GetProgram(@params);
        if (@params.Files is null)
        {
            return Responses.Diagnostics(get(program, ctx, null));
        }
        var diagnostics = new List<Diagnostic>();
        foreach (DocumentIdentifier file in @params.Files)
        {
            diagnostics.AddRange(get(program, ctx, RequireSourceFile(program, file)) ?? []);
        }
        return Responses.Diagnostics(diagnostics);
    }

    private DiagnosticResponse[] GetGlobalDiagnostics(Context ctx, GetProjectDiagnosticsParams @params)
    {
        Project project = GetSnapshot(@params.Snapshot).GetProject(@params.Project);
        Program program = project.GetProgram() ?? throw RequestException.Client("project has no program");
        // The checkers of the project have them only once they have checked the files that they come from.
        program.GetSemanticDiagnostics(CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics), null!);
        return Responses.Diagnostics(Array.FindAll(project.GetProjectDiagnostics(), static diagnostic => diagnostic.File() is null));
    }
}
