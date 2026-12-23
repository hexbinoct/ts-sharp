// Ported from TypeScript v7.1.2: tsc/internal/lsp/server.go (initialization, and what is not about one feature)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Bundled;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.FsWatch;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Lsp.LsProto.Diagnostic;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;
using DiagnosticMessage = TsSharp.DiagnosticMessages.Message;

namespace TsSharp.Lsp;

public sealed partial class Server : IProgressReporter
{
    /// <summary>Changes on disk come in bursts. Go: <c>DebounceDelay</c>.</summary>
    private static readonly TimeSpan s_debounceDelay = TimeSpan.FromMilliseconds(500);

    // ---- set by the reading thread, before anything is queued

    private volatile InitializeParams? _initializeParams;
    private InitializationOptions _initializationOptions = new();
    private ResolvedClientCapabilities _clientCapabilities;
    private PositionEncodingKind _positionEncoding = PositionEncodingKind.UTF16;
    private Locale _initLocale;
    private ProjectLoadingProgress? _progress;

    // ---- for the dispatch thread

    private Session? _session;
    private LspFileWatcher? _builtinWatcher;
    private CompilerOptions? _inferredOptions;

    // ---- for all threads

    private readonly TaskCompletionSource _initComplete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _isTelemetryEnabled;
    private volatile bool _isShutDown;
    private volatile StrongLocale _locale = new(default);

    /// <summary>A reference is replaced at once, a struct may not be.</summary>
    private sealed record StrongLocale(Locale Value);

    internal bool IsInitializeReceived => _initializeParams is not null;

    /// <summary>Completes when the notification <c>initialized</c> has been handled, which includes answers of the client.</summary>
    public Task InitComplete => _initComplete.Task;

    /// <summary>Null before <see cref="InitComplete"/>.</summary>
    public Session? Session => _session;

    // !!! temporary; remove when we have `handleDidChangeConfiguration`/implicit project config support
    /// <summary>For files without a tsconfig. Can be called from any thread.</summary>
    public void SetCompilerOptionsForInferredProjects(CompilerOptions options) => _queue.Put((null, () =>
    {
        _inferredOptions = options;
        _session?.DidChangeCompilerOptionsForInferredProjects(_background, options);
    }));

    /// <summary>The context for handlers.</summary>
    private Context WithClient(Context ctx)
    {
        ctx = LocaleUtil.WithLocale(ctx, _locale.Value);
        ctx = LsProtoUtil.WithClientCapabilities(ctx, _clientCapabilities);
        return RequestHandlers.WithCodeLensShowLocationsCommandName(ctx, _initializationOptions.CodeLensShowLocationsCommandName);
    }

    // ---- initialize --------------------------------------------------------------------------------------------

    private void Initialize(RequestMessage request)
    {
        (InitializeParams? @params, Exception? err) = request.UnmarshalParams<InitializeParams>();
        if (err is not null)
        {
            SendError(request.ID, err);
            return;
        }

        // The spec types initializationOptions as nullable; treat both null and an
        // absent value as empty options.
        _initializationOptions = @params!.InitializationOptions?.InitializationOptions ?? new InitializationOptions();
        if (_initializationOptions.LogVerbosity is { } verbosity && ServerLogger.isValidLogVerbosity(verbosity)) _logger.SetVerbosity(verbosity);
        _clientCapabilities = @params.Capabilities.Resolve();
        if (_clientCapabilities.Window.WorkDoneProgress) _progress = new ProjectLoadingProgress(this, _options.ProgressDelay, _options.Time);
        foreach (PositionEncodingKind encoding in _clientCapabilities.General.PositionEncodings ?? [])
        {
            if (encoding == PositionEncodingKind.UTF8) _positionEncoding = encoding;
        }
        if (@params.Locale is { } locale) _initLocale = LocaleUtil.Parse(locale).locale;
        _locale = new StrongLocale(_initLocale);
        _initializeParams = @params;

        _logger.Info("Resolved client capabilities: " + LspJson.MarshalIndent(@params.Capabilities, "\t"));
        if (@params.ProcessId.Integer is { } processID) _options.SetParentProcessID?.Invoke(processID);
        Send(ResponseMessage.Success(request.ID, new InitializeResult
        {
            ServerInfo = new ServerInfo { Name = "typescript", Version = CoreUtil.Version() },
            Capabilities = Capabilities(),
        }).Message());
    }

