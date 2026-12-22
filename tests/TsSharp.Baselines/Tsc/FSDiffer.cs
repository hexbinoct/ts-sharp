// Ported from TypeScript v7.1.2: tsc/internal/testutil/fsbaselineutil/differ.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.IoVfs;
using TsSharp.Vfs.VfsTest;

namespace TsSharp.Baselines.Tsc;

/// <summary>Go: <c>fsbaselineutil.DiffEntry</c>.</summary>
public sealed class DiffEntry
{
    public string Content = "";
    public DateTime MTime;
    public bool IsWritten;
    public string SymlinkTarget = "";
}

/// <summary>Go: <c>fsbaselineutil.Snapshot</c>.</summary>
public sealed class FsSnapshot
{
    public Dictionary<string, DiffEntry> Snap;
    public SyncSet<RootedPath> DefaultLibs;
}

/// <summary>Go: <c>fsbaselineutil.FileChange</c>. FileChange represents a filesystem change detected between snapshots.</summary>
public struct FileChange
{
    public string Path;
    public bool Deleted;
}

/// <summary>Go: <c>fsbaselineutil.FSDiffer</c>.</summary>
public sealed class FSDiffer
{
    public IFsWithSys FS;
    public Func<SyncSet<RootedPath>> DefaultLibs;
    public Func<SyncSet<RootedFilePath>> WrittenFiles;
    public Action ResetWrittenFiles;

    private FsSnapshot serializedDiff;

    public MapFS MapFs() => (MapFS)FS.FSys();

    public FsSnapshot SerializedDiff() => serializedDiff;

    public void BaselineFSwithDiff(StringBuilder baseline)
    {
        // todo: baselines the entire fs, possibly doesn't correctly diff all cases of emitted files, since emit isn't fully implemented and doesn't always emit the same way as strada
        var snap = new Dictionary<string, DiffEntry>(StringComparer.Ordinal);

        var diffs = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (path, file) in MapFs().Entries())
        {
            if ((file.Mode & FileMode.ModeSymlink) != 0)
            {
                var (target, ok) = MapFs().GetTargetOfSymlink(path);
                if (!ok)
                {
                    throw new InvalidOperationException("Failed to resolve symlink target: " + path);
                }
                var newEntry = new DiffEntry { SymlinkTarget = target };
                snap[path] = newEntry;
                addFsEntryDiff(diffs, newEntry, path);
                continue;
            }
            else if ((file.Mode & FileMode.ModeType) == 0)
            {
                string content = SanitizeInternalSymbolName(Encoding.UTF8.GetString(file.Data));
                var newEntry = new DiffEntry
                {
                    Content = content,
                    MTime = file.ModTime,
                    IsWritten = WrittenFiles().Has(TsPathUtil.RootedFilePathFromNormalized(path)),
                };
                snap[path] = newEntry;
                addFsEntryDiff(diffs, newEntry, path);
            }
        }
        if (serializedDiff != null)
        {
            foreach (var path in serializedDiff.Snap.Keys)
            {
                if (MapFs().GetFileInfo(path) == null)
                {
                    // report deleted
                    addFsEntryDiff(diffs, null, path);
                }
            }
        }
        var defaultLibs = new SyncSet<RootedPath>();
        var currentDefaultLibs = DefaultLibs?.Invoke();
        currentDefaultLibs?.Range(libPath =>
        {
            defaultLibs.Add(libPath);
            return true;
        });
        serializedDiff = new FsSnapshot
        {
            Snap = snap,
            DefaultLibs = defaultLibs,
        };
        var diffKeys = new string[diffs.Count];
        diffs.Keys.CopyTo(diffKeys, 0);
        GoSort.SortFunc<string>(diffKeys, static (a, b) => StringUtil.CompareCodePoints(a, b));
        foreach (var path in diffKeys)
        {
            baseline.Append("//// [").Append(path).Append("] ").Append(diffs[path]).Append('\n');
        }
        baseline.Append('\n');
        ResetWrittenFiles(); // Reset written files after baseline
    }

    /// <summary>Go: <c>(*FSDiffer).ChangedPaths</c>.</summary>
    public List<FileChange> ChangedPaths()
    {
        if (serializedDiff == null)
        {
            return null;
        }

        List<FileChange> changes = null;
        var oldSnap = serializedDiff;

        // Check current files against previous snapshot.
        foreach (var (path, file) in MapFs().Entries())
        {
            if ((file.Mode & FileMode.ModeSymlink) != 0 || (file.Mode & FileMode.ModeType) != 0)
            {
                continue;
            }
            if (!oldSnap.Snap.TryGetValue(path, out var old))
            {
                // New file.
                (changes ??= []).Add(new FileChange { Path = path });
            }
            else if (Encoding.UTF8.GetString(file.Data) != old.Content || file.ModTime != old.MTime)
            {
                // Modified or touched file.
                (changes ??= []).Add(new FileChange { Path = path });
            }
        }

        // Check for deleted files.
        foreach (var path in oldSnap.Snap.Keys)
        {
            if (MapFs().GetFileInfo(path) == null)
            {
                (changes ??= []).Add(new FileChange { Path = path, Deleted = true });
            }
        }

        return changes;
    }

    private static readonly Regex internalSymbolRegex = new("\uFFFD@[^@]+@[0-9]+", RegexOptions.CultureInvariant);

    /// <summary>
    /// Replaces internal symbol names of shape \uFFFD@symbolName@123 with \uFFFD@symbolName@&lt;symbolId&gt;
    /// to avoid baselining differences in symbol ids, which can change between runs.
    /// </summary>
    public static string SanitizeInternalSymbolName(string s)
    {
        if (!s.Contains("\uFFFD@", StringComparison.Ordinal))
        {
            return s;
        }
        return internalSymbolRegex.Replace(s, match =>
        {
            int idStart = match.Value.LastIndexOf('@');
            return match.Value[..idStart] + "@<symbolId>";
        });
    }

    private void addFsEntryDiff(Dictionary<string, string> diffs, DiffEntry newDirContent, string path)
    {
        DiffEntry oldDirContent = null;
        SyncSet<RootedPath> defaultLibs = null;
        if (serializedDiff != null)
        {
            serializedDiff.Snap.TryGetValue(path, out oldDirContent);
            defaultLibs = serializedDiff.DefaultLibs;
        }
        var rootedPath = TsPathUtil.RootedPathFromNormalized(path);
        var currentDefaultLibs = DefaultLibs?.Invoke();
        // todo handle more cases of fs changes
        if (oldDirContent == null)
        {
            if (currentDefaultLibs == null || !currentDefaultLibs.Has(rootedPath))
            {
                if (newDirContent.SymlinkTarget != "")
                {
                    diffs[path] = "-> " + newDirContent.SymlinkTarget + " *new*";
                }
                else
                {
                    diffs[path] = "*new* \n" + newDirContent.Content;
                }
            }
        }
        else if (newDirContent == null)
        {
            diffs[path] = "*deleted*";
        }
        else if (newDirContent.Content != oldDirContent.Content)
        {
            diffs[path] = "*modified* \n" + newDirContent.Content;
        }
        else if (newDirContent.IsWritten)
        {
            diffs[path] = "*rewrite with same content*";
        }
        else if (newDirContent.MTime != oldDirContent.MTime)
        {
            diffs[path] = "*mTime changed*";
        }
        else if (defaultLibs != null && defaultLibs.Has(rootedPath) && currentDefaultLibs != null && !currentDefaultLibs.Has(rootedPath))
        {
            // Lib file that was read
            diffs[path] = "*Lib*\n" + newDirContent.Content;
        }
    }
}
