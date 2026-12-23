// The C# counterpart of tools/lsporacle: same input, same output. "bench FILE" measures with a completion list instead.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TsSharp.Lsp.LsProto;

namespace TsSharp.LspCodec;

internal static class Program
{
    private static void Bench(string file)
    {
        byte[] data = File.ReadAllBytes(file);
        CompletionList list = LspJson.Unmarshal<CompletionList>(data).value;
        var w = new LspWriter();
        const int Rounds = 2000;
        for (int run = 0; run < 5; run++)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < Rounds; i++)
            {
                w.Clear();
                list.Write(w);
            }
            double write = Stopwatch.GetElapsedTime(start).TotalMilliseconds / Rounds;
            long writeBytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / Rounds;
            bytes = GC.GetAllocatedBytesForCurrentThread();
            start = Stopwatch.GetTimestamp();
            for (int i = 0; i < Rounds; i++)
            {
                LspJson.Unmarshal<CompletionList>(data);
            }
            double read = Stopwatch.GetElapsedTime(start).TotalMilliseconds / Rounds;
            long readBytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / Rounds;
            Console.WriteLine($"{list.Items.Length} items, {w.Written.Length} bytes: write {write:F3} ms ({writeBytes / 1024} KB), read {read:F3} ms ({readBytes / 1024} KB)");
        }
    }

    private static void Main(string[] args)
    {
        if (args is ["bench", string file])
        {
            Bench(file);
            return;
        }
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.Latin1, false, 1 << 20);
        using var output = new StreamWriter(Console.OpenStandardOutput(), Encoding.Latin1, 1 << 20);
        while (input.ReadLine() is { } line)
        {
            int tab = line.IndexOf('\t');
            (string result, bool ok) = Codec.Run(line[..tab], Convert.FromBase64String(line[(tab + 1)..]));
            output.Write(ok ? "ok\t" : "err\t");
            output.Write(Convert.ToBase64String(Encoding.UTF8.GetBytes(result)));
            output.Write('\n');
        }
    }
}
