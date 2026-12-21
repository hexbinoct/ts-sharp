using System;
using System.IO;

namespace TsSharp.Generators;

// Minimal dispatcher. All generator logic lives in the per-generator static classes.
//   dotnet run --project tools/TsSharp.Generators -- diagnostics [--reference <TypeScript checkout>] [--out <repo root>]
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: TsSharp.Generators <diagnostics> [--reference <TypeScript checkout>] [--out <repo root>]");
            return 2;
        }

        string? reference = null;
        string? outRoot = null;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--reference" when i + 1 < args.Length: reference = args[++i]; break;
                case "--out" when i + 1 < args.Length: outRoot = args[++i]; break;
                default:
                    Console.Error.WriteLine("unknown argument: " + args[i]);
                    return 2;
            }
        }

        reference ??= FindUp(Path.Combine("external", "TypeScript"), directory: true);
        outRoot ??= Path.GetDirectoryName(FindUp("TsSharp.slnx", directory: false) ?? "");
        if (reference is null || string.IsNullOrEmpty(outRoot))
        {
            Console.Error.WriteLine("could not locate the reference checkout or the repo root; pass --reference and --out");
            return 2;
        }

        try
        {
            switch (args[0])
            {
                case "diagnostics":
                    DiagnosticsGenerator.Generate(reference, outRoot);
                    return 0;
                default:
                    Console.Error.WriteLine("unknown generator: " + args[0]);
                    return 2;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    private static string? FindUp(string relative, bool directory)
    {
        for (string? dir = Directory.GetCurrentDirectory(); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, relative);
            if (directory ? Directory.Exists(candidate) : File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
