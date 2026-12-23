// Ported from TypeScript v7.1.2: tsc/internal/fourslash/statebaseline.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Baselines.Tsc;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs.IoVfs;
using CompilerProgram = TsSharp.Compiling.Program;

namespace TsSharp.Fourslash;

/// <summary>What a test with <c>@stateBaseline</c> writes down: all messages, and how each changes the projects of the session.</summary>
internal sealed class stateBaseline
{
    internal readonly StringBuilder baseline = new();
    private readonly FSDiffer fsDiffer;
    private bool isInitialized;

    private Dictionary<string, CompilerProgram?> serializedProjects = [];
    private Dictionary<string, openFileInfo> serializedOpenFiles = [];
    private ConfigFileRegistry? serializedConfigFileRegistry;

    private sealed record openFileInfo(string defaultProjectName, string[] allProjects);

    internal stateBaseline(IFsWithSys fsFromMap)
    {
        var noFiles = new SyncSet<RootedFilePath>();
        fsDiffer = new FSDiffer { FS = fsFromMap, WrittenFiles = () => noFiles, ResetWrittenFiles = static () => { } };
        baseline.Append($"CaseSensitivity: {(fsFromMap.CaseSensitivity() == CaseSensitivity.CaseSensitive ? "true" : "false")}\n");
        fsDiffer.BaselineFSwithDiff(baseline);
    }

    internal void AddMessage(Method method, ILspWritable? @params)
    {
        baseline.Append("\n{\n  \"method\": \"").Append(method.ToString()).Append('"');
        if (@params is not null) baseline.Append(",\n  \"params\": ").Append(LspJson.MarshalIndent(@params, "  ").Replace("\n", "\n  ", StringComparison.Ordinal));
        baseline.Append("\n}\n");
        isInitialized = true;
    }

    internal void AddState(Session session, IEnumerable<RootedFilePath> openFiles)
    {
        var builder = new StringBuilder();
        fsDiffer.BaselineFSwithDiff(builder);
        if (string.IsNullOrWhiteSpace(builder.ToString())) builder.Clear();
        if (isInitialized)
        {
            Snapshot snapshot = session.Snapshot();
            printProjectsDiff(snapshot, builder);
            printOpenFilesDiff(snapshot, openFiles, builder);
            printConfigFileRegistryDiff(snapshot.ProjectCollection.ConfigFileRegistry(), builder);
        }
        if (builder.Length > 0) baseline.Append('\n').Append(builder);
    }

    /// <summary>Rows of a key and what happened to it. A key that is added twice keeps its place.</summary>
    private sealed class diffTable(string indent, bool sortKeys = false)
    {
        private readonly OrderedDictionary<string, string> diff = [];

        internal void add(string key, string value) => diff[key] = value;

        internal void print(StringBuilder w, string header)
        {
            if (diff.Count == 0) return;
            if (header != "") w.Append(indent).Append(header).Append('\n');
            var diffKeys = new List<string>(diff.Keys);
            int keyWidth = 0;
            foreach (string key in diffKeys) keyWidth = Math.Max(keyWidth, key.Length);
            if (sortKeys) GoSort.SortFunc(diffKeys, StringUtil.CompareCodePoints);
            foreach (string key in diffKeys) w.Append(indent).Append("  ").Append(key.PadRight(keyWidth + 1)).Append(' ').Append(diff[key]).Append('\n');
        }
    }

    private sealed class diffTableWriter(string header)
    {
        private readonly Dictionary<string, Action<StringBuilder>> diffs = [];

        internal bool HasChange { get; set; }

        internal void add(string key, Action<StringBuilder> print) => diffs[key] = print;

        internal void print(StringBuilder w)
        {
            if (!HasChange) return;
            w.Append(header).Append("::\n");
            var keys = new List<string>(diffs.Keys);
            GoSort.SortFunc(keys, StringUtil.CompareCodePoints);
            foreach (string key in keys) diffs[key](w);
        }
    }

    private const string isModified = "*modified*";

    private static void printSlicesWithDiffTable(StringBuilder w, string header, string[] newSlice, string[]? oldSlice, diffTable table, string topChange, string? defaultEntry = null)
    {
        string[] old = topChange == isModified ? oldSlice! : [];
        foreach (string entry in newSlice)
        {
            string entryChange = entry == defaultEntry ? "(default) " : "";
            if (topChange == isModified && Array.IndexOf(old, entry) < 0) entryChange = "*new*";
            table.add(entry, entryChange);
        }
        foreach (string entry in old)
        {
            if (Array.IndexOf(newSlice, entry) < 0) table.add(entry, "*deleted*");
        }
        table.print(w, header);
    }

    private static string[] sorted<T>(IEnumerable<T>? items) where T : notnull
    {
        var result = new List<string>();
        foreach (T item in items ?? []) result.Add(item is PathKey key ? key.AsString() : item is ID id ? id.String() : item.ToString()!);
        GoSort.SortFunc(result, StringUtil.CompareCodePoints);
        return [.. result];
    }

