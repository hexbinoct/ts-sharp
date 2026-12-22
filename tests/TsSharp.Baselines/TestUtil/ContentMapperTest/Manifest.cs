// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/manifest.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Semver;

namespace TsSharp.TestUtil.ContentMapperTest;

public static partial class ContentMapperTestUtil
{
    public const string PackageName = "mapper";

    /// <summary>PackageJSON returns a package manifest selecting the requested mapper.</summary>
    public static string PackageJSON(string mapper)
    {
        string compilerOptions = "";
        string dynamicConfig = "";
        if (mapper == TransformingMapper)
        {
            compilerOptions = ", \"compilerOptions\": [\"target\", \"jsx\"]";
        }
        if (mapper == DynamicVerbatimMapper)
        {
            dynamicConfig = ", \"dynamicConfig\": true";
        }
        return "{\n\t\"name\": " + SemverUtil.GoQuote(PackageName) + ",\n\t\"version\": \"1.0.0\",\n\t\"typescript\": { \"contentMapper\": { \"exec\": [" +
            SemverUtil.GoQuote(mapper) + "]" + compilerOptions + dynamicConfig + " } }\n}";
    }
}
