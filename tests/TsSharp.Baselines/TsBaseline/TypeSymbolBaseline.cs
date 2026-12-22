// Ported from TypeScript v7.1.2: tsc/internal/testutil/tsbaseline/type_symbol_baseline.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TsSharp.Ast;
using TsSharp.Baselines.Harness;
using TsSharp.Checking;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Baselines.TsBaseline.TsBaselineUtil;
using NbFlags = TsSharp.NodeBuilding.Flags;
using NbInternalFlags = TsSharp.NodeBuilding.InternalFlags;

namespace TsSharp.Baselines.TsBaseline;

public static partial class TypeSymbolBaseline
{
    // codeLinesRegexp = "[\r\u2028\u2029]|\r?\n"
    [GeneratedRegex("[\r\u2028\u2029]|\r?\n", RegexOptions.CultureInvariant)]
    private static partial Regex CodeLinesRegexp();

    /// <summary>bracketLineRegex = `^\s*[{|}]\s*$` (RE2 \s is ASCII).</summary>
    private static bool IsBracketLine(string s)
    {
        int i = 0, j = s.Length;
        while (i < j && IsGoSpace(s[i])) i++;
        while (j > i && IsGoSpace(s[j - 1])) j--;
        return j - i == 1 && s[i] is '{' or '|' or '}';
    }

    /// <summary>strings.TrimSpace(s) == "" (Go trims Unicode white space).</summary>
    private static bool IsBlank(string s)
    {
        foreach (char c in s)
        {
            if (!IsGoUnicodeSpace(c)) return false;
        }
        return true;
    }

