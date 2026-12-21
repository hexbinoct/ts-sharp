// Ported from TypeScript v7.1.2: tsc/internal/testutil/baseline/baseline.go (Run / writeComparison)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TsSharp.Baselines.Baselines;

/// <summary>
/// Reference baselines (read-only, <c>tsc/testdata/baselines/reference/&lt;suite&gt;/</c>) and local baselines
/// (<c>artifacts/baselines/local/&lt;suite&gt;/</c>, same flat layout). Content is compared and written byte for byte:
/// a string is stored as its UTF-8 bytes, with no newline translation, exactly like Go's os.WriteFile of the
/// baseline text.
/// </summary>
public sealed class BaselineStore
{
    private readonly Dictionary<string, FrozenSet<string>> _referenceFiles = new(StringComparer.Ordinal);

    public BaselineStore(string referenceRoot, string localRoot)
    {
        ReferenceRoot = referenceRoot;
        LocalRoot = localRoot;
    }

    public string ReferenceRoot { get; }
    public string LocalRoot { get; }

    /// <summary>All file names directly in the reference folder of <paramref name="suite"/> (baselines are flat).</summary>
    public FrozenSet<string> ReferenceFiles(string suite)
    {
        lock (_referenceFiles)
        {
            if (!_referenceFiles.TryGetValue(suite, out FrozenSet<string>? set))
            {
                var names = new List<string>();
                string dir = Path.Combine(ReferenceRoot, suite);
                if (Directory.Exists(dir))
                {
                    foreach (string f in Directory.EnumerateFiles(dir)) names.Add(Path.GetFileName(f));
                }
                set = names.ToFrozenSet(StringComparer.Ordinal);
                _referenceFiles[suite] = set;
            }
            return set;
        }
    }

    public bool ReferenceExists(string suite, string fileName) => ReferenceFiles(suite).Contains(fileName);

    /// <summary>Deletes the local folder of a suite (Go: CompilerBaselineRunner.cleanUpLocal).</summary>
    public void CleanLocal(string suite)
    {
        string dir = Path.Combine(LocalRoot, suite);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    /// <summary>
    /// baseline.go writeComparison. <paramref name="actual"/> null means NoContent. Returns true on a match ("pass"):
    /// identical bytes, or NoContent with no reference file. On a mismatch writes the local baseline (or, for
    /// NoContent where a reference exists, an empty "&lt;name&gt;.delete" marker when <paramref name="writeDeleteMarkers"/>).
    /// </summary>
    public bool Compare(string suite, string fileName, string? actual, bool writeDeleteMarkers)
    {
        actual ??= BaselineText.NoContent;
        if (actual.Length == 0) throw new InvalidOperationException("the generated content was \"\". Return null (NoContent) if no baselining is required.");
        bool foundExpected = ReferenceExists(suite, fileName);
        byte[] actualBytes = Encoding.UTF8.GetBytes(actual);
        if (foundExpected)
        {
            byte[] expected = File.ReadAllBytes(Path.Combine(ReferenceRoot, suite, fileName));
            if (expected.AsSpan().SequenceEqual(actualBytes) && actual != BaselineText.NoContent) return true;
        }
        else if (actual == BaselineText.NoContent)
        {
            return true;
        }

        string local = Path.Combine(LocalRoot, suite, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        if (actual == BaselineText.NoContent)
        {
            if (writeDeleteMarkers) File.WriteAllBytes(local + ".delete", []);
            return false;
        }
        File.WriteAllBytes(local, actualBytes);
        return false;
    }
}
