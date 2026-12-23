// Ported from TypeScript v7.1.2: tsc/internal/ls/constants.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
namespace TsSharp.LanguageServices;

/// <summary>
/// The package-level functions of Go's package <c>ls</c>. Every file of that package adds its own to this class, so that
/// they see each other as in Go; its methods of <c>*LanguageService</c> go to <see cref="LanguageService"/>.
/// </summary>
public static partial class LanguageServiceUtil
{
    internal const int moduleSpecifierResolutionLimit = 100;
    internal const int moduleSpecifierResolutionCacheAttemptLimit = 1000;
}
