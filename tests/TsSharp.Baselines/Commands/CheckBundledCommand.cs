using System;
using System.IO;
using System.Text;
using TsSharp.Bundled;

namespace TsSharp.Baselines.Commands;

/// <summary>`check-bundled`: the embedded lib files must be byte-identical to tsc/internal/bundled/libs, and the
/// name list must match the directory.</summary>
public static class CheckBundledCommand
{
    public static int Execute(RunContext ctx)
    {
        string dir = Path.Combine(ctx.ReferencePath, "tsc", "internal", "bundled", "libs");
        string[] onDisk = Directory.GetFiles(dir);
        for (int i = 0; i < onDisk.Length; i++) onDisk[i] = Path.GetFileName(onDisk[i]);
        Array.Sort(onDisk, StringComparer.Ordinal);
        int problems = 0;
        if (string.Join("\n", onDisk) != string.Join("\n", BundledUtil.LibNames))
        {
            Console.WriteLine("lib name list differs from the reference directory; run scripts/sync_bundled_libs.py");
            problems++;
        }
        foreach (string name in BundledUtil.LibNames)
        {
            string? text = BundledUtil.GetLibContents(name);
            string path = Path.Combine(dir, name);
            if (text is null || !File.Exists(path) || !Encoding.UTF8.GetBytes(text).AsSpan().SequenceEqual(File.ReadAllBytes(path)))
            {
                Console.WriteLine($"different: {name}");
                problems++;
            }
        }
        bool pathsOk = BundledUtil.TryReadFile(BundledUtil.LibPath + "/lib.es5.d.ts", out string es5) && es5.Length > 0
            && BundledUtil.FileExists("bundled:///libs/lib.d.ts") && !BundledUtil.FileExists("bundled:///libs/nope.d.ts")
            && BundledUtil.DirectoryExists("bundled:///libs") && BundledUtil.IsBundled("bundled:///libs/lib.d.ts")
            && !BundledUtil.IsBundled("/.lib/react.d.ts");
        if (!pathsOk)
        {
            Console.WriteLine("bundled path helpers misbehave");
            problems++;
        }
        Console.WriteLine(problems == 0 ? $"check-bundled: OK ({BundledUtil.LibNames.Length} libs)" : $"check-bundled: {problems} problem(s)");
        return problems == 0 ? 0 : 1;
    }
}
