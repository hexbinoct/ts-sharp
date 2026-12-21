using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TsSharp.Generators;

/// <summary>Line-oriented writer with 4-space indentation and LF newlines (deterministic output).</summary>
internal sealed class CodeWriter
{
    private readonly List<string> _lines = [];
    private int _indent;

    public void Line(string line = "")
    {
        _lines.Add(line.Length == 0 ? "" : new string(' ', _indent * 4) + line);
    }

    public void Raw(string line) => _lines.Add(line);

    public void Push() => _indent++;

    public void Pop() => _indent--;

    public void Open(string line)
    {
        Line(line);
        Line("{");
        Push();
    }

    public void Close(string suffix = "")
    {
        Pop();
        Line("}" + suffix);
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        foreach (var line in _lines)
        {
            sb.Append(line);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content.Replace("\r\n", "\n"));
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            System.Console.WriteLine($"Up to date {path} ({bytes.Length} bytes)");
            return;
        }
        File.WriteAllBytes(path, bytes);
        System.Console.WriteLine($"Wrote {path} ({bytes.Length} bytes)");
    }
}
