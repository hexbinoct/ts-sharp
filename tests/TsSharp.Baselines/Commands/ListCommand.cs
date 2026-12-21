using System;
using System.Text;
using TsSharp.Baselines.Harness;

namespace TsSharp.Baselines.Commands;

/// <summary>`list`: one line per configured test: suite, configured name, status.</summary>
public static class ListCommand
{
    public static int Execute(RunContext ctx)
    {
        var sb = new StringBuilder();
        foreach (string suite in ctx.Options.Suites)
        {
            foreach (string file in ctx.EnumerateCases(suite))
            {
                CompilerTestCase c = CompilerTestLoader.Load(ctx.TestDataPath, suite, file);
                if (c.IsSkippedTest)
                {
                    sb.Append($"{suite}\t{c.BaseName}\tskipped-test\n");
                    continue;
                }
                if (c.CaseError is not null)
                {
                    sb.Append($"{suite}\t{c.BaseName}\t{c.CaseError}\n");
                    continue;
                }
                foreach (ConfiguredTest t in c.Configurations)
                {
                    sb.Append($"{suite}\t{t.ConfiguredName}\t{(t.Status == ConfigStatus.Ok ? "ok" : t.StatusReason)}\n");
                }
            }
        }
        Console.Write(sb.ToString());
        return 0;
    }
}