    private void printProjectsDiff(Snapshot snapshot, StringBuilder w)
    {
        var currentProjects = new Dictionary<string, CompilerProgram?>();
        var projectsDiffTable = new diffTableWriter("Projects");
        foreach (Project project in snapshot.ProjectCollection.Projects())
        {
            string id = project.Id();
            CompilerProgram? program = project.Program;
            currentProjects[id] = program;
            string projectChange = "";
            if (!serializedProjects.TryGetValue(id, out CompilerProgram? oldProgram)) projectChange = "*new*";
            else if (oldProgram != program) projectChange = isModified;
            if (projectChange != "") projectsDiffTable.HasChange = true;

            projectsDiffTable.add(id, w =>
            {
                w.Append($"  [{id}] {projectChange}\n");
                var subDiff = new diffTable("  ");
                foreach (SourceFile file in program?.GetSourceFiles() ?? [])
                {
                    string fileDiff = "";
                    // No need to write "*new*" for files as its obvious
                    string fileName = file.FileName().AsString();
                    if (projectChange == isModified)
                    {
                        if (oldProgram is null)
                        {
                            if (!FourslashTest.isLibFile(fileName)) fileDiff = "*new*";
                        }
                        else if (oldProgram.GetSourceFileByPath(file.PathKey()) is not { } oldFile) fileDiff = "*new*";
                        else if (oldFile != file) fileDiff = isModified;
                    }
                    if (fileDiff != "" || !FourslashTest.isLibFile(fileName)) subDiff.add(fileName, fileDiff);
                }
                if (oldProgram != program)
                {
                    foreach (SourceFile file in oldProgram?.GetSourceFiles() ?? [])
                    {
                        if (program?.GetSourceFileByPath(file.PathKey()) is null) subDiff.add(file.FileName().AsString(), "*deleted*");
                    }
                }
                subDiff.print(w, "");
            });
        }

        foreach ((string projectName, CompilerProgram? program) in serializedProjects)
        {
            if (currentProjects.ContainsKey(projectName)) continue;
            projectsDiffTable.HasChange = true;
            projectsDiffTable.add(projectName, w =>
            {
                w.Append($"  [{projectName}] *deleted*\n");
                var subDiff = new diffTable("  ");
                foreach (SourceFile file in program?.GetSourceFiles() ?? [])
                {
                    if (!FourslashTest.isLibFile(file.FileName().AsString())) subDiff.add(file.FileName().AsString(), "");
                }
                subDiff.print(w, "");
            });
        }
        serializedProjects = currentProjects;
        projectsDiffTable.print(w);
    }

    private void printOpenFilesDiff(Snapshot snapshot, IEnumerable<RootedFilePath> openFiles, StringBuilder w)
    {
        var currentOpenFiles = new Dictionary<string, openFileInfo>();
        var filesDiffTable = new diffTableWriter("Open Files");
        foreach (RootedFilePath openFile in openFiles)
        {
            string fileName = openFile.AsString();
            PathKey path = snapshot.CaseSensitivity().PathKey(openFile.AsPath());
            var allProjects = new List<string>();
            foreach (Project project in snapshot.ProjectCollection.Projects())
            {
                if (project.Program?.GetSourceFileByPath(path) is not null) allProjects.Add(project.Id());
            }
            var newFileInfo = new openFileInfo(snapshot.ProjectCollection.GetDefaultProject(path)?.Id() ?? "", sorted(allProjects));
            currentOpenFiles[fileName] = newFileInfo;
            string openFileChange = "";
            if (!serializedOpenFiles.TryGetValue(fileName, out openFileInfo? oldFileInfo)) openFileChange = "*new*";
            else if (oldFileInfo.defaultProjectName != newFileInfo.defaultProjectName || !oldFileInfo.allProjects.AsSpan().SequenceEqual(newFileInfo.allProjects)) openFileChange = isModified;
            if (openFileChange != "") filesDiffTable.HasChange = true;

            filesDiffTable.add(fileName, w =>
            {
                w.Append($"  [{fileName}] {openFileChange}\n");
                printSlicesWithDiffTable(w, "", newFileInfo.allProjects, oldFileInfo?.allProjects, new diffTable("  ", sortKeys: true), openFileChange, newFileInfo.defaultProjectName);
            });
        }
        foreach (string fileName in serializedOpenFiles.Keys)
        {
            if (currentOpenFiles.ContainsKey(fileName)) continue;
            filesDiffTable.HasChange = true;
            filesDiffTable.add(fileName, w => w.Append($"  [{fileName}] *closed*\n"));
        }
        serializedOpenFiles = currentOpenFiles;
        filesDiffTable.print(w);
    }

