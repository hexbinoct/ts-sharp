// Test helpers for the tsoptions tests.
//   - MapFS stands for vfstest.FromMap (tsoptionstest.NewVFS) until the vfs lane is on main; it covers the members the
//     tsoptions tests use (file reads and existence checks).
//   - ParseCommandLineTestWorker is ported from tsc/internal/tsoptions/export_test.go.
// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/export_test.go, tsc/internal/tsoptions/tsoptionstest/vfs.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TsSharp.Collections;
using TsSharp.DiagnosticWriter;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Tests.TsOptions;

/// <summary>A minimal in-memory <see cref="IFS"/> (Go: vfstest.FromMap) keyed by normalized absolute paths.</summary>
internal sealed class MapFS : IFS
{
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly List<string> _paths = [];
    private readonly CaseSensitivity _caseSensitivity;

    public MapFS(Dictionary<string, string> files, CaseSensitivity caseSensitivity)
    {
        _caseSensitivity = caseSensitivity;
        foreach (KeyValuePair<string, string> entry in files)
        {
            _files[Key(entry.Key)] = entry.Value;
            _paths.Add(entry.Key);
        }
    }

    /// <summary>
    /// The file paths in the order Go's <c>vfs.WalkDir</c> visits them from the root: depth first, entries of a
    /// directory sorted by name (bytewise), which is a component-wise comparison of the paths.
    /// </summary>
    public List<string> WalkFiles()
    {
        var result = new List<string>(_paths);
        result.Sort(static (a, b) =>
        {
            string[] x = a.Split('/');
            string[] y = b.Split('/');
            for (int i = 0; i < x.Length && i < y.Length; i++)
            {
                int c = TsSharp.Core.StringUtil.CompareCodePoints(x[i], y[i]);
                if (c != 0)
                {
                    return c;
                }
            }
            return x.Length.CompareTo(y.Length);
        });
        return result;
    }

    private string Key(string path) => _caseSensitivity.Canonicalize(path);

    public CaseSensitivity CaseSensitivity() => _caseSensitivity;

    public bool FileExists(RootedFilePath path) => _files.ContainsKey(Key(path.AsString()));

    public (string contents, bool ok) ReadFile(RootedFilePath path) =>
        _files.TryGetValue(Key(path.AsString()), out string? contents) ? (contents, true) : ("", false);

    public Exception? WriteFile(RootedFilePath path, string data)
    {
        _files[Key(path.AsString())] = data;
        return null;
    }

    public Exception? AppendFile(RootedFilePath path, string data)
    {
        _files[Key(path.AsString())] = (_files.TryGetValue(Key(path.AsString()), out string? old) ? old : "") + data;
        return null;
    }

    public Exception? Remove(RootedPath path)
    {
        _files.Remove(Key(path.AsString()));
        return null;
    }

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => null;

