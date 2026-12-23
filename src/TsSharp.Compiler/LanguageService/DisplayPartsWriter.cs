// Ported from TypeScript v7.1.2: tsc/internal/ls/displaypartswriter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;

namespace TsSharp.LanguageServices;

/// <summary>
/// displayPartsWriter implements EmitTextWriter and captures classified text runs
/// for VS colorized labels, while also building a plain string.
/// When vsCapability is false, only the plain string is built; runs are skipped.
/// </summary>
internal sealed class displayPartsWriter(bool vsCapability) : EmitTextWriter
{
    internal bool VSCapability => vsCapability;

    private readonly StringBuilder builder = new();
    private readonly List<VSClassifiedTextRun> runs = [];

    /// <summary>The last character of what was written last, which is all that Go's lastWritten serves for. '\0' if nothing was written.</summary>
    private char lastWritten;

    private void addRun(ClassificationTypeName classification, ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return;
        }
        if (vsCapability)
        {
            runs.Add(new VSClassifiedTextRun
            {
                ClassificationTypeName = classification.ToString(),
                Text = text.ToString(),
            });
        }
        lastWritten = text[^1];
        builder.Append(text);
    }

    /// <summary>WriteClassified writes text with an explicit classification type.</summary>
    public void WriteClassified(ReadOnlySpan<char> text, ClassificationTypeName classification) => addRun(classification, text);

    /// <summary>WriteFrom copies the accumulated content from another displayPartsWriter.</summary>
    public void WriteFrom(displayPartsWriter other)
    {
        builder.Append(other.builder);
        if (vsCapability)
        {
            runs.AddRange(other.runs);
        }
        if (other.lastWritten != '\0')
        {
            lastWritten = other.lastWritten;
        }
    }

    public VSClassifiedTextRun[] GetRuns() => runs.ToArray();

    public string String() => builder.ToString();

    public void Clear()
    {
        lastWritten = '\0';
        builder.Clear();
        runs.Clear();
    }

    public void DecreaseIndent()
    {
    }

    public int GetColumn() => 0;

    public int GetIndent() => 0;

    public int GetLine() => 0;

    public int GetTextPos() => builder.Length; // UTF16: Go counts bytes.

    public bool HasTrailingComment() => false;

    public bool HasTrailingWhitespace() => builder.Length != 0 && StringUtil.IsWhiteSpaceLike(lastWritten);

    public void IncreaseIndent()
    {
    }

    public bool IsAtStartOfLine() => false;

    public void RawWrite(ReadOnlySpan<char> s) => addRun(ClassificationTypeName.Text, s);

    public void Write(ReadOnlySpan<char> s) => addRun(ClassificationTypeName.Text, s);

    // Strada's writeComment uses unknownWrite → SymbolDisplayPartKind.text → "text"
    public void WriteComment(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.Text, text);

    public void WriteKeyword(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.Keyword, text);

    public void WriteLine() => addRun(ClassificationTypeName.WhiteSpace, " ");

    public void WriteLineForce(bool force) => addRun(ClassificationTypeName.WhiteSpace, " ");

    // Strada's writeLiteral → SymbolDisplayPartKind.stringLiteral → "string"
    public void WriteLiteral(ReadOnlySpan<char> s) => addRun(ClassificationTypeName.String, s);

    public void WriteOperator(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.Operator, text);

    public void WriteParameter(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.ParameterName, text);

    public void WriteProperty(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.PropertyName, text);

    public void WritePunctuation(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.Punctuation, text);

    public void WriteSpace(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.WhiteSpace, text);

    public void WriteStringLiteral(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.String, text);

    public void WriteSymbol(ReadOnlySpan<char> text, Symbol symbol) => addRun(classificationForSymbol(symbol), text);

    public void WriteTrailingSemicolon(ReadOnlySpan<char> text) => addRun(ClassificationTypeName.Punctuation, text);

    /// <summary>
    /// classificationForSymbol determines the Roslyn classification type name based on a symbol's flags.
    /// Matches the Strada translation chain: displayPartKind() → GetClassificationName().
    /// </summary>
    private static ClassificationTypeName classificationForSymbol(Symbol symbol)
    {
        if (symbol == null)
        {
            return ClassificationTypeName.Text;
        }
        var flags = symbol.Flags();
        return true switch
        {
            _ when (flags & SymbolFlags.Variable) != 0 =>
                isFirstDeclarationOfSymbolParameter(symbol) ? ClassificationTypeName.ParameterName : ClassificationTypeName.LocalName,
            _ when (flags & (SymbolFlags.Property | SymbolFlags.GetAccessor | SymbolFlags.SetAccessor)) != 0 => ClassificationTypeName.PropertyName,
            _ when (flags & SymbolFlags.EnumMember) != 0 => ClassificationTypeName.FieldName,
            _ when (flags & SymbolFlags.Function) != 0 => ClassificationTypeName.MethodName,
            _ when (flags & SymbolFlags.Class) != 0 => ClassificationTypeName.ClassName,
            _ when (flags & SymbolFlags.Interface) != 0 => ClassificationTypeName.InterfaceName,
            _ when (flags & SymbolFlags.Enum) != 0 => ClassificationTypeName.EnumName,
            _ when (flags & SymbolFlags.Module) != 0 => ClassificationTypeName.ModuleName,
            _ when (flags & SymbolFlags.Method) != 0 => ClassificationTypeName.MethodName,
            _ when (flags & SymbolFlags.TypeParameter) != 0 => ClassificationTypeName.TypeParameterName,
            _ when (flags & (SymbolFlags.TypeAlias | SymbolFlags.Alias)) != 0 => ClassificationTypeName.Identifier,
            _ => ClassificationTypeName.Text,
        };
    }

    /// <summary>isFirstDeclarationOfSymbolParameter checks if the symbol's first declaration is a parameter.</summary>
    private static bool isFirstDeclarationOfSymbolParameter(Symbol symbol) => symbol.Declarations() is [{ Kind: Kind.Parameter }, ..];
}
