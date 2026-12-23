// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.LanguageServices.LsUtil;

public static partial class LsUtilities
{
    private struct semicolonCounter(SourceFile file) : INodeVisitor
    {
        public const int StatementsToObserve = 5;
        public int WithSemicolon;
        public int WithoutSemicolon;

        public bool Visit(Node node)
        {
            if ((node.Flags & NodeFlags.Reparsed) != 0)
            {
                return false;
            }
            if (SyntaxRequiresTrailingSemicolonOrASI(node.Kind))
            {
                if (GetLastToken(node, file)?.Kind == Kind.SemicolonToken)
                {
                    WithSemicolon++;
                }
                else
                {
                    WithoutSemicolon++;
                }
            }
            else if (SyntaxRequiresTrailingCommaOrSemicolonOrASI(node.Kind))
            {
                var lastToken = GetLastToken(node, file);
                if (lastToken != null && lastToken.Kind == Kind.SemicolonToken)
                {
                    WithSemicolon++;
                }
                else if (lastToken != null && lastToken.Kind != Kind.CommaToken)
                {
                    int lastTokenLine = ScannerUtil.GetECMALineOfPosition(file, AstNavUtil.GetStartOfNode(lastToken, file, includeJSDoc: false));
                    int nextTokenLine = ScannerUtil.GetECMALineOfPosition(file, ScannerUtil.SkipTrivia(file.Text(), lastToken.End()));
                    // Avoid counting missing semicolon in single-line objects:
                    // `function f(p: { x: string /*no semicolon here is insignificant*/ }) {`
                    if (lastTokenLine != nextTokenLine)
                    {
                        WithoutSemicolon++;
                    }
                }
            }

            return WithSemicolon + WithoutSemicolon >= StatementsToObserve || node.ForEachChild(ref this);
        }
    }

    public static bool ProbablyUsesSemicolons(SourceFile file)
    {
        var counter = new semicolonCounter(file);
        file.ForEachChild(ref counter);
        int withSemicolon = counter.WithSemicolon;
        int withoutSemicolon = counter.WithoutSemicolon;

        // One statement missing a semicolon isn't sufficient evidence to say the user
        // doesn't want semicolons, because they may not even be done writing that statement.
        if (withSemicolon == 0 && withoutSemicolon <= 1)
        {
            return true;
        }

        // When both kinds of observation exist, treat the file as using semicolons when the
        // ratio withSemicolon/withoutSemicolon exceeds 1/nStatementsToObserve (real arithmetic),
        // implemented as an integer inequality to avoid truncation.
        return withoutSemicolon == 0 || withSemicolon * semicolonCounter.StatementsToObserve > withoutSemicolon;
    }

    public static Tristate ShouldUseUriStyleNodeCoreModules(SourceFile file, Program program)
    {
        foreach (var node in file.Imports() ?? [])
        {
            string text = node.Text();
            if (CoreUtil.NodeCoreModules().Contains(text) && !CoreUtil.ExclusivelyPrefixedNodeCoreModules.Contains(text))
            {
                return CoreUtil.BoolToTristate(text.StartsWith("node:", StringComparison.Ordinal));
            }
        }

        return program.UsesUriStyleNodeCoreModules();
    }

    /// <summary>
    /// EscapeString escapes s for the contents of a string literal delimited by
    /// quoteChar. It also escapes comment terminators, so the literal is safe to
    /// write anywhere, including in a JSDoc comment.
    /// </summary>
    public static string EscapeString(string s, QuoteChar quoteChar) =>
        PrinterUtil.EscapeString(s, quoteChar).Replace("*/", "*\\/", StringComparison.Ordinal);

    /// <summary>QuoteString returns s as a string literal delimited by quoteChar.</summary>
    public static string QuoteString(string s, QuoteChar quoteChar) =>
        string.Concat([(char)quoteChar], EscapeString(s, quoteChar), [(char)quoteChar]);

    /// <summary>
    /// QuoteCharOfLiteral returns the quote character delimiting a string literal
    /// or a template literal without substitutions.
    /// </summary>
    public static QuoteChar QuoteCharOfLiteral(Node node)
    {
        if (node.Kind == Kind.NoSubstitutionTemplateLiteral)
        {
            return QuoteChar.Backtick;
        }
        return (node.AsStringLiteral().TokenFlags & TokenFlags.SingleQuote) != 0 ? QuoteChar.SingleQuote : QuoteChar.DoubleQuote;
    }

    /// <summary>Go: the method <c>QuoteChar</c>.</summary>
    public static QuoteChar GetQuoteChar(this QuotePreference q) =>
        q == QuotePreference.Single ? QuoteChar.SingleQuote : QuoteChar.DoubleQuote;

    public static QuotePreference QuotePreferenceFromString(StringLiteral str) =>
        (str.TokenFlags & TokenFlags.SingleQuote) != 0 ? QuotePreference.Single : QuotePreference.Double;

    public static QuotePreference GetQuotePreference(SourceFile sourceFile, UserPreferences preferences)
    {
        if (preferences.QuotePreference is not (QuotePreference.Unknown or QuotePreference.Auto))
        {
            return preferences.QuotePreference;
        }
        // ignore synthetic import added when importHelpers: true
        foreach (var n in sourceFile.Imports() ?? [])
        {
            if (IsStringLiteral(n) && !NodeIsSynthesized(n.Parent))
            {
                return QuotePreferenceFromString(n.AsStringLiteral());
            }
        }
        return QuotePreference.Double;
    }

    public static string ModuleSymbolToValidIdentifier(Symbol moduleSymbol, bool forceCapitalize)
    {
        string moduleName = moduleSymbol.Name();
        var (ambientModuleName, ok) = TryGetAmbientModuleNameFromSymbolName(moduleName);
        return ModuleSpecifierToValidIdentifier(ok ? ambientModuleName : moduleName, forceCapitalize);
    }

    public static string ModuleSpecifierToValidIdentifier(string moduleSpecifier, bool forceCapitalize)
    {
        const string Index = "/index";
        string path = TsPathUtil.RemoveAnyFileExtension(moduleSpecifier);
        string baseName = TsPathUtil.GetBaseFileName(path.EndsWith(Index, StringComparison.Ordinal) ? path[..^Index.Length] : path);
        var res = new StringBuilder(baseName.Length + 1);
        bool lastCharWasValid = true;
        for (int i = 0; i < baseName.Length;)
        {
            int ch = CharUtil.CodePointAt(baseName, i, out int size);
            // An invalid first character counts as one, even if it may be in the rest of an identifier.
            bool isValid = i == 0 ? ScannerUtil.IsIdentifierStart(ch) : ScannerUtil.IsIdentifierPart(ch);
            if (isValid)
            {
                bool capitalize = i == 0 ? forceCapitalize : !lastCharWasValid;
                res.Append(new Rune(capitalize ? CharUtil.ToUpper(ch) : ch).ToString());
            }
            lastCharWasValid = isValid;
            i += size;
        }

        // Need `"_"` to ensure result isn't empty.
        string resString = res.ToString();
        if (resString != "" && !IsNonContextualKeyword(ScannerUtil.StringToToken(resString)))
        {
            return resString;
        }
        return "_" + resString;
    }

    public static bool IsNonContextualKeyword(Kind token) => IsKeywordKind(token) && !IsContextualKeyword(token);
}