    public bool DirectoryExists(RootedDirectoryPath path)
    {
        string prefix = Key(path.AsString()).TrimEnd('/') + "/";
        foreach (string key in _files.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => throw new NotImplementedException("MapFS.GetAccessibleEntries");

    public IFileInfo? Stat(RootedPath path) => throw new NotImplementedException("MapFS.Stat");

    public RootedPath Realpath(RootedPath path) => path;
}

/// <summary>Go: <c>tsoptions.TestCommandLineParser</c> (export_test.go).</summary>
internal sealed class TestCommandLineParser
{
    public IFS? Fs;
    public ParseCommandLineWorkerDiagnostics WorkerDiagnostics = null!;
    public List<string> FileNames = [];
    public OrderedMap<string, object?> Options = new();
    public List<Diagnostic> Errors = [];
}

internal static class TsOptionsTestUtil
{
    /// <summary>Go: <c>tsoptionstest.NewVFS</c>.</summary>
    public static IFS NewVFS(Dictionary<string, string> files, CaseSensitivity caseSensitivity) => new MapFS(files, caseSensitivity);

    private static ParseCommandLineWorkerDiagnostics GetTestParseCommandLineWorkerDiagnostics(CommandLineOption[]? decls)
    {
        if (decls is null || decls.Length == 0)
        {
            return TsOptionsUtil.CompilerOptionsDidYouMeanDiagnostics;
        }
        return TsOptionsUtil.GetParseCommandLineWorkerDiagnostics(decls);
    }

    /// <summary>Go: <c>tsoptions.ParseCommandLineTestWorker</c> (export_test.go).</summary>
    public static TestCommandLineParser ParseCommandLineTestWorker(
        CommandLineOption[]? decls,
        string[] commandLine,
        IFS fs,
        RootedDirectoryPath currentDirectory)
    {
        var parser = new CommandLineParser
        {
            Fs = fs,
            CurrentDirectory = currentDirectory,
            WorkerDiagnostics = TsOptionsUtil.CompilerOptionsDidYouMeanDiagnostics,
            FileNames = [],
            Options = new OrderedMap<string, object?>(),
            Errors = [],
        };
        if (decls is not null && decls.Length != 0)
        {
            parser.WorkerDiagnostics = GetTestParseCommandLineWorkerDiagnostics(decls);
        }

        parser.OptionsMap = TsOptionsUtil.GetNameMapFromList(parser.OptionsDeclarations());
        parser.ParseStrings(commandLine);
        return new TestCommandLineParser
        {
            Fs = fs,
            WorkerDiagnostics = parser.WorkerDiagnostics,
            FileNames = parser.FileNames,
            Options = parser.Options,
            Errors = parser.Errors,
        };
    }

    /// <summary>Go: <c>diagnosticwriter.WriteFormatDiagnostics(&amp;b, diagnosticwriter.FromASTDiagnostics(diags), &amp;FormattingOptions{NewLine: "\n"})</c>.</summary>
    public static void WriteFormatDiagnostics(StringBuilder output, List<Diagnostic> diagnostics)
    {
        using var writer = new StringWriter(output);
        DiagnosticWriterUtil.WriteFormatDiagnostics(
            writer,
            DiagnosticWriterUtil.FromASTDiagnostics(CollectionsMarshal.AsSpan(diagnostics)),
            new FormattingOptions { NewLine = "\n" });
    }

    /// <summary>The tsgo test data directory (Go: <c>repo.TestDataPath()</c>), or a skip when the reference is missing.</summary>
    public static string TestDataPath()
    {
        string? root = ReferencePaths.TypeScriptRoot();
        string? path = root is null ? null : Path.Combine(root, "tsc", "testdata");
        if (path is null || !Directory.Exists(path))
        {
            Assert.Skip("tsc/testdata not found (external/TypeScript checkout missing)");
        }
        return path;
    }

    /// <summary>
    /// Go: <c>baseline.Run(t, fileName, actual, baseline.Options{Subfolder: subfolder})</c> — the reference file must
    /// match byte for byte. A mismatch writes the actual output under artifacts/baselines/local for diffing.
    /// </summary>
    public static void RunBaseline(string fileName, string actual, string subfolder)
    {
        Assert.NotEqual("", actual); // Go panics: return baseline.NoContent if no baselining is required.
        string reference = Path.Combine(TestDataPath(), "baselines", "reference", subfolder, fileName);
        byte[] actualBytes = Encoding.UTF8.GetBytes(actual);
        byte[]? expectedBytes = File.Exists(reference) ? File.ReadAllBytes(reference) : null;
        if (expectedBytes is not null && expectedBytes.AsSpan().SequenceEqual(actualBytes))
        {
            return;
        }
        string local = Path.Combine(LocalBaselineRoot(), subfolder, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        File.WriteAllBytes(local, actualBytes);
        Assert.Fail(expectedBytes is null
            ? $"new baseline created at {local}."
            : $"the baseline file {reference} has changed (actual output written to {local}).");
    }

    private static string LocalBaselineRoot()
    {
        for (string? dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (File.Exists(Path.Combine(dir, "TsSharp.slnx")))
            {
                return Path.Combine(dir, "artifacts", "baselines", "local");
            }
        }
        return Path.Combine(Path.GetTempPath(), "ts-sharp-baselines", "local");
    }

    /// <summary>
    /// Stands for Go's <c>json.Unmarshal(text, &amp;options)</c> followed by <c>assert.DeepEqual</c> of two option structs:
    /// both JSON objects are reduced to the members the Go struct declares (json names of the C# fields of
    /// <paramref name="optionsType"/>), a null member counts as absent (it unmarshals to the zero value), and the rest
    /// must be equal as JSON values.
    /// </summary>
    public static void AssertOptionsJsonEquivalent(string expectedJson, string actualJson, Type optionsType)
    {
        HashSet<string> names = JsonMemberNames(optionsType);
        using JsonDocument expected = JsonDocument.Parse(expectedJson);
        using JsonDocument actual = JsonDocument.Parse(actualJson);
        Dictionary<string, JsonElement> e = Members(expected.RootElement, names);
        Dictionary<string, JsonElement> a = Members(actual.RootElement, names);
        Assert.Equal(Sorted(e.Keys), Sorted(a.Keys));
        foreach (KeyValuePair<string, JsonElement> entry in e)
        {
            Assert.True(JsonElement.DeepEquals(entry.Value, a[entry.Key]), $"option {entry.Key}: expected {entry.Value.GetRawText()}, got {a[entry.Key].GetRawText()}");
        }
    }

    private static List<string> Sorted(IEnumerable<string> keys)
    {
        var list = new List<string>(keys);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static Dictionary<string, JsonElement> Members(JsonElement obj, HashSet<string> names)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (names.Contains(property.Name) && property.Value.ValueKind != JsonValueKind.Null)
            {
                result[property.Name] = property.Value;
            }
        }
        return result;
    }

    private static HashSet<string> JsonMemberNames(Type type)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (System.Reflection.FieldInfo field in type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            // Go json tags are the lowerCamel field names, except ESModuleInterop -> esModuleInterop.
            string name = field.Name == "ESModuleInterop" ? "esModuleInterop" : char.ToLowerInvariant(field.Name[0]) + field.Name[1..];
            names.Add(name);
        }
        return names;
    }
}
