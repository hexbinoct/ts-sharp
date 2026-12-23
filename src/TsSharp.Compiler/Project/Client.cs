// Ported from TypeScript v7.1.2: tsc/internal/project/client.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using Message = TsSharp.DiagnosticMessages.Message;

namespace TsSharp.Projects;

/// <summary>
/// What a session asks of the editor. The methods wait for the answer; the session calls them from threads that may wait,
/// and several may be called at a time. They return errors instead of throwing.
/// </summary>
public interface Client
{
    Exception? WatchFiles(Context ctx, WatcherID id, FileSystemWatcher[] watchers);
    Exception? UnwatchFiles(Context ctx, WatcherID id);
    Exception? RegisterContentMapperSelectors(Context ctx, ContentMapperSelector[] selectors);
    Exception? RefreshDiagnostics(Context ctx);
    Exception? PublishDiagnostics(Context ctx, PublishDiagnosticsParams @params);
    Exception? RefreshInlayHints(Context ctx);
    Exception? RefreshCodeLens(Context ctx);
    void ProgressStart(Message message, params object[] args);
    void ProgressFinish(Message message, params object[] args);
    Exception? SendTelemetry(Context ctx, TelemetryEvent telemetry);
    bool IsActive();

    /// <summary>SetLocale updates the locale used for diagnostic messages.</summary>
    void SetLocale(string locale);

    /// <summary>GetLocale returns the current display locale for diagnostic messages.</summary>
    Locale GetLocale();
}

/// <param name="Base">Empty for workspace-independent patterns.</param>
/// <param name="Extension">Used for conservative file-operation filters.</param>
public readonly record struct ContentMapperSelector(RootedDirectoryPath Base, string Pattern, string Extension) : IComparable<ContentMapperSelector>
{
    /// <summary>Go: <c>ContentMapperExtensionPattern</c>.</summary>
    public static string ExtensionPattern(string extension) => "**/*" + extension;

    public int CompareTo(ContentMapperSelector other)
    {
        int result = Base.Compare(other.Base);
        if (result == 0) result = StringUtil.CompareCodePoints(Pattern, other.Pattern);
        return result != 0 ? result : StringUtil.CompareCodePoints(Extension, other.Extension);
    }
}
