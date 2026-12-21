// Ported from TypeScript v7.1.2: tsc/internal/tspath/leading_dot_segments_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.TsPath.TsPathUtil;

namespace TsSharp.Tests.TsPath;

public class LeadingDotSegmentsTests
{
    // TestResolveLeadingDotSegments checks the leading "./" and "../" fast path in
    // ResolveFile and ResolveDirectory against concatenation followed by full
    // normalization, over every combination of a few segment kinds and roots.
    [Fact]
    public void TestResolveLeadingDotSegments()
    {
        string[] directories =
        [
            "/",
            "/a",
            "/a/b/c",
            "c:/",
            "c:/a/b",
            "//server/share",
            "//server/share/a/b",
            "file:///c:/a/b",
            "http://server/base/a",
            "^/untitled/ts-nul-authority/a/b",
        ];
        string[] segments = [".", "..", "x", "y.ts", ""];

        List<string> specs = [];
        void Build(List<string> prefix)
        {
            if (prefix.Count > 0)
            {
                specs.Add(string.Join("/", prefix));
            }
            if (prefix.Count == 5)
            {
                return;
            }
            foreach (string segment in segments)
            {
                prefix.Add(segment);
                Build(prefix);
                prefix.RemoveAt(prefix.Count - 1);
            }
        }
        Build([]);

        int fastPathHits = 0;
        foreach (string directory in directories)
        {
            RootedDirectoryPath d = RootedDirectoryPathFromNormalized(directory);
            foreach (string spec in specs)
            {
                if (!IsNormalizedSlashesRelativePath(spec))
                {
                    continue;
                }
                (_, bool ok) = AppendPathWithLeadingDotSegments(d, spec);
                if (ok)
                {
                    fastPathHits++;
                }
                (string expected, bool expectedPanic) = CapturePanic(() => RootedFilePathFromResolved(GetNormalizedAbsolutePathFromNormalizedSlashes(AppendPathToDirectory(d, spec))).AsString());
                (string file, bool filePanic) = CapturePanic(() => d.ResolveFile(spec).AsString());
                (string dir, bool dirPanic) = CapturePanic(() => d.ResolveDirectory(spec).AsString());
                Assert.True(file == expected, $"ResolveFile(\"{directory}\", \"{spec}\")");
                Assert.True(filePanic == expectedPanic, $"ResolveFile(\"{directory}\", \"{spec}\") panic");
                Assert.True(dir == expected, $"ResolveDirectory(\"{directory}\", \"{spec}\")");
                Assert.True(dirPanic == expectedPanic, $"ResolveDirectory(\"{directory}\", \"{spec}\") panic");
            }
        }
        Assert.True(fastPathHits > 1000, $"fast path hits: {fastPathHits}");

        RootedDirectoryPath root = RootedDirectoryPathFromNormalized("/a/b");
        foreach ((string spec, bool expectedOk) in new Dictionary<string, bool>
        {
            ["./x/y.ts"] = true,
            ["../x"] = true,
            ["./../.././x"] = true,
            ["../../x"] = true,
            ["../../../x"] = false, // ascends past the root
            ["./x/../y"] = false, // dot segment after the leading ones
            ["x/./y"] = false,
            ["./"] = false,
            [".."] = false,
            ["./x//y"] = false,
            ["./x/y/"] = false, // trailing separator needs normalization
            ["../x/y/./"] = false,
            ["../x/y/../z/"] = false,
        })
        {
            (_, bool got) = AppendPathWithLeadingDotSegments(root, spec);
            Assert.True(got == expectedOk, $"\"{spec}\"");
        }
    }

    private static (string result, bool panicked) CapturePanic(Func<string> f)
    {
        try
        {
            return (f(), false);
        }
        catch (Exception)
        {
            return ("", true);
        }
    }
}