    /// <summary>What the server can do: as much of what Go says as <see cref="RequestHandlers"/> has.</summary>
    private ServerCapabilities Capabilities()
    {
        var capabilities = new ServerCapabilities
        {
            PositionEncoding = _positionEncoding,
            TextDocumentSync = new TextDocumentSyncOptions
            {
                OpenClose = true,
                Change = TextDocumentSyncKind.Incremental,
                Save = new BooleanOrSaveOptions(true),
            },
            Experimental = new ExperimentalServerCapabilities
            {
                CustomSourceDefinitionProvider = True(Method.CustomTextDocumentSourceDefinition),
                CustomMultiDocumentHighlightProvider = True(Method.CustomTextDocumentMultiDocumentHighlight),
            },
            VSReferencesProvider = True(Method.TextDocumentReferences),
        };
        if (Has(Method.TextDocumentHover)) capabilities.HoverProvider = new(true);
        if (Has(Method.TextDocumentDefinition)) capabilities.DefinitionProvider = new(true);
        if (Has(Method.TextDocumentTypeDefinition)) capabilities.TypeDefinitionProvider = new(true);
        if (Has(Method.TextDocumentReferences)) capabilities.ReferencesProvider = new(true);
        if (Has(Method.TextDocumentImplementation)) capabilities.ImplementationProvider = new(true);
        if (Has(Method.TextDocumentDiagnostic)) capabilities.DiagnosticProvider = new DiagnosticOptions { Identifier = "typescript", InterFileDependencies = true };
        if (Has(Method.TextDocumentCompletion))
        {
            capabilities.CompletionProvider = new CompletionOptions
            {
                TriggerCharacters = [".", "\"", "'", "`", "/", "@", "<", "#", " ", "*"],
                ResolveProvider = True(Method.CompletionItemResolve),
                CompletionItem = new ServerCompletionItemOptions { LabelDetailsSupport = true },
            };
        }
        if (Has(Method.TextDocumentSignatureHelp))
        {
            capabilities.SignatureHelpProvider = new SignatureHelpOptions
            {
                TriggerCharacters = [.. LanguageService.SignatureHelpTriggerCharacters],
                RetriggerCharacters = [.. LanguageService.SignatureHelpRetriggerCharacters],
            };
        }
        if (Has(Method.TextDocumentFormatting)) capabilities.DocumentFormattingProvider = new(true);
        if (Has(Method.TextDocumentRangeFormatting)) capabilities.DocumentRangeFormattingProvider = new(true);
        if (Has(Method.TextDocumentOnTypeFormatting))
        {
            capabilities.DocumentOnTypeFormattingProvider = new DocumentOnTypeFormattingOptions { FirstTriggerCharacter = "{", MoreTriggerCharacter = ["}", ";", "\n"] };
        }
        if (Has(Method.WorkspaceSymbol)) capabilities.WorkspaceSymbolProvider = new(true);
        if (Has(Method.TextDocumentDocumentSymbol)) capabilities.DocumentSymbolProvider = new(true);
        if (Has(Method.TextDocumentFoldingRange)) capabilities.FoldingRangeProvider = new(true);
        if (Has(Method.TextDocumentRename)) capabilities.RenameProvider = new RenameOptions { PrepareProvider = True(Method.TextDocumentPrepareRename) };
        if (Has(Method.TextDocumentDocumentHighlight)) capabilities.DocumentHighlightProvider = new(true);
        if (Has(Method.TextDocumentSelectionRange)) capabilities.SelectionRangeProvider = new(true);
        if (Has(Method.TextDocumentLinkedEditingRange)) capabilities.LinkedEditingRangeProvider = new(true);
        if (Has(Method.TextDocumentInlayHint)) capabilities.InlayHintProvider = new(true);
        if (Has(Method.TextDocumentCodeLens)) capabilities.CodeLensProvider = new CodeLensOptions { ResolveProvider = True(Method.CodeLensResolve) };
        if (Has(Method.TextDocumentCodeAction))
        {
            capabilities.CodeActionProvider = new CodeActionOptions
            {
                CodeActionKinds =
                [
                    CodeActionKind.QuickFix, CodeActionKind.SourceOrganizeImportsTs, CodeActionKind.SourceRemoveUnusedImportsTs,
                    CodeActionKind.SourceSortImportsTs, CodeActionKind.SourceFixAllTs,
                ],
            };
        }
        if (Has(Method.TextDocumentPrepareCallHierarchy)) capabilities.CallHierarchyProvider = new(true);
        if (Has(Method.TextDocumentVSOnAutoInsert)) capabilities.VSOnAutoInsertProvider = new VSOnAutoInsertOptions { VSTriggerCharacters = [">"] };
        if (Has(Method.WorkspaceWillRenameFiles))
        {
            var files = new FileOperationFilter { Scheme = "file", Pattern = new FileOperationPattern { Glob = "**/*.{ts,tsx,js,jsx,cts,cjs,mts,mjs,json}" } };
            capabilities.Workspace = new WorkspaceOptions
            {
                FileOperations = new FileOperationOptions { WillRename = new FileOperationRegistrationOptions { Filters = [files] } },
            };
        }
        // Semantic tokens bring their legend with them, when they are ported.
        return capabilities;

        static bool Has(Method method) => RequestHandlers.Has(method);
        static bool? True(Method method) => RequestHandlers.Has(method) ? true : null;
    }

