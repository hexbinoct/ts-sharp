using System;
using System.Diagnostics;
using System.IO;

namespace TsSharp.Baselines.Infrastructure;

/// <summary>
/// Locates the ts-sharp repository root and the read-only reference TypeScript checkout.
/// Same resolution order as scripts/tsref.py:
/// explicit <c>--reference</c>, then <c>&lt;repo&gt;/external/TypeScript</c>, then the main checkout's
/// <c>external/TypeScript</c> (parent of <c>git rev-parse --path-format=absolute --git-common-dir</c>), which is
/// what a git worktree needs because <c>external/</c> is git-ignored.
/// </summary>
internal static class ReferenceLocator
{
    public static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? dir = new(start); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "TsSharp.slnx"))) return Normalize(dir.FullName);
            }
        }
        throw new InvalidOperationException("cannot find the ts-sharp repository root (TsSharp.slnx) above " + AppContext.BaseDirectory);
    }

    public static string FindReference(string repoRoot, string? explicitPath)
    {
        if (explicitPath is not null)
        {
            string full = Normalize(Path.GetFullPath(explicitPath));
            if (!IsReference(full)) throw new InvalidOperationException($"--reference {full} does not look like a TypeScript checkout (no tsc/go.mod)");
            return full;
        }
        string local = Normalize(Path.Combine(repoRoot, "external", "TypeScript"));
        if (IsReference(local)) return local;
        string? common = GitCommonDir(repoRoot);
        if (common is not null)
        {
            string? mainRoot = Path.GetDirectoryName(Path.GetFullPath(common.TrimEnd('/', '\\')));
            if (mainRoot is not null)
            {
                string main = Normalize(Path.Combine(mainRoot, "external", "TypeScript"));
                if (IsReference(main)) return main;
            }
        }
        throw new InvalidOperationException($"reference checkout not found at {local} (nor via git common dir); run scripts/fetch_reference.py");
    }

    private static bool IsReference(string path) => File.Exists(Path.Combine(path, "tsc", "go.mod"));

    private static string? GitCommonDir(string repoRoot)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(repoRoot);
            psi.ArgumentList.Add("rev-parse");
            psi.ArgumentList.Add("--path-format=absolute");
            psi.ArgumentList.Add("--git-common-dir");
            using Process? p = Process.Start(psi);
            if (p is null) return null;
            string output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            return p.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    public static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
}