    private void printConfigFileRegistryDiff(ConfigFileRegistry? registry, StringBuilder w)
    {
        ConfigFileRegistry? oldRegistry = serializedConfigFileRegistry;
        if (oldRegistry == registry) return;
        serializedConfigFileRegistry = registry;

        var configDiffsTable = new diffTableWriter("Config");
        foreach ((PathKey path, ConfigFileEntry entry) in registry?.configs ?? [])
        {
            ConfigFileEntry? oldEntry = oldRegistry?.configs.GetValueOrDefault(path);
            bool isNew = oldEntry is null;
            (string name, string[] now, string[] before)[] parts =
            [
                ("RetainingProjects:", sorted(entry.retainingProjects), sorted(oldEntry?.retainingProjects)),
                ("RetainingOpenFiles:", sorted(entry.retainingOpenFiles), sorted(oldEntry?.retainingOpenFiles)),
                ("RetainingConfigs:", sorted(entry.retainingConfigs), sorted(oldEntry?.retainingConfigs)),
            ];
            string configChange = isNew ? "*new*" : Array.Exists(parts, static part => !part.now.AsSpan().SequenceEqual(part.before)) ? isModified : "";
            if (configChange != "") configDiffsTable.HasChange = true;
            configDiffsTable.add(path.AsString(), w =>
            {
                w.Append($"  [{entry.fileName.AsString()}] {configChange}\n");
                foreach ((string name, string[] now, string[] before) in parts)
                {
                    string change = configChange == isModified && !now.AsSpan().SequenceEqual(before) ? " " + isModified : "";
                    printSlicesWithDiffTable(w, name + change, now, before, new diffTable("    ", sortKeys: true), configChange);
                }
            });
        }

        var configFileNamesDiffsTable = new diffTableWriter("Config File Names");
        foreach ((PathKey path, ConfigFileNames entry) in registry?.configFileNames ?? [])
        {
            ConfigFileNames? oldEntry = oldRegistry?.configFileNames.GetValueOrDefault(path);
            Dictionary<RootedFilePath, RootedFilePath> ancestors = entry.ancestors ?? [], oldAncestors = oldEntry?.ancestors ?? [];
            bool hasOtherNearest = oldEntry is not null && oldEntry.nearestConfigFileName != entry.nearestConfigFileName;
            bool hasOtherAncestors = oldEntry is not null && !MapUtil.Equal(oldAncestors, ancestors);
            string change = oldEntry is null ? "*new*" : hasOtherNearest || hasOtherAncestors ? isModified : "";
            if (change != "") configFileNamesDiffsTable.HasChange = true;
            configFileNamesDiffsTable.add(path.AsString(), w =>
            {
                w.Append($"  [{path.AsString()}] {change}\n");
                w.Append($"    NearestConfigFileName: {entry.nearestConfigFileName.AsString()}{(hasOtherNearest ? " " + isModified : "")}\n");
                var ancestorDiff = new diffTable("    ", sortKeys: true);
                foreach ((RootedFilePath config, RootedFilePath ancestor) in ancestors)
                {
                    string ancestorChange = change != isModified ? ""
                        : !oldAncestors.TryGetValue(config, out RootedFilePath oldAncestor) ? "*new*"
                        : oldAncestor != ancestor ? isModified : "";
                    ancestorDiff.add(config.AsString(), $"{ancestor.AsString()} {ancestorChange}");
                }
                if (change == isModified)
                {
                    foreach ((RootedFilePath config, RootedFilePath oldAncestor) in oldAncestors)
                    {
                        if (!ancestors.ContainsKey(config)) ancestorDiff.add(config.AsString(), oldAncestor.AsString() + " *deleted*");
                    }
                }
                ancestorDiff.print(w, "Ancestors:" + (hasOtherAncestors ? " " + isModified : ""));
            });
        }

        foreach ((PathKey path, ConfigFileEntry entry) in oldRegistry?.configs ?? [])
        {
            if (registry?.configs.ContainsKey(path) == true) continue;
            configDiffsTable.HasChange = true;
            configDiffsTable.add(path.AsString(), w => w.Append($"  [{entry.fileName.AsString()}] *deleted*\n"));
        }
        foreach (PathKey path in (IEnumerable<PathKey>?)oldRegistry?.configFileNames.Keys ?? [])
        {
            if (registry?.configFileNames.ContainsKey(path) == true) continue;
            configFileNamesDiffsTable.HasChange = true;
            configFileNamesDiffsTable.add(path.AsString(), w => w.Append($"  [{path.AsString()}] *deleted*\n"));
        }
        configDiffsTable.print(w);
        configFileNamesDiffsTable.print(w);
    }
}

internal sealed partial class FourslashTest
{
    /// <summary>Null unless the test asks for it.</summary>
    private readonly stateBaseline? state;

    private void baselineRequestOrNotification(Method method, ILspWritable? @params) => state?.AddMessage(method, @params);

    private void baselineState() => state?.AddState(client.Session, openFiles);

    private void baselineProjectsAfterNotification(T t, RootedFilePath fileName)
    {
        if (state is null) return;
        // Do hover so we have snapshot to check things on!!
        (_, JsonRpc.ResponseError? error) = client.SendRequest(Methods.TextDocumentHoverInfo, new HoverParams { TextDocument = documentOf(fileName) });
        if (error is not null) t.Fatal($"hover request returned error: {error}");
        baselineState();
    }
}