    // ---- notifications -----------------------------------------------------------------------------------------

    private Exception? HandleNotification(Context ctx, RequestMessage message)
    {
        // Nothing after it matters.
        if (_isShutDown) return null;
        if (message.Method == Method.Initialized) return _session is null ? Initialized(ctx) : null;
        // vscode-languageclient sends this when its trace setting changes. Server log verbosity is controlled separately.
        if (message.Method == Method.SetTrace) return null;
        if (_session is not { } session) return LspErrorCode.ServerNotInitialized;
        if (message.Method == Method.TextDocumentDidOpen) return With<DidOpenTextDocumentParams>(opened =>
            session.DidOpenFile(_background, opened.TextDocument.Uri, opened.TextDocument.Version, opened.TextDocument.Text, opened.TextDocument.LanguageId));
        if (message.Method == Method.TextDocumentDidChange) return With<DidChangeTextDocumentParams>(changed =>
            session.DidChangeFile(changed.TextDocument.Uri, changed.TextDocument.Version, changed.ContentChanges));
        if (message.Method == Method.TextDocumentDidClose) return With<DidCloseTextDocumentParams>(closed => session.DidCloseFile(closed.TextDocument.Uri));
        if (message.Method == Method.TextDocumentDidSave) return With<DidSaveTextDocumentParams>(saved => session.DidSaveFile(saved.TextDocument.Uri));
        if (message.Method == Method.WorkspaceDidChangeWatchedFiles) return With<DidChangeWatchedFilesParams>(changed => session.DidChangeWatchedFiles(changed.Changes));
        if (message.Method == Method.WorkspaceDidChangeConfiguration)
        {
            return With<DidChangeConfigurationParams>(changed =>
            {
                if (changed.Settings is Dictionary<string, object?> settings) session.Configure(UserPreferences.ParseUserPreferences(settings));
            });
        }
        if (message.Method == Method.CustomSetLogVerbosity)
        {
            (SetLogVerbosityParams? @params, Exception? err) = message.UnmarshalParams<SetLogVerbosityParams>();
            if (err is not null) return err;
            if (!ServerLogger.isValidLogVerbosity(@params!.Verbosity)) return LspErrorCode.InvalidParams.Wrap("invalid log verbosity " + (int)@params.Verbosity);
            _logger.SetVerbosity(@params.Verbosity);
            return null;
        }
        _logger.Warn($"unknown method '{message.Method}'");
        return null;

        Exception? With<TParams>(Action<TParams> handle) where TParams : ILspValue<TParams>
        {
            (TParams @params, Exception? err) = message.UnmarshalParams<TParams>();
            if (err is null) handle(@params);
            return err;
        }
    }

