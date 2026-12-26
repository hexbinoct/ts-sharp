using System;
using System.Text.RegularExpressions;
using TsSharp.Baselines.Baselines;
using TsSharp.Baselines.Commands;

namespace TsSharp.Baselines;

/// <summary>
/// ts-sharp baseline runner: mirrors tsgo's compiler test runner (tsc/internal/testrunner) over the compiler and
/// conformance suites of the reference checkout.
/// </summary>
public static class Program
{
    private const string Usage = """
        usage: TsSharp.Baselines <command> [options]

        commands:
          run              produce baselines for every configured test and compare with the reference;
                           writes artifacts/baselines/local/, artifacts/scoreboard.json and docs/SCOREBOARD.md
          validate-names   check that every reference baseline file is accounted for by our test enumeration,
                           configuration expansion and naming (and, if present, agrees with the Go oracle)
          list             print every configured test name and status
          check-bundled    verify the embedded lib files (TsSharp.Bundled) equal the reference's bundled libs
          dump             write scanner/parser dumps in the Go oracle's format (dump --help for its options)
          check-parents    check every node's Parent over the dump inputs (check-parents --help for its options)
          check-reparse    edit files at random, and check that the parser that knows the text before gives the
                           same as the one that does not: check-reparse <dirs or files> [--edits n] [--seed n]
          tsc              run the tsc execute baselines (testdata/baselines/reference/tsc) and compare them
                           byte-exactly (tsc --help for its options)
          encode           hash the binary syntax trees of the files named on stdin (scripts/encoder_diff.py)
          program          build every configured test's Program and compare with the oracle's program dumps (M3 gate;
                           program --help for its options)

        options:
          --reference <path>     reference TypeScript checkout (default: <repo>/external/TypeScript, or the main
                                 checkout's when running in a git worktree)
          --filter <regex>       only tests whose "<suite>/<relative path>" matches (scoreboard is not written)
          --suite <name>         compiler or conformance (repeatable; default both)
          --kinds <list>         comma-separated: errors,contentmapper,js,jsmap,sourcemap,types,symbols,trace
          --max-parallel <n>     degree of parallelism (default: processor count)
          --write-delete-markers write <name>.delete when we produce nothing but a reference exists (like tsgo)
          --show <n>             examples to print per problem group in validate-names (default 20)
          --oracle <dir>         oracle output to cross-check in validate-names (default artifacts/oracle)
          --producer <name>      run: compiler (default: compile with ts-sharp) or null (produce nothing)
          --timeout <seconds>    run: time a test file may take before its slots are recorded as crashes (default 120)
          --progress             run: print progress to stderr
          --no-scoreboard        run: do not rewrite artifacts/scoreboard.json and docs/SCOREBOARD.md
        """;

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        string command = args[0];
        if (command == "dump") return Dump.DumpCommand.Execute(args.AsSpan(1));
        if (command == "check-parents") return Dump.CheckParentsCommand.Execute(args.AsSpan(1));
        if (command == "check-reparse") return Dump.CheckReparseCommand.Execute(args.AsSpan(1));
        if (command == "encode") return Dump.EncodeCommand.Execute(args.AsSpan(1));
        if (command == "program") return Dump.ProgramCommand.Execute(args.AsSpan(1));
        if (command == "tsc") return Tsc.TscCommand.Execute(args.AsSpan(1));
        var options = new RunOptions();
        try
        {
            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
                switch (a)
                {
                    case "--reference": options.Reference = Next(); break;
                    case "--filter": options.Filter = new Regex(Next(), RegexOptions.CultureInvariant); break;
                    case "--suite": options.Suites.Add(Next()); break;
                    case "--kinds": options.Kinds.UnionWith(BaselineKinds.ParseList(Next())); break;
                    case "--max-parallel": options.MaxParallel = Math.Max(1, int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture)); break;
                    case "--write-delete-markers": options.WriteDeleteMarkers = true; break;
                    case "--show": options.ShowFirst = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--oracle": options.OracleDir = Next(); break;
                    case "--producer": options.Producer = Next(); break;
                    case "--timeout": options.TimeoutSeconds = Math.Max(1, int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture)); break;
                    case "--progress": options.Progress = true; break;
                    case "--no-scoreboard": options.WriteScoreboard = false; break;
                    default: throw new ArgumentException($"unknown option {a}");
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        RunContext ctx = RunContext.Create(options);
        Console.WriteLine($"reference: {ctx.ReferencePath}");
        return command switch
        {
            "run" => options.Producer switch
            {
                "null" => RunCommand.Execute(ctx, new NullBaselineProducer()),
                "compiler" => RunCommand.Execute(ctx, new CompilerBaselineProducer(ctx.TestDataPath)),
                _ => Fail($"unknown producer {options.Producer}"),
            },
            "validate-names" => ValidateNamesCommand.Execute(ctx),
            "list" => ListCommand.Execute(ctx),
            "check-bundled" => CheckBundledCommand.Execute(ctx),
            _ => Fail($"unknown command {command}"),
        };
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine(Usage);
        return 2;
    }
}
