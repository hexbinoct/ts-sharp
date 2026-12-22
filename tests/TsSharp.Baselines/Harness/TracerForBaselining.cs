// Ported from TypeScript v7.1.2: tsc/internal/testutil/harnessutil/harnessutil.go (TracerForBaselining)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.TsPath;

namespace TsSharp.Baselines.Harness;

/// <summary>Go: <c>harnessutil.TracerForBaselining</c>.</summary>
public sealed class TracerForBaselining
{
    private readonly RootedDirectoryPath _currentDirectory;
    private readonly CaseSensitivity _caseSensitivity;
    private Dictionary<PathKey, bool> _packageJsonCache = [];
    private readonly StringBuilder _builder;

    /// <summary>Go: <c>harnessutil.FakeTSVersion</c>.</summary>
    public const string FakeTSVersion = "FakeTSVersion";

    public TracerForBaselining(RootedDirectoryPath currentDirectory, CaseSensitivity caseSensitivity, StringBuilder builder)
    {
        _currentDirectory = currentDirectory;
        _caseSensitivity = caseSensitivity;
        _builder = builder;
    }

    public void Trace(Message msg, object[] args) => TraceWithWriter(_builder, msg.Localize(Locale.Default, args), true);

    public void TraceWithWriter(StringBuilder w, string msg, bool usePackageJsonCache) => w.Append(SanitizeTrace(msg, usePackageJsonCache)).Append('\n');

    private string SanitizeTrace(string msg, bool usePackageJsonCache)
    {
        // Version
        string versionQuoted = "'" + CoreUtil.Version() + "'";
        int vi = msg.IndexOf(versionQuoted, StringComparison.Ordinal);
        if (vi >= 0)
        {
            return string.Concat(msg.AsSpan(0, vi), "'" + FakeTSVersion + "'", msg.AsSpan(vi + versionQuoted.Length));
        }
        // caching of fs in trace to be replaces with non caching version
        const string notExistCached = "' does not exist according to earlier cached lookups.";
        if (msg.EndsWith(notExistCached, StringComparison.Ordinal))
        {
            string str = msg[..^notExistCached.Length];
            string file = str.StartsWith("File '", StringComparison.Ordinal) ? str[6..] : str;
            if (usePackageJsonCache)
            {
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (_packageJsonCache.ContainsKey(filePath))
                {
                    return msg;
                }
                _packageJsonCache[filePath] = false;
            }
            return "File '" + file + "' does not exist.";
        }
        const string existCached = "' exists according to earlier cached lookups.";
        if (msg.EndsWith(existCached, StringComparison.Ordinal))
        {
            string str = msg[..^existCached.Length];
            string file = str.StartsWith("File '", StringComparison.Ordinal) ? str[6..] : str;
            if (usePackageJsonCache)
            {
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (_packageJsonCache.ContainsKey(filePath))
                {
                    return msg;
                }
                _packageJsonCache[filePath] = true;
            }
            return "Found 'package.json' at '" + file + "'.";
        }
        if (usePackageJsonCache)
        {
            const string notExist = "' does not exist.";
            if (msg.EndsWith(notExist, StringComparison.Ordinal))
            {
                string str = msg[..^notExist.Length];
                string file = str.StartsWith("File '", StringComparison.Ordinal) ? str[6..] : str;
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (!_packageJsonCache.ContainsKey(filePath))
                {
                    _packageJsonCache[filePath] = false;
                    return msg;
                }
                return "File '" + file + "' does not exist according to earlier cached lookups.";
            }
            const string found = "Found 'package.json' at '";
            if (msg.StartsWith(found, StringComparison.Ordinal))
            {
                string str = msg[found.Length..];
                string file = str.EndsWith("'.", StringComparison.Ordinal) ? str[..^2] : str;
                var filePath = _caseSensitivity.PathKey(TsPathUtil.ToRootedPath(file, _currentDirectory));
                if (!_packageJsonCache.ContainsKey(filePath))
                {
                    _packageJsonCache[filePath] = true;
                    return msg;
                }
                return "File '" + file + "' exists according to earlier cached lookups.";
            }
        }
        return msg;
    }

    public override string ToString() => _builder.ToString();

    public void Reset() => _packageJsonCache = [];
}