    private Exception? Initialized(Context ctx)
    {
        InitializeParams client = _initializeParams!;
        _isTelemetryEnabled = _initializationOptions.EnableTelemetry ?? false;
        RootedDirectoryPath[] roots = getInitialWorkspaceRoots(client);
        var folders = new List<WorkspaceFolder>();
        if (client.WorkspaceFolders?.WorkspaceFolders is { } workspaceFolders)
        {
            foreach (LsProto.WorkspaceFolder folder in workspaceFolders) folders.Add(new WorkspaceFolder(DirectoryOf(folder.Uri), folder.Name));
        }
        else
        {
            foreach (RootedDirectoryPath root in roots) folders.Add(new WorkspaceFolder(root, root.BaseName()));
        }

        RootedDirectoryPath cwd = _options.Cwd;
        if (_clientCapabilities.Workspace.WorkspaceFolders && client.WorkspaceFolders?.WorkspaceFolders is [{ } only]) cwd = DirectoryOf(only.Uri);
        else if (client.RootUri.DocumentUri is { } rootUri) cwd = DirectoryOf(new URI(rootUri));
        else if (client.RootPath?.String is { } rootPath && TsPathUtil.PathIsAbsolute(rootPath)) cwd = TsPathUtil.RootedDirectoryPathFromAbsolute(rootPath);

        CanWatchFiles = FindWatcher();
        _session = new Session(new SessionInit
        {
            BackgroundCtx = LsProtoUtil.WithClientCapabilities(_background, _clientCapabilities),
            Options = new SessionOptions
            {
                CurrentDirectory = cwd,
                DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
                TypingsLocation = _options.TypingsLocation,
                PositionEncoding = _positionEncoding,
                WatchEnabled = CanWatchFiles,
                LoggingEnabled = true,
                TelemetryEnabled = _isTelemetryEnabled,
                DebounceDelay = s_debounceDelay,
                PushDiagnosticsEnabled = !(_initializationOptions.DisablePushDiagnostics ?? false),
                RunExternalCode = _initializationOptions.RunExternalCode ?? false,
                InitialWorkspaceRoots = roots,
                InitialWorkspaceFolders = [.. folders],
            },
            FS = _options.FS,
            Logger = _logger,
            Client = this,
            NpmExecutor = _options.NpmExecutor,
            Spawner = ContentMapperSpawner(_options.Spawner, _initializationOptions),
            ContentMapperLogger = LogContentMapper,
            ParseCache = _options.ParseCache,
            ReleaseMemory = _heapTrimmer is { } trimmer ? trimmer.StartIdleTime : null,
            Time = _options.Time,
        });

        (UserPreferences? preferences, Exception? err) = RequestConfiguration(ctx);
        if (err is not null) return err;
        _session.Configure(preferences!);

        (_, err) = SendClientRequest(ctx, Methods.ClientRegisterCapabilityInfo, new RegistrationParams
        {
            Registrations =
            [
                new Registration
                {
                    Id = "typescript-config-watch-id",
                    RegisterOptions = RegisterOptions.WorkspaceDidChangeConfiguration(new DidChangeConfigurationRegistrationOptions
                    {
                        Section = new string[] { "js/ts", "typescript", "javascript", "editor" },
                    }),
                },
            ],
        });
        if (err is not null) return GoErrors.Errorf("failed to register configuration change watcher: " + err.Message, err);

        if (_inferredOptions is not null) _session.DidChangeCompilerOptionsForInferredProjects(_background, _inferredOptions);
        _session.StartPerformanceTelemetry();
        _initComplete.TrySetResult();
        return null;
    }

    private static RootedDirectoryPath DirectoryOf(URI uri) => TsPathUtil.RootedDirectoryPathFromPath(new DocumentUri(uri).Path());

    private static RootedDirectoryPath[] getInitialWorkspaceRoots(InitializeParams @params)
    {
        var workspaceRoots = new List<RootedDirectoryPath>();
        if (@params.WorkspaceFolders?.WorkspaceFolders is { } folders)
        {
            foreach (LsProto.WorkspaceFolder folder in folders)
            {
                if (folder.Uri.ToString().StartsWith("file://", StringComparison.Ordinal)) workspaceRoots.Add(DirectoryOf(folder.Uri));
            }
        }
        else if (@params.RootUri.DocumentUri is { } rootUri && rootUri.ToString().StartsWith("file://", StringComparison.Ordinal)) workspaceRoots.Add(DirectoryOf(new URI(rootUri)));
        else if (@params.RootPath?.String is { } rootPath && TsPathUtil.PathIsAbsolute(rootPath)) workspaceRoots.Add(TsPathUtil.RootedDirectoryPathFromAbsolute(rootPath));
        return [.. workspaceRoots];
    }

    // ---- watching files ----------------------------------------------------------------------------------------

    internal bool CanWatchFiles { get; private set; }

