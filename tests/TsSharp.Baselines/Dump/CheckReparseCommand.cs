using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Parsing;

namespace TsSharp.Baselines.Dump;

/// <summary>
/// <c>check-reparse</c>: a large file that was edited is parsed by several threads, with the tree of the text before as a guess
/// (<see cref="ParseAhead"/>), and bound by several (<see cref="BindParts"/>). This edits files at random, and compares the tree, the errors, the symbols and the flow graph with those of
/// the file parsed by itself. Files of any size, with very short runs.
/// </summary>
internal static class CheckReparseCommand
{
    /// <summary>What changes the meaning of the text around it.</summary>
    private static readonly string[] s_pieces =
    [
        "x", " ", "\n", ";", ",", ".", "(", ")", "{", "}", "[", "]", "<", ">", "`", "'", "\"", "/", "*", "/*", "*/", "//", "/** @see x */", "=>", "=", "${", "}`",
        "await ", "yield ", "async ", "export ", "declare ", "class C { ", "function f() { ", "namespace N { ", "if (a) ", "for (;;) ", "const y = (", "import(", "import.meta",
        "// @ts-ignore\n", "/** @deprecated */", "case 1:", "default:", "return ", "@d ", "static ", "enum E { ", "\"use strict\";", "f.x = 1;", "this", "abstract ", "var v; ", "let v; ",
        "async (a, b = await c) => { ", "(a, b) => { ", "type T = { ", "interface I { ", "<div>", "</div>",
    ];

    public static int Execute(ReadOnlySpan<string> args)
    {
        var paths = new List<string>();
        int edits = 4, seed = 1;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--edits") edits = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (args[i] == "--seed") seed = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (Directory.Exists(args[i])) paths.AddRange(Directory.EnumerateFiles(args[i], "*.*", SearchOption.AllDirectories).Where(static f => f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".tsx", StringComparison.Ordinal)));
            else paths.Add(args[i]);
        }
        paths.Sort(string.CompareOrdinal);
        var watch = Stopwatch.StartNew();
        int next = -1, texts = 0;
        var differences = new ConcurrentQueue<string>();
        var threads = new Thread[Environment.ProcessorCount];
        for (int t = 0; t < threads.Length; t++)
        {
            threads[t] = new Thread(() =>
            {
                for (int i; (i = Interlocked.Increment(ref next)) < paths.Count;) Check(paths[i], new Random(seed * 1_000_003 + i));
            }, maxStackSize: 512 << 20);
            threads[t].Start();
        }
        foreach (Thread thread in threads) thread.Join();
        foreach (string difference in differences.Take(20)) Console.WriteLine(difference);
        Console.WriteLine($"check-reparse: {paths.Count} files, {texts} texts, {ParseAhead.RunsTaken} runs taken over, {BindParts.FunctionsInParts} functions bound in parts, {differences.Count} differences, in {watch.Elapsed.TotalSeconds:0} s");
        return differences.IsEmpty && ParseAhead.RunsTaken > 0 && BindParts.FunctionsInParts > 0 ? 0 : 1;

        void Check(string path, Random random)
        {
            string text = File.ReadAllText(path);
            ScriptKind kind = path.EndsWith(".tsx", StringComparison.Ordinal) ? ScriptKind.TSX : ScriptKind.TS;
            string name = "/" + Path.GetFileName(path);
            DumpInput Input(string content) => new(name, kind, Jsx: false, Force: false, content.Length, content);
            SourceFile? previous = null;
            for (int edit = 0; edit <= edits; edit++)
            {
                if (edit > 0) text = Edit(text, random);
                ParseAhead.t_limits = null;
                (string expected, SourceFile? file) = Dump(Input(text), null);
                if (previous is not null)
                {
                    ParseAhead.t_limits = (0, random.Next(4) switch { 0 => 1, 1 => 40, 2 => 300, _ => 3000 }, random.Next(4) != 0);
                    BindParts.t_limits = (0, random.Next(3) switch { 0 => 1, 1 => 300, _ => 3000 });
                    (string actual, _) = Dump(Input(text), previous);
                    ParseAhead.t_limits = null;
                    BindParts.t_limits = null;
                    Interlocked.Increment(ref texts);
                    if (actual != expected)
                    {
                        string directory = Path.Combine(Path.GetTempPath(), "check-reparse");
                        Directory.CreateDirectory(directory);
                        string to = Path.Combine(directory, $"{differences.Count}-");
                        File.WriteAllText(to + "old.ts", previous.Text());
                        File.WriteAllText(to + "new.ts", text);
                        File.WriteAllText(to + "expected.txt", expected);
                        File.WriteAllText(to + "actual.txt", actual);
                        differences.Enqueue($"{path}, edit {edit}: {to}*");
                    }
                }
                previous = file ?? previous;
            }
        }
    }

    private static (string dump, SourceFile? file) Dump(DumpInput input, SourceFile? previous)
    {
        var outputs = new DumpOutputs(DumpModes.Ast | DumpModes.ParseDiag | DumpModes.Parents | DumpModes.Bind);
        DumpWriter.DumpFile(input, outputs, previous, out SourceFile? file);
        string counts = file is null ? "" : $"{file.NodeCount} nodes, {file.TextCount} text, {file.IdentifierCount} identifiers, {file.SymbolCount} symbols\n"
            + string.Join(", ", (file.CommentDirectives ?? []).Select(static d => $"{d.Kind} {d.Loc.Pos}-{d.Loc.End}"));
        return (outputs.ParseDiag!.ToString() + outputs.Parents + outputs.Ast + outputs.Bind + counts, file);
    }

    private static string Edit(string text, Random random)
    {
        for (int n = random.Next(1, 4); n > 0; n--)
        {
            int start = random.Next(text.Length + 1);
            // Often where something begins.
            if (random.Next(2) == 0 && text.IndexOf('\n', start) is >= 0 and int line) start = line + 1;
            int length = random.Next(3) switch { 0 => 0, 1 => Math.Min(random.Next(6), text.Length - start), _ => Math.Min(random.Next(random.Next(1, 400)), text.Length - start) };
            text = string.Concat(text.AsSpan(0, start), random.Next(4) == 0 ? "" : s_pieces[random.Next(s_pieces.Length)], text.AsSpan(start + length));
        }
        return text;
    }
}
