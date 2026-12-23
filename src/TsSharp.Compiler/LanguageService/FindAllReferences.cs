// Ported from TypeScript v7.1.2: tsc/internal/ls/findallreferences.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Only what utilities.go uses. The rest is lane M8 L5's.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Scanning;
using TsSharp.TsPath;

namespace TsSharp.LanguageServices;

/// <summary>The file that a reference comment, or a module specifier, refers to.</summary>
internal sealed class refInfo
{
    public SourceFile file;
    public RootedFilePath fileName;
    public FileReference? reference;
    public bool unverified;
}

public static partial class LanguageServiceUtil
{
    internal static TextRange getRangeOfNode(Node node, SourceFile sourceFile, Node endNode)
    {
        sourceFile ??= AstUtil.GetSourceFileOfNode(node);
        int start = ScannerUtil.GetTokenPosOfNode(node, sourceFile, false /*includeJsDoc*/);
        int end = (endNode ?? node).End();
        if (AstUtil.IsStringLiteralLike(node) && end - start > 2)
        {
            if (endNode != null)
            {
                throw new InvalidOperationException("endNode is not nil for stringLiteralLike");
            }
            start += 1;
            end -= 1;
        }
        if (endNode != null && endNode.Kind == Kind.CaseBlock)
        {
            end = endNode.Pos();
        }
        return new TextRange(start, end);
    }
}