    private bool FindWatcher()
    {
        if (_clientCapabilities.Workspace.DidChangeWatchedFiles.DynamicRegistration)
        {
            _logger.Log("file watching: using LSP client-side watching (client supports dynamic registration)");
            return true;
        }
        if (FsWatchUtil.Default().HasFastRecursiveBackend())
        {
            // The client cannot watch files itself, but the builtin watcher has a
            // backend with efficient recursive watching (Windows or FSEvents), so
            // fall back to watching files in-process.
            _logger.Log("file watching: using builtin in-process watcher (client lacks dynamic watch registration)");
            _builtinWatcher = new LspFileWatcher(_options.FS, changes => _queue.Put((null, () =>
            {
                if (!_isShutDown) _session?.DidChangeWatchedFiles(changes);
            })), _logger);
            return true;
        }
        _logger.Log("file watching: disabled (client lacks dynamic watch registration and builtin watcher backend is not fast-recursive)");
        return false;
    }

    public Exception? WatchFiles(Context ctx, WatcherID watcher, FileSystemWatcher[] watchers)
    {
        string id = watcher.ToString();
        if (!CanWatchFiles) return null;
        Exception? err;
        if (_builtinWatcher is not null) err = _builtinWatcher.WatchFiles(id, watchers);
        else
        {
            (_, err) = SendClientRequest(ctx, Methods.ClientRegisterCapabilityInfo, new RegistrationParams
            {
                Registrations = [new Registration { Id = id, RegisterOptions = RegisterOptions.WorkspaceDidChangeWatchedFiles(new DidChangeWatchedFilesRegistrationOptions { Watchers = watchers }) }],
            });
        }
        return err is null ? null : GoErrors.Errorf("failed to register file watcher: " + err.Message, err);
    }

    public Exception? UnwatchFiles(Context ctx, WatcherID watcher)
    {
        string id = watcher.ToString();
        if (!CanWatchFiles) return null;
        Exception? err;
        if (_builtinWatcher is not null) err = _builtinWatcher.UnwatchFiles(id);
        else
        {
            (_, err) = SendClientRequest(ctx, Methods.ClientUnregisterCapabilityInfo, new UnregistrationParams
            {
                Unregisterations = [new Unregistration { Id = id, Method = "workspace/didChangeWatchedFiles" }],
            });
        }
        return err is null ? null : GoErrors.Errorf("failed to unregister file watcher: " + err.Message, err);
    }

    // ---- configuration -----------------------------------------------------------------------------------------

    private (UserPreferences? preferences, Exception? err) RequestConfiguration(Context ctx)
    {
        if (!_clientCapabilities.Workspace.Configuration)
        {
            if (_initializationOptions.UserPreferences is not Dictionary<string, object?> preferences) return (UserPreferences.Default, null);
            _logger.Log("received formatting options from initialization");
            return (UserPreferences.ParseUserPreferences(new Dictionary<string, object?> { ["js/ts"] = preferences }), null);
        }
        string[] sections = ["js/ts", "typescript", "javascript", "editor"];
        (ConfigurationResponse configs, Exception? err) = SendClientRequest(ctx, Methods.WorkspaceConfigurationInfo, new ConfigurationParams
        {
            Items = Array.ConvertAll(sections, static section => new ConfigurationItem { Section = section }),
        });
        if (err is not null) return (null, GoErrors.Errorf("configure request failed: " + err.Message, err));
        var config = new Dictionary<string, object?>();
        for (int i = 0; i < sections.Length && i < configs.Items.Length; i++) config[sections[i]] = configs.Items[i];
        _logger.Log("received options from workspace/configuration request:\n" + LspJson.MarshalIndent(configs, "\t"));
        return (UserPreferences.ParseUserPreferences(config), null);
    }

    public void SetLocale(string locale)
    {
        if (locale == "auto") _locale = new StrongLocale(_initLocale);
        else if (LocaleUtil.Parse(locale) is (var parsed, true)) _locale = new StrongLocale(parsed);
    }

    public Locale GetLocale() => _locale.Value;

    // ---- the rest of what a session needs ----------------------------------------------------------------------

    public Exception? RefreshDiagnostics(Context ctx)
    {
        if (!_clientCapabilities.Workspace.Diagnostics.RefreshSupport) return null;
        if (ctx.Err() is { } err) return err;
        SendClientRequestFireAndForget(Methods.WorkspaceDiagnosticRefreshInfo, default);
        return null;
    }

