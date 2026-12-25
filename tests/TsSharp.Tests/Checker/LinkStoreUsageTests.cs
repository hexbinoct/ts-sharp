// C#-only (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using TsSharp.Baselines.Infrastructure;
using Xunit;

namespace TsSharp.Tests.Checking;

/// <summary>
/// The link stores return a reference to a struct where Go returns a pointer. <c>var links = store.Get(node);</c>, the way Go
/// writes it, compiles but copies the struct, and what is then written to the links is lost. This test reads the sources and
/// allows only <c>ref var links = ref store.Get(node)</c> and direct access to a member, <c>store.Get(node).field</c>.
/// </summary>
public class LinkStoreUsageTests
{
    private static readonly Regex s_declaration = new(@"\b(?:nodeLinkStore|symbolLinkStore|LinkStore|PagedLinkStore)<[^;=()]*>\s+(\w+)\s*=", RegexOptions.CultureInvariant);

    [Fact]
    public void LinksAreNotCopied()
    {
        var sources = new List<(string name, string text)>();
        string root = Path.Combine(ReferenceLocator.FindRepoRoot(), "src");
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            sources.Add((Path.GetRelativePath(root, file), File.ReadAllText(file)));
        }
        var stores = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (_, text) in sources)
        {
            foreach (Match m in s_declaration.Matches(text))
            {
                stores.Add(m.Groups[1].Value);
            }
        }
        // Guards against a test that finds nothing because the stores were renamed.
        Assert.Contains("valueSymbolLinks", stores);
        Assert.Contains("typeNodeLinks", stores);
        var use = UseOf(stores);
        var copies = new List<string>();
        int uses = 0;
        foreach (var (name, text) in sources)
        {
            uses += FindCopies(use, name, text, copies);
        }
        Assert.True(uses > 100, "found only " + uses + " uses of the link stores");
        Assert.True(copies.Count == 0, "These copy the links; write `ref var links = ref store.Get(...)`:\n" + string.Join("\n", copies));
    }

    [Theory]
    [InlineData("var links = c.nodeLinks.Get(node);", 1)]
    [InlineData("var links = nodeLinks\n    .Get(f(node, (1)));", 1)]
    [InlineData("return nodeLinks.Get(node);", 1)]
    [InlineData("use(this.nodeLinks.Get(node), 1);", 1)]
    [InlineData("ref var links = ref c.nodeLinks.Get(node);", 0)]
    [InlineData("return ref nodeLinks.Get(node);", 0)]
    [InlineData("nodeLinks.Get(f(node, (1))).flags |= 1;", 0)]
    [InlineData("var t = nodeLinks.Get(node)\n    .resolvedType;", 0)]
    [InlineData("// links := c.nodeLinks.Get(node)", 0)]
    [InlineData("var x = otherLinks.Get(node);", 0)]
    public void FindsCopies(string code, int expected)
    {
        var copies = new List<string>();
        FindCopies(UseOf(["nodeLinks"]), "test", code, copies);
        Assert.Equal(expected, copies.Count);
    }

    private static Regex UseOf(IEnumerable<string> stores) =>
        new(@"(ref\s+)?(?<![\w.])(?:\w+(?:\(\))?\??\.)*(?:" + string.Join('|', stores) + @")\s*\.Get\(", RegexOptions.CultureInvariant);

    private static int FindCopies(Regex use, string name, string text, List<string> copies)
    {
        int uses = 0;
        foreach (Match m in use.Matches(text))
        {
            int lineStart = text.LastIndexOf('\n', m.Index) + 1;
            if (text.AsSpan(lineStart).TrimStart().StartsWith("//"))
            {
                continue;
            }
            uses++;
            int end = m.Index + m.Length;
            for (int depth = 1; depth > 0; end++)
            {
                depth += text[end] switch { '(' => 1, ')' => -1, _ => 0 };
            }
            while (end < text.Length && char.IsWhiteSpace(text[end]))
            {
                end++;
            }
            bool member = end < text.Length && text[end] is '.' or '[';
            if (!m.Groups[1].Success && !member)
            {
                int line = text.AsSpan(0, m.Index).Count('\n') + 1;
                copies.Add(name + ":" + line + ": " + m.Value);
            }
        }
        return uses;
    }
}
