// Ported from TypeScript v7.1.2: tsc/internal/testrunner/test_case_parser.go (text-level parts only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Baselines.Infrastructure;

namespace TsSharp.Baselines.Harness;

/// <summary>A named unit of code (one "// @filename" section) of a multi-file test.</summary>
public sealed record TestUnit(string Name, string Content, IReadOnlyDictionary<string, string> FileOptions);

/// <summary>Result of <see cref="TestCaseParser.ParseTestFilesAndSymlinks"/>.</summary>
public sealed record ParsedTestFiles(
    List<TestUnit> Units,
    Dictionary<string, string> Symlinks,
    string CurrentDirectory,
    Dictionary<string, string> GlobalOptions);

/// <summary>Thrown where tsgo's harness panics while splitting a test file.</summary>
public sealed class TestCaseParseException(string message) : Exception(message);

public static partial class TestCaseParser
{
    // Go regexp semantics: \s = [\t\n\f\r ], \w = [0-9A-Za-z_]; (?m)^ matches at text start and after '\n'.
    // test_case_parser.go: lineDelimiter = "\r?\n"
    [GeneratedRegex("\r?\n", RegexOptions.CultureInvariant)]
    private static partial Regex LineDelimiter();

    // test_case_parser.go: optionRegex = `(?m)^\/{2}\s*@(\w+)\s*:\s*([^\r\n]*)`
    [GeneratedRegex(@"^//[\t\n\f\r ]*@([0-9A-Za-z_]+)[\t\n\f\r ]*:[\t\n\f\r ]*([^\r\n]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex OptionRegex();

    // test_case_parser.go: linkRegex = `(?m)^\/{2}\s*@link\s*:\s*([^\r\n]*)\s*->\s*([^\r\n]*)`
    [GeneratedRegex(@"^//[\t\n\f\r ]*@link[\t\n\f\r ]*:[\t\n\f\r ]*([^\r\n]*)[\t\n\f\r ]*->[\t\n\f\r ]*([^\r\n]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    /// <summary>File-specific directives used by fourslash tests (test_case_parser.go: fourslashDirectives).</summary>
    private static readonly string[] s_fourslashDirectives = ["emitthisfile", "noopen"];

    /// <summary>test_case_parser.go: extractCompilerSettings. Every <c>// @key: value</c> line of the whole file; keys
    /// lower-cased, values trimmed and stripped of one trailing ';'; the last occurrence wins.</summary>
    public static Dictionary<string, string> ExtractCompilerSettings(string content)
    {
        var opts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in OptionRegex().Matches(content))
        {
            string value = GoText.TrimSpace(m.Groups[2].Value);
            if (value.EndsWith(';')) value = value[..^1];
            opts[m.Groups[1].Value.ToLowerInvariant()] = value;
        }
        return opts;
    }

    /// <summary>
    /// test_case_parser.go: ParseTestFilesAndSymlinksWithOptions. Fourslash tests allow content before the first
    /// <c>// @Filename</c>, which is then a file named <paramref name="fileName"/>.
    /// </summary>
    public static ParsedTestFiles ParseTestFilesAndSymlinks(string code, string fileName, bool allowImplicitFirstFile = false)
    {
        var testUnits = new List<TestUnit>();
        string[] lines = LineDelimiter().Split(code);

        var currentFileContent = new StringBuilder();
        string currentFileName = allowImplicitFirstFile ? fileName : "";
        string currentDirectory = "";
        bool hasSeenFile = false;
        bool seenContentLine = false;
        var currentFileOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        var symlinks = new Dictionary<string, string>(StringComparer.Ordinal);
        var globalOptions = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (string line in lines)
        {
            if (ParseSymlinkFromTest(line, symlinks)) continue;
            Match testMetaData = OptionRegex().Match(line);
            if (testMetaData.Success)
            {
                string metaDataName = testMetaData.Groups[1].Value.ToLowerInvariant();
                string metaDataValue = GoText.TrimSpace(testMetaData.Groups[2].Value);
                if (metaDataName == "currentdirectory") currentDirectory = metaDataValue;
                if (metaDataName != "filename")
                {
                    if (metaDataName == "symlink" && currentFileName.Length != 0)
                    {
                        foreach (string rawLink in metaDataValue.Split(','))
                        {
                            string link = GoText.TrimSpace(rawLink);
                            if (link.Length != 0) symlinks[link] = currentFileName;
                        }
                    }
                    else if (Array.IndexOf(s_fourslashDirectives, metaDataName) >= 0)
                    {
                        currentFileOptions[metaDataName] = metaDataValue;
                    }
                    else
                    {
                        // Duplicate global options are tolerated (the last one wins), as in tsgo.
                        globalOptions[metaDataName] = metaDataValue;
                    }
                    continue;
                }

                if (currentFileName.Length != 0)
                {
                    // An implicit first file without content is not a file. (Nor is, as in Go, an empty file after it.)
                    if (!allowImplicitFirstFile || currentFileContent.Length != 0 || hasSeenFile)
                    {
                        testUnits.Add(new TestUnit(currentFileName, currentFileContent.ToString(), currentFileOptions));
                        hasSeenFile = true;
                    }
                    seenContentLine = false;
                    currentFileContent.Clear();
                    currentFileName = metaDataValue;
                    currentFileOptions = new Dictionary<string, string>(StringComparer.Ordinal);
                }
                else
                {
                    // First metadata marker in the file
                    string soFar = currentFileContent.ToString();
                    bool hasContentBeforeFirstFilename = soFar.Length != 0 && SkipTrivia(soFar, 0) != soFar.Length;
                    if (hasContentBeforeFirstFilename)
                    {
                        throw new TestCaseParseException("Non-comment test content appears before the first '// @Filename' directive");
                    }
                    currentFileContent.Clear();
                    currentFileName = GoText.TrimSpace(testMetaData.Groups[2].Value);
                    currentFileOptions = new Dictionary<string, string>(StringComparer.Ordinal);
                }
            }
            else
            {
                // Compiler tests drop leading blank lines (Len() != 0 check), matching TS's harness; fourslash tests keep them.
                if (allowImplicitFirstFile ? seenContentLine : currentFileContent.Length != 0) currentFileContent.Append('\n');
                seenContentLine = true;
                currentFileContent.Append(line);
            }
        }

        // normalize the fileName for the single file case
        if (testUnits.Count == 0 && currentFileName.Length == 0) currentFileName = HarnessPath.GetBaseFileName(fileName);

        // EOF, push whatever remains
        testUnits.Add(new TestUnit(currentFileName, currentFileContent.ToString(), currentFileOptions));
        return new ParsedTestFiles(testUnits, symlinks, currentDirectory, globalOptions);
    }

    /// <summary>test_case_parser.go: parseSymlinkFromTest.</summary>
    private static bool ParseSymlinkFromTest(string line, Dictionary<string, string> symlinks)
    {
        Match m = LinkRegex().Match(line);
        if (!m.Success) return false;
        symlinks[GoText.TrimSpace(m.Groups[2].Value)] = GoText.TrimSpace(m.Groups[1].Value);
        return true;
    }

    /// <summary>
    /// TODO(port): scanner.SkipTrivia. This approximation skips whitespace, line breaks and comments, which is all the
    /// harness needs to decide whether non-comment content precedes the first @filename directive. Replace with the
    /// real scanner function once TsSharp.Scanner is ported.
    /// </summary>
    private static int SkipTrivia(string text, int pos)
    {
        while (pos < text.Length)
        {
            char ch = text[pos];
            if (ch is ' ' or '\t' or '\v' or '\f' or '\r' or '\n' or '\u00A0' or '\uFEFF' or '\u2028' or '\u2029' || (ch > 0x7F && char.IsWhiteSpace(ch)))
            {
                pos++;
                continue;
            }
            if (ch == '/' && pos + 1 < text.Length)
            {
                if (text[pos + 1] == '/')
                {
                    pos += 2;
                    while (pos < text.Length && text[pos] is not ('\n' or '\r' or '\u2028' or '\u2029')) pos++;
                    continue;
                }
                if (text[pos + 1] == '*')
                {
                    int end = text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                    pos = end < 0 ? text.Length : end + 2;
                    continue;
                }
            }
            break;
        }
        return pos;
    }
}