    public Exception? RefreshInlayHints(Context ctx)
    {
        if (_clientCapabilities.Workspace.InlayHint.RefreshSupport) SendClientRequestFireAndForget(Methods.WorkspaceInlayHintRefreshInfo, default);
        return null;
    }

    public Exception? RefreshCodeLens(Context ctx)
    {
        if (_clientCapabilities.Workspace.CodeLens.RefreshSupport) SendClientRequestFireAndForget(Methods.WorkspaceCodeLensRefreshInfo, default);
        return null;
    }

    public Exception? PublishDiagnostics(Context ctx, PublishDiagnosticsParams @params)
    {
        SendNotification(Methods.TextDocumentPublishDiagnosticsInfo, @params);
        return null;
    }

    // Texts identify what goes on. If the locale changes meanwhile, the progress ends with the server only, as in Go.
    public void ProgressStart(DiagnosticMessage message, params object[] args) => _progress?.Start(message.Localize(_locale.Value, args));

    public void ProgressFinish(DiagnosticMessage message, params object[] args) => _progress?.Finish(message.Localize(_locale.Value, args));

    public bool IsActive() => Volatile.Read(ref _lastRequestTime) is var last && (last == 0 || _options.Time.GetElapsedTime(last) <= TimeSpan.FromMinutes(1));

    public Exception? SendTelemetry(Context ctx, TelemetryEvent telemetry)
    {
        if (!_isTelemetryEnabled) throw new InvalidOperationException("SendTelemetry called with telemetry disabled");
        SendNotification(Methods.TelemetryEventInfo, telemetry);
        return null;
    }

    // ---- requests ----------------------------------------------------------------------------------------------

    /// <summary>The part of the request that must run in the order of the messages. The result runs on another thread.</summary>
    private Func<ResponseMessage> StartRequest(Context ctx, RequestMessage request)
    {
        if (_isShutDown || request.Method == Method.Initialize) return Answer(LspErrorCode.InvalidRequest);
        if (_session is not { } session) return Answer(LspErrorCode.ServerNotInitialized);
        if (request.Method == Method.TextDocumentDiagnostic && _initializationOptions.TrackFlakyDiagnostics is { } level and not DiagnosticFlakeLogLevel.Off)
        {
            return StartDiagnosticsTwice(ctx, session, request, level);
        }
        if (RequestHandlers.FindStarter(request.Method) is { } start) return start(session, ctx, request);

        if (request.Method == Method.Shutdown)
        {
            _isShutDown = true;
            _builtinWatcher?.Close();
            CloseApiConnections(waits: true);
            session.Dispose();
            return Success(default(Null));
        }
        if (request.Method == Method.CustomRunGC)
        {
            return () =>
            {
                HeapTrimmer.Collect();
                _logger.Info("GC triggered");
                return ResponseMessage.Success(request.ID, default(Null));
            };
        }
        if (request.Method == Method.CustomProjectInfo)
        {
            (ProjectInfoParams? @params, Exception? err) = request.UnmarshalParams<ProjectInfoParams>();
            if (err is not null) return Answer(err);
            DocumentUri uri = @params!.TextDocument.Uri;
            RootedFilePath config = default;
            try
            {
                (Projects.Project project, _, _) = session.GetLanguageServiceAndProjectsForFile(ctx, uri);
                if (project.Kind == ProjectKind.Configured) config = project.ConfigFileName();
            }
            catch (NoProjectException noProject)
            {
                return Answer(noProject);
            }
            return Success(new ProjectInfoResult { ConfigFilePath = config.AsString() });
        }
        if (request.Method == Method.CustomSetContentMapperContributions)
        {
            (SetContentMapperContributionsParams? @params, Exception? err) = request.UnmarshalParams<SetContentMapperContributionsParams>();
            if (err is not null) return Answer(err);
            (ContentMapperContributions contributions, err) = ParseContentMapperContributions(@params!.Contributions);
            if (err is not null) return Answer(err);
            session.SetContentMapperContributions(_background, contributions, Array.ConvertAll(@params.OpenDocuments ?? [], static document => document.Uri));
            return Success(default(Null));
        }
        if (request.Method == Method.CustomInitializeAPISession)
        {
            (InitializeAPISessionParams? @params, Exception? err) = request.UnmarshalParams<InitializeAPISessionParams>();
            if (err is not null) return Answer(err);
            (InitializeAPISessionResult? result, err) = InitializeApiSession(session, @params!);
            return err is null ? Success(result!) : Answer(err);
        }
        if (request.Method == Method.CustomSaveHeapProfile || request.Method == Method.CustomSaveAllocProfile
            || request.Method == Method.CustomStartCPUProfile || request.Method == Method.CustomStopCPUProfile)
        {
            return Answer(LspErrorCode.RequestFailed.Wrap($"{request.Method} is not supported by this server"));
        }
        _logger.Warn($"unknown method '{request.Method}'");
        return Answer(LspErrorCode.InvalidRequest);

        Func<ResponseMessage> Answer(Exception err) => () => RequestHandlers.Failure(request, err);
        Func<ResponseMessage> Success<TResult>(TResult result) where TResult : ILspValue<TResult> => () => ResponseMessage.Success(request.ID, result);
    }

