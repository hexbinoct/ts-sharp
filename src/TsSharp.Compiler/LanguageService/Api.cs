// Ported from TypeScript v7.1.2: tsc/internal/ls/api.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.TsPath;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    public static readonly Exception ErrNoSourceFile = GoErrors.New("source file not found");
    public static readonly Exception ErrNoTokenAtPosition = GoErrors.New("no token found at position");
}

public sealed partial class LanguageService
{
    public (Symbol symbol, Exception err) GetSymbolAtPosition(Context ctx, RootedFilePath fileName, int position)
    {
        var (program, file) = tryGetProgramAndFile(fileName);
        if (file == null)
        {
            return (null, GoErrors.Errorf($"{LanguageServiceUtil.ErrNoSourceFile.Message}: {fileName.AsString()}", LanguageServiceUtil.ErrNoSourceFile));
        }
        var node = AstNavUtil.GetTokenAtPosition(file, position);
        if (node == null)
        {
            return (null, GoErrors.Errorf($"{LanguageServiceUtil.ErrNoTokenAtPosition.Message}: {fileName.AsString()}:{position}", LanguageServiceUtil.ErrNoTokenAtPosition));
        }
        var (checker, done) = program.GetTypeCheckerForFile(ctx, file);
        try
        {
            return (checker.GetSymbolAtLocation(node), null);
        }
        finally
        {
            done();
        }
    }

    public Symbol GetSymbolAtLocation(Context ctx, Node node)
    {
        var (checker, done) = GetProgram().GetTypeCheckerForFile(ctx, AstUtil.GetSourceFileOfNode(node));
        try
        {
            return checker.GetSymbolAtLocation(node);
        }
        finally
        {
            done();
        }
    }

    public Type GetTypeOfSymbol(Context ctx, Symbol symbol)
    {
        var (checker, done) = GetProgram().GetTypeChecker(ctx);
        try
        {
            return checker.GetTypeOfSymbolAtLocation(symbol, null);
        }
        finally
        {
            done();
        }
    }
}
