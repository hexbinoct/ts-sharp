// SHIM (lane tsoptions): stands for the scanner lane's TsSharp.Scanning.ScannerUtil.SkipTrivia. Delete when the real one
// lands on main.
// Ported from TypeScript v7.1.2: tsc/internal/scanner/scanner.go (signature only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.Scanning;

public static partial class ScannerUtil
{
    public static int SkipTrivia(string text, int pos) =>
        throw new NotImplementedException("port: scanner/scanner.go:SkipTrivia (needs scanner lane)");
}