    /// <summary>
    /// For the search for errors in the checker, whose diagnostics must not depend on what else was asked before.
    /// Go: the second half of <c>handleDocumentDiagnostic</c>.
    /// </summary>
    private Func<ResponseMessage> StartDiagnosticsTwice(Context ctx, Session session, RequestMessage request, DiagnosticFlakeLogLevel level)
    {
        (DocumentDiagnosticParams? @params, Exception? err) = request.UnmarshalParams<DocumentDiagnosticParams>();
        if (err is not null) return () => RequestHandlers.Failure(request, err);
        DocumentUri uri = @params!.TextDocument.Uri;
        ILanguageServiceSession snapshot = new SessionView(session, uri);
        ctx = CoreUtil.WithCheckerLifetime(ctx, CheckerLifetime.Diagnostics);
        return () =>
        {
            using ILanguageServiceSession _ = snapshot;
            LanguageService languageService = snapshot.GetLanguageService(uri);
            (DocumentDiagnosticResponse direct, Exception? err) = languageService.ProvideDiagnostics(ctx, uri);
            if (err is not null) return RequestHandlers.Failure(request, err);
            ResponseMessage response = ResponseMessage.Success(request.ID, direct);
            languageService.GetProgram().Emit(ctx, new EmitOptions { WriteFile = static (_, _, _) => null });
            (DocumentDiagnosticResponse secondary, err) = languageService.ProvideDiagnostics(ctx, uri);
            if (err is not null) return response;
            (Diagnostic[] missingFromPre, Diagnostic[] missingFromPost) = LsProtoUtil.CompareDiagnostics(
                direct.FullDocumentDiagnosticReport!.Items, secondary.FullDocumentDiagnosticReport!.Items);
            if (missingFromPre.Length == 0 && missingFromPost.Length == 0) return response;

            string diff = generateDiagnosticDiffString(missingFromPre, missingFromPost, static diagnostic => diagnostic.AsString());
            _logger.Error(diff);
            if (_isTelemetryEnabled)
            {
                SendFailureTelemetry("textDocument.diagnostic.flakeLog", generateDiagnosticDiffString(missingFromPre, missingFromPost, static diagnostic => diagnostic.CodeAsString()));
            }
            return level == DiagnosticFlakeLogLevel.Panic ? throw new InvalidOperationException("flaky diagnostic(s) logged:\n" + diff) : response;
        };
    }

    internal static string generateDiagnosticDiffString(Diagnostic[] missingFromPre, Diagnostic[] missingFromPost, Func<Diagnostic, string> stringifier)
    {
        var b = new StringBuilder();
        foreach (Diagnostic diagnostic in missingFromPre) b.Append($"Diagnostic {stringifier(diagnostic)} was present after emit but not before emit\n");
        foreach (Diagnostic diagnostic in missingFromPost) b.Append($"Diagnostic {stringifier(diagnostic)} was present before emit but not after emit\n");
        return b.ToString();
    }

    // ---- progress ----------------------------------------------------------------------------------------------

    string IProgressReporter.Title => Diagnostics.Loading.Localize(_locale.Value);

    void IProgressReporter.CreateWorkDoneProgress(string token) =>
        SendClientRequestFireAndForget(Methods.WindowWorkDoneProgressCreateInfo, new WorkDoneProgressCreateParams { Token = token });

    void IProgressReporter.SendProgress(string token, WorkDoneProgressBeginOrReportOrEnd value) =>
        SendNotification(Methods.ProgressInfo, new ProgressParams { Token = token, Value = value });
}
