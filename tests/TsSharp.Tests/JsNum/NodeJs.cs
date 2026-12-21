// Test helper standing in for tsc/internal/testutil/jstest (SkipIfNoNodeJS / EvalNodeScript) as used by the
// jsnum tests: evaluates a JS expression per input line with Node.js.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace TsSharp.Tests.JsNum;

internal static class NodeJs
{
    private static readonly Lazy<bool> s_available = new(() =>
    {
        try
        {
            var psi = new ProcessStartInfo("node", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var p = Process.Start(psi);
            if (p == null)
            {
                return false;
            }
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    });

    public static void SkipIfNoNodeJS() => Assert.SkipUnless(s_available.Value, "Node.js is not available");

    // Shared prelude: fromBits/toBits convert between 16-hex-digit IEEE bit strings and numbers; str decodes
    // hex-encoded UTF-8.
    private const string Prelude = """
        import fs from 'fs';
        const buf = new ArrayBuffer(8), f64 = new Float64Array(buf), u64 = new BigUint64Array(buf);
        const fromBits = h => { u64[0] = BigInt('0x' + h); return f64[0]; };
        const toBits = x => { f64[0] = x; return u64[0].toString(16).padStart(16, '0'); };
        const str = h => Buffer.from(h, 'hex').toString('utf8');
        const lines = fs.readFileSync(process.argv[2], 'utf8').split('\n');
        lines.pop();
        const out = lines.map(line => { const f = line.split(' '); return String(EXPR); });
        fs.writeFileSync(process.argv[3], out.join('\n') + '\n');
        """;

    /// <summary>
    /// For every input line (space-separated fields available as <c>f[0]</c>, <c>f[1]</c>, ...), evaluates
    /// <paramref name="expression"/> and returns its string value.
    /// </summary>
    public static string[] Eval(string expression, IReadOnlyList<string> lines)
    {
        SkipIfNoNodeJS();
        string dir = Path.Combine(Path.GetTempPath(), "tssharp-jsnum-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string script = Path.Combine(dir, "eval.mjs");
            string input = Path.Combine(dir, "input.txt");
            string output = Path.Combine(dir, "output.txt");
            File.WriteAllText(script, Prelude.Replace("EXPR", expression, StringComparison.Ordinal), new UTF8Encoding(false));
            var sb = new StringBuilder();
            foreach (string line in lines)
            {
                sb.Append(line).Append('\n');
            }
            File.WriteAllText(input, sb.ToString(), new UTF8Encoding(false));

            var psi = new ProcessStartInfo("node")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add(input);
            psi.ArgumentList.Add(output);
            using var p = Process.Start(psi)!;
            string stderr = p.StandardError.ReadToEnd();
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, "node failed: " + stderr);

            string[] results = File.ReadAllText(output).Split('\n');
            Assert.Equal(lines.Count, results.Length - 1);
            return results[..^1];
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    public static string Bits(double d) => BitConverter.DoubleToUInt64Bits(d).ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    public static double FromBits(string h) =>
        BitConverter.UInt64BitsToDouble(ulong.Parse(h, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));

    public static string HexUtf8(string s) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(s));
}
