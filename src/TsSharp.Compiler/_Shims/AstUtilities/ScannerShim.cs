// SHIM (cross-lane, see docs/PORTING.md §5): the scanner lane owns tsc/internal/scanner. These are exactly the scanner
// APIs that astnav (tsc/internal/astnav/tokens.go) calls, with Go-mapped names and signatures. Delete this file as
// soon as the real scanner is on main (a duplicate-member build error after `git merge main` means it has landed).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;

namespace TsSharp.Scanning;

/// <summary>Go: <c>scanner.Scanner</c> (only the members astnav uses).</summary>
public sealed partial class Scanner
{
    public Kind Token() => throw new NotImplementedException("port: scanner/scanner.go:Scanner.Token");

    public int TokenFullStart() => throw new NotImplementedException("port: scanner/scanner.go:Scanner.TokenFullStart");

    public int TokenStart() => throw new NotImplementedException("port: scanner/scanner.go:Scanner.TokenStart");

    public int TokenEnd() => throw new NotImplementedException("port: scanner/scanner.go:Scanner.TokenEnd");

    public TokenFlags TokenFlags() => throw new NotImplementedException("port: scanner/scanner.go:Scanner.TokenFlags");

    public Kind Scan() => throw new NotImplementedException("port: scanner/scanner.go:Scanner.Scan");

    public void ResetPos(int pos) => throw new NotImplementedException("port: scanner/scanner.go:Scanner.ResetPos");

    public Kind ReScanJsxToken(bool allowMultilineJsxText) =>
        throw new NotImplementedException("port: scanner/scanner.go:Scanner.ReScanJsxToken");
}

public static partial class ScannerUtil
{
    public static Scanner GetScannerForSourceFile(SourceFile sourceFile, int pos) =>
        throw new NotImplementedException("port: scanner/scanner.go:GetScannerForSourceFile");

    /// <summary>Go: <c>IsIdentifierPart(ch rune)</c>; a rune is a Unicode code point (int).</summary>
    public static bool IsIdentifierPart(int ch) => throw new NotImplementedException("port: scanner/scanner.go:IsIdentifierPart");

    public static int GetTokenPosOfNode(Node node, SourceFile sourceFile, bool includeJSDoc) =>
        throw new NotImplementedException("port: scanner/scanner.go:GetTokenPosOfNode");
}