    /// <summary>Go unicode.IsSpace.</summary>
    private static bool IsGoUnicodeSpace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u0085' or '\u00A0' => true,
        _ => c > 0xFF && char.IsWhiteSpace(c) && c != '\u180E' ? true : false,
    };

    /// <summary>
    /// type_symbol_baseline.go: DoTypeAndSymbolBaseline creates one walker shared by the "type" and "symbol" subtests
    /// (<see cref="GenerateBaseline"/> with isSymbolBaseline false, then true).
    /// </summary>
    public static object NewTypeWriterWalker(ProgramLike program, bool hasErrorBaseline) => new TypeWriterWalker(program, hasErrorBaseline);

    /// <summary>type_symbol_baseline.go: checkBaselines/generateBaseline. Returns null for NoContent.</summary>
    public static string GenerateBaseline(List<TestFile> allFiles, object walker, string header, bool isSymbolBaseline) =>
        GenerateBaseline(allFiles, (TypeWriterWalker)walker, header, isSymbolBaseline);

    private static string GenerateBaseline(List<TestFile> allFiles, TypeWriterWalker fullWalker, string header, bool isSymbolBaseline)
    {
        var result = new StringBuilder();
        foreach (string value in IterateBaseline(allFiles, fullWalker, isSymbolBaseline))
        {
            result.Append(value);
        }
        // (The perf baselines of Strada are not ported in Go either.)
        if (result.Length > 0)
        {
            return "//// [" + header + "] ////\r\n\r\n" + result.ToString();
        }
        return null;
    }

    private static List<string> IterateBaseline(List<TestFile> allFiles, TypeWriterWalker fullWalker, bool isSymbolBaseline)
    {
        var baselines = new List<string>();
        foreach (TestFile file in allFiles)
        {
            string unitName = file.UnitName;
            var typeLines = new StringBuilder();
            typeLines.Append("=== ").Append(unitName).Append(" ===\r\n");
            string[] codeLines = CodeLinesRegexp().Split(file.Content);
            List<TypeWriterResult> results = isSymbolBaseline ? fullWalker.GetSymbols(unitName) : fullWalker.GetTypes(unitName);
            int lastIndexWritten = -1;
            foreach (TypeWriterResult result in results)
            {
                if (isSymbolBaseline && result.Symbol == "")
                {
                    return baselines;
                }
                if (lastIndexWritten == -1)
                {
                    typeLines.AppendRange("\r\n", codeLines, 0, result.Line + 1);
                    typeLines.Append("\r\n");
                }
                else if (lastIndexWritten != result.Line)
                {
                    if (!(lastIndexWritten + 1 < codeLines.Length &&
                          (IsBracketLine(codeLines[lastIndexWritten + 1]) || IsBlank(codeLines[lastIndexWritten + 1]))))
                    {
                        typeLines.Append("\r\n");
                    }
                    typeLines.AppendRange("\r\n", codeLines, lastIndexWritten + 1, result.Line - lastIndexWritten);
                    typeLines.Append("\r\n");
                }
                lastIndexWritten = result.Line;
                string typeOrSymbolString = isSymbolBaseline ? result.Symbol : result.Type;
                string lineText = LineDelimiter().Replace(result.SourceText, "");
                typeLines.Append('>');
                typeLines.Append(lineText).Append(" : ").Append(typeOrSymbolString);
                typeLines.Append("\r\n");
                if (result.Underline != "")
                {
                    typeLines.Append('>');
                    typeLines.Append(' ', Utf8Length(lineText));
                    typeLines.Append(" : ");
                    typeLines.Append(result.Underline);
                    typeLines.Append("\r\n");
                }
            }

            if (lastIndexWritten + 1 < codeLines.Length)
            {
                if (!(lastIndexWritten + 1 < codeLines.Length &&
                      (IsBracketLine(codeLines[lastIndexWritten + 1]) || IsBlank(codeLines[lastIndexWritten + 1]))))
                {
                    typeLines.Append("\r\n");
                }
                typeLines.AppendRange("\r\n", codeLines, lastIndexWritten + 1, codeLines.Length - lastIndexWritten - 1);
            }
            typeLines.Append("\r\n");

            baselines.Add(RemoveTestPathPrefixes(typeLines.ToString(), false));
        }
        return baselines;
    }

    private static StringBuilder AppendRange(this StringBuilder sb, string separator, string[] values, int start, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(separator);
            sb.Append(values[start + i]);
        }
        return sb;
    }

    private sealed class TypeWriterResult
    {
        public int Line;
        public string SourceText = "";
        public string Symbol = "";
        public string Type = "";
        public string Underline = ""; // !!!
    }

    private sealed class TypeWriterWalker(ProgramLike program, bool hadErrorBaseline)
    {
        private SourceFile currentSourceFile;
        private readonly Dictionary<Node, string> declarationTextCache = new(ReferenceEqualityComparer.Instance);

        private (Checker checker, Action done) GetTypeCheckerForCurrentFile() =>
            // If we don't use the right checker for the file, its contents won't be up to date
            // since the types/symbols baselines appear to depend on files having been checked.
            program.Program().GetTypeCheckerForFile(Context.Background, currentSourceFile);

        public List<TypeWriterResult> GetTypes(string filename)
        {
            var sourceFile = program.GetSourceFile(TsPathUtil.ToRootedFilePath(filename, program.Program().BaseDirectory()));
            currentSourceFile = sourceFile;
            return VisitNode(sourceFile.AsNode(), false);
        }

        public List<TypeWriterResult> GetSymbols(string filename)
        {
            var sourceFile = program.GetSourceFile(TsPathUtil.ToRootedFilePath(filename, program.Program().BaseDirectory()));
            currentSourceFile = sourceFile;
            return VisitNode(sourceFile.AsNode(), true);
        }

        private List<TypeWriterResult> VisitNode(Node node, bool isSymbolWalk)
        {
            var nodes = ForEachASTNode(node);
            var results = new List<TypeWriterResult>();
            foreach (Node n in nodes)
            {
                if (AstUtil.IsExpressionNode(n) || n.Kind == Kind.Identifier || AstUtil.IsDeclarationName(n) ||
                    AstUtil.IsQualifiedName(n) && AstUtil.IsNameOfHeritageClauseTypeReference(n) && (isSymbolWalk || AstUtil.IsQualifiedName(n.Parent)))
                {
                    var result = WriteTypeOrSymbol(n, isSymbolWalk);
                    if (result != null)
                    {
                        results.Add(result);
                    }
                }
            }
            return results;
        }

        private static List<Node> ForEachASTNode(Node node)
        {
            var result = new List<Node>();
            var work = new List<Node> { node };
            var resChildren = new List<Node>();
            bool addChild(Node child)
            {
                resChildren.Add(child);
                return false;
            }
            while (work.Count > 0)
            {
                var elem = work[^1];
                work.RemoveAt(work.Count - 1);
                if ((elem.Flags & NodeFlags.Reparsed) == 0 || elem.Kind == Kind.AsExpression || elem.Kind == Kind.SatisfiesExpression ||
                    ((elem.Parent.Kind == Kind.SatisfiesExpression || elem.Parent.Kind == Kind.AsExpression) && elem == elem.Parent.Expression()))
                {
                    if ((elem.Flags & NodeFlags.Reparsed) == 0 || elem.Parent.Kind == Kind.AsExpression || elem.Parent.Kind == Kind.SatisfiesExpression)
                    {
                        result.Add(elem);
                    }
                    elem.ForEachChild(addChild);
                    resChildren.Reverse();
                    work.AddRange(resChildren);
                    resChildren.Clear();
                }
            }
            return result;
        }

        private TypeWriterResult WriteTypeOrSymbol(Node node, bool isSymbolWalk)
        {
            int actualPos = ScannerUtil.SkipTrivia(currentSourceFile.Text(), node.Pos());
            int line = ScannerUtil.GetECMALineOfPosition(currentSourceFile, actualPos);
            string sourceText = ScannerUtil.GetSourceTextOfNodeFromSourceFile(currentSourceFile, node, false);
            var (fileChecker, done) = GetTypeCheckerForCurrentFile();
            try
            {
                var ctx = PrinterUtil.NewEmitContext();

                if (!isSymbolWalk)
                {
                    // Don't try to get the type of something that's already a type.
                    // Exception for `T` in `type T = something` because that may evaluate to some interesting type.
                    if (AstUtil.IsPartOfTypeNode(node) ||
                        (node.Kind == Kind.AsExpression || node.Kind == Kind.SatisfiesExpression) && (node.Type().Flags & NodeFlags.Reparsed) != 0 ||
                        AstUtil.IsIdentifier(node) &&
                        (AstUtil.GetMeaningFromDeclaration(node.Parent) & SemanticMeaning.Value) == 0 &&
                        !(AstUtil.IsTypeOrJSTypeAliasDeclaration(node.Parent) && node == node.Parent.Name()))
                    {
                        return null;
                    }
                    if (AstUtil.IsOmittedExpression(node))
                    {
                        return null;
                    }

                    TsSharp.Checking.Type t = null;
                    // Workaround to ensure we output 'C' instead of 'typeof C' for base class expressions
                    if (AstUtil.IsExpressionWithTypeArgumentsInClassExtendsClause(node.Parent))
                    {
                        t = fileChecker.GetTypeAtLocation(node.Parent);
                    }
                    if (t == null || CheckerUtil.IsTypeAny(t))
                    {
                        t = fileChecker.GetTypeAtLocation(node);
                    }
                    string typeString;
                    if (!hadErrorBaseline &&
                        CheckerUtil.IsTypeAny(t) &&
                        !AstUtil.IsBindingElement(node.Parent) &&
                        !AstUtil.IsPropertyAccessOrQualifiedName(node.Parent) &&
                        !AstUtil.IsLabelName(node) &&
                        !AstUtil.IsGlobalScopeAugmentation(node.Parent) &&
                        !AstUtil.IsMetaProperty(node.Parent) &&
                        !IsImportStatementName(node) &&
                        !IsExportStatementName(node) &&
                        !IsIntrinsicJsxTag(node, currentSourceFile))
                    {
                        typeString = t.AsIntrinsicType().IntrinsicName();
                    }
                    else
                    {
                        var builder = CheckerUtil.NewNodeBuilder(fileChecker, ctx);
                        var typeFormatFlags = TypeFormatFlags.NoTruncation | TypeFormatFlags.AllowUniqueESSymbolType | TypeFormatFlags.GenerateNamesForShadowedTypeParams;
                        var typeNode = builder.TypeToTypeNode(t, node.Parent, (NbFlags)(typeFormatFlags & TypeFormatFlags.NodeBuilderFlagsMask) | NbFlags.IgnoreErrors, NbInternalFlags.AllowUnresolvedNames, null);
                        if (AstUtil.IsIdentifier(node) && AstUtil.IsTypeAliasDeclaration(node.Parent) && node.Parent.Name() == node && AstUtil.IsIdentifier(typeNode) && typeNode.Text() == node.Text())
                        {
                            // for a complex type alias `type T = ...`, showing "T : T" isn't very helpful for type tests. When the type produced is the same as
                            // the name of the type alias, recreate the type string without reusing the alias name
                            typeNode = builder.TypeToTypeNode(t, node.Parent, (NbFlags)((typeFormatFlags | TypeFormatFlags.InTypeAlias) & TypeFormatFlags.NodeBuilderFlagsMask) | NbFlags.IgnoreErrors, NbInternalFlags.AllowUnresolvedNames, null);
                        }

                        // !!! TODO: port underline printer, memoize
                        var writer = PrinterUtil.NewTextWriter("", 0);
                        var printer = PrinterUtil.NewPrinter(new PrinterOptions { RemoveComments = true }, new PrintHandlers(), ctx);
                        printer.Write(typeNode, currentSourceFile, writer, null);
                        typeString = writer.String();
                    }
                    return new TypeWriterResult
                    {
                        Line = line,
                        SourceText = sourceText,
                        Type = typeString,
                    };
                }

                var symbol = fileChecker.GetSymbolAtLocation(node);
                if (symbol == null)
                {
                    return null;
                }

                var symbolString = new StringBuilder(256);
                symbolString.Append("Symbol(");
                symbolString.Append(AstUtil.EscapeAllInternalSymbolNames(fileChecker.SymbolToStringEx(symbol, node.Parent, SymbolFlags.None, SymbolFormatFlags.AllowAnyNodeKind)));
                int count = 0;
                var declarations = symbol.Declarations() ?? [];
                foreach (var declaration in declarations)
                {
                    if (count >= 5)
                    {
                        symbolString.Append(" ... and ").Append((declarations.Length - count).ToString(CultureInfo.InvariantCulture)).Append(" more");
                        break;
                    }
                    count++;
                    symbolString.Append(", ");
                    if (declarationTextCache.TryGetValue(declaration, out string declText))
                    {
                        symbolString.Append(declText);
                        continue;
                    }
                    var declSourceFile = AstUtil.GetSourceFileOfNode(declaration);
                    var (declLine, declChar) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(declSourceFile, declaration.Pos());
                    string fileName = declSourceFile.FileName().BaseName();
                    symbolString.Append("Decl(");
                    symbolString.Append(fileName);
                    symbolString.Append(", ");
                    if (IsDefaultLibraryFile(fileName))
                    {
                        symbolString.Append("--, --)");
                    }
                    else
                    {
                        symbolString.Append(declLine.ToString(CultureInfo.InvariantCulture)).Append(", ").Append(declChar.ToString(CultureInfo.InvariantCulture)).Append(')');
                    }
                }
                symbolString.Append(')');
                return new TypeWriterResult
                {
                    Line = line,
                    SourceText = sourceText,
                    Symbol = symbolString.ToString(),
                };
            }
            finally
            {
                done();
            }
        }
    }

    private static bool IsImportStatementName(Node node)
    {
        if (AstUtil.IsImportSpecifier(node.Parent) && (node == node.Parent.Name() || node == node.Parent.PropertyName()))
        {
            return true;
        }
        if (AstUtil.IsImportClause(node.Parent) && node == node.Parent.Name())
        {
            return true;
        }
        if (AstUtil.IsImportEqualsDeclaration(node.Parent) && node == node.Parent.Name())
        {
            return true;
        }
        return false;
    }

    private static bool IsExportStatementName(Node node)
    {
        if (AstUtil.IsExportAssignment(node.Parent) && node == node.Parent.Expression())
        {
            return true;
        }
        if (AstUtil.IsExportSpecifier(node.Parent) && (node == node.Parent.Name() || node == node.Parent.PropertyName()))
        {
            return true;
        }
        return false;
    }

    private static bool IsIntrinsicJsxTag(Node node, SourceFile sourceFile)
    {
        if (!(AstUtil.IsJsxOpeningElement(node.Parent) || AstUtil.IsJsxClosingElement(node.Parent) || AstUtil.IsJsxSelfClosingElement(node.Parent)))
        {
            return false;
        }
        if (node.Parent.TagName() != node)
        {
            return false;
        }
        string text = ScannerUtil.GetSourceTextOfNodeFromSourceFile(sourceFile, node, false);
        return ScannerUtil.IsIntrinsicJsxName(text);
    }
}
