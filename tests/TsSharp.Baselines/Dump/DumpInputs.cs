using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TsSharp.Baselines.Harness;
using TsSharp.Baselines.Infrastructure;
using TsSharp.Bundled;
using TsSharp.Core;

namespace TsSharp.Baselines.Dump;

/// <summary>One line of an oracle manifest (docs/ORACLE.md "manifest").</summary>
internal readonly record struct ManifestEntry(string FileName, ScriptKind ScriptKind, bool Jsx, bool Force, int Length);

/// <summary>
/// Resolves the text of every parse input the way the Go oracle's harness builds its VFS (tools/oracle/harness.go):
/// test units at <c>GetNormalizedAbsolutePath(unit name, currentDirectory)</c> (for every configuration), symlinks
/// resolved to their targets, <c>/.lib/...</c> from <c>tsc/testdata/tests/lib</c> and <c>bundled:///libs/...</c>
/// from TsSharp.Bundled, <c>/.files/...</c> from the directory given to the oracle with -files.
/// </summary>
internal sealed class DumpInputs(string testDataPath, string? filesPath = null)
{
    private readonly ConcurrentDictionary<string, string?> _libFiles = new(StringComparer.Ordinal);

    public static List<ManifestEntry> ReadManifest(string path)
    {
        var result = new List<ManifestEntry>();
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.Length == 0) continue;
            string[] p = line.Split('\t');
            if (p.Length != 5) throw new FormatException($"{path}: bad manifest line \"{line}\"");
            result.Add(new ManifestEntry(p[0], ParseScriptKind(p[1]), p[2] == "1", p[3] == "1",
                int.Parse(p[4], NumberStyles.None, CultureInfo.InvariantCulture)));
        }
        return result;
    }

    private static ScriptKind ParseScriptKind(string s) => s switch
    {
        "JS" => ScriptKind.JS,
        "JSX" => ScriptKind.JSX,
        "TS" => ScriptKind.TS,
        "TSX" => ScriptKind.TSX,
        "JSON" => ScriptKind.JSON,
        "Unknown" => ScriptKind.Unknown,
        _ => throw new FormatException("unknown ScriptKind " + s),
    };

    /// <summary>The files of a test's VFS (every configuration's units; later units win, like the harness's map
    /// assignment) and its symlinks (link → target, both absolute).</summary>
    public sealed class TestFiles
    {
        public readonly Dictionary<string, string> Files = new(StringComparer.Ordinal);
        public readonly List<KeyValuePair<string, string>> Symlinks = [];
    }

    public static TestFiles CollectFiles(CompilerTestCase c)
    {
        var tf = new TestFiles();
        var seenLinks = new HashSet<string>(StringComparer.Ordinal);
        foreach (ConfiguredTest t in c.Configurations)
        {
            string cwd = t.CurrentDirectory;
            foreach (TestUnit u in t.Units) tf.Files[HarnessPath.GetNormalizedAbsolutePath(u.Name, cwd)] = u.Content;
            if (t.TsConfigUnit is TestUnit cfg) tf.Files.TryAdd(HarnessPath.GetNormalizedAbsolutePath(cfg.Name, cwd), cfg.Content);
            foreach ((string src, string target) in t.Symlinks)
            {
                string from = HarnessPath.GetNormalizedAbsolutePath(src, cwd);
                if (seenLinks.Add(from)) tf.Symlinks.Add(new(from, HarnessPath.GetNormalizedAbsolutePath(target, cwd)));
            }
        }
        return tf;
    }

    /// <summary>The text of <paramref name="fileName"/>, or null if we cannot find it.</summary>
    public string? Resolve(string fileName, TestFiles? files)
    {
        if (BundledUtil.IsBundled(fileName)) return BundledUtil.TryReadFile(fileName, out string text) ? text : null;
        if (fileName.StartsWith("/.files/", StringComparison.Ordinal))
        {
            return filesPath is null ? null : GoText.ReadFile(filesPath + "/" + fileName["/.files/".Length..]);
        }
        if (fileName.StartsWith("/.lib/", StringComparison.Ordinal))
        {
            // The /.lib folder is only mounted when the test uses it, and test units never live there.
            return _libFiles.GetOrAdd(fileName, static (name, root) =>
            {
                string path = root + "/tests/lib/" + name["/.lib/".Length..];
                return File.Exists(path) ? GoText.ReadFile(path) : null;
            }, testDataPath);
        }
        if (files is null) return null;
        string current = fileName;
        for (int hop = 0; hop < 16; hop++)
        {
            if (files.Files.TryGetValue(current, out string? content)) return content;
            string? next = null;
            int best = -1;
            foreach ((string link, string target) in files.Symlinks)
            {
                // the longest link that is the path itself or one of its ancestor directories
                if (link.Length > best && (current == link || (current.StartsWith(link, StringComparison.Ordinal) && current.Length > link.Length && current[link.Length] == '/')))
                {
                    best = link.Length;
                    next = target + current[link.Length..];
                }
            }
            if (next is null) return null;
            current = next;
        }
        return null;
    }
}
