using System;
using System.IO;
using System.Text;
using TsSharp.Baselines.Infrastructure;
using TsSharp.Fourslash.Comparison;

namespace TsSharp.Fourslash;

/// <summary>Compares results with upstream's reference files (Go: <c>testutil/baseline</c>).</summary>
internal static class BaselineFiles
{
    private static readonly Lazy<string> s_repoRoot = new(ReferenceLocator.FindRepoRoot);

    private static readonly Lazy<string> s_reference = new(static () => ReferenceLocator.FindReference(s_repoRoot.Value, null) + "/tsc/testdata/baselines/reference");

    /// <summary>
    /// The place of results that differ from the reference, with the same names as there. Compare the two directories to see
    /// all differences.
    /// </summary>
    internal static string LocalDirectory => Path.Combine(s_repoRoot.Value, "artifacts", "fourslash", "local");

    /// <summary>Go: <c>baseline.Run</c>.</summary>
    internal static void Compare(T t, string subfolder, string fileName, string actual)
    {
        string reference = Path.Combine(s_reference.Value, subfolder, fileName);
        byte[] actualBytes = Encoding.UTF8.GetBytes(actual);
        byte[]? expectedBytes = File.Exists(reference) ? File.ReadAllBytes(reference) : null;
        string local = Path.Combine(LocalDirectory, subfolder, fileName);
        if (expectedBytes is not null && actualBytes.AsSpan().SequenceEqual(expectedBytes))
        {
            if (File.Exists(local)) File.Delete(local);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        File.WriteAllBytes(local, actualBytes);
        t.Error(expectedBytes is null
            ? $"there is no reference baseline {subfolder}/{fileName}; the result is {local}"
            : $"the baseline {subfolder}/{fileName} has changed; the result is {local}\n{Diff.Text("reference", "local", GoText.Decode(expectedBytes), actual)}");
    }
}
