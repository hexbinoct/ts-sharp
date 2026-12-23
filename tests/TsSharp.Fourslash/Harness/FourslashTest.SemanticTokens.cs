// Ported from TypeScript v7.1.2: tsc/internal/fourslash/semantictokens.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.Fourslash;

internal sealed class SemanticToken
{
    public string Type = "";
    public string Text = "";
}

internal sealed partial class FourslashTest
{
    public void VerifySemanticTokens(T t, SemanticToken[] expected)
    {
        SemanticTokensOrNull result = sendRequest(t, Methods.TextDocumentSemanticTokensFullInfo, new SemanticTokensParams { TextDocument = activeDocument() });
        if (result.SemanticTokens is not { } tokens)
        {
            if (expected.Length != 0) t.Fatal("Expected semantic tokens but got nil");
            return;
        }

        // Decode the semantic tokens using token types/modifiers from the test configuration
        List<SemanticToken> actual = decodeSemanticTokens(tokens.Data);

        // Compare with expected
        if (actual.Count != expected.Length)
        {
            t.Fatal($"Expected {expected.Length} semantic tokens, got {actual.Count}\n{Comparison.Diff.Text("actual", "expected", formatSemanticTokens(actual), formatSemanticTokens(expected))}");
        }
        for (int i = 0; i < expected.Length; i++)
        {
            SemanticToken exp = expected[i], act = actual[i];
            if (exp.Type != act.Type || exp.Text != act.Text)
            {
                t.Error($"Token {i} mismatch:\n  Expected: {{Type: {Strconv.Quote(exp.Type)}, Text: {Strconv.Quote(exp.Text)}}}\n  Actual:   {{Type: {Strconv.Quote(act.Type)}, Text: {Strconv.Quote(act.Text)}}}");
            }
        }
    }

    private List<SemanticToken> decodeSemanticTokens(uint[] data)
    {
        if (data.Length % 5 != 0) throw new InvalidOperationException($"Invalid semantic tokens data length: {data.Length}");

        scriptInfo script = getScriptInfo(activeFilename);
        var tokens = new List<SemanticToken>();
        uint line = 0;
        uint character = 0;
        for (int i = 0; i < data.Length; i += 5)
        {
            // Calculate absolute position
            line += data[i];
            character = data[i] == 0 ? character + data[i + 1] : data[i + 1];

            // Build full type string (type.modifier1.modifier2)
            var type = new StringBuilder(semanticTokenTypes[data[i + 3]]);
            for (int modifier = 0; modifier < semanticTokenModifiers.Length; modifier++)
            {
                if ((data[i + 4] & (1u << modifier)) != 0) type.Append('.').Append(semanticTokenModifiers[modifier]);
            }

            int start = converters.LineAndCharacterToPosition(script, new Position(line, character));
            int end = converters.LineAndCharacterToPosition(script, new Position(line, character + data[i + 2]));
            tokens.Add(new SemanticToken { Type = type.ToString(), Text = script.content[start..end] });
        }
        return tokens;
    }

    private static string formatSemanticTokens(IReadOnlyList<SemanticToken> tokens)
    {
        var lines = new List<string>();
        foreach (SemanticToken token in tokens) lines.Add($"{{Type: {Strconv.Quote(token.Type)}, Text: {Strconv.Quote(token.Text)}}}");
        return string.Join('\n', lines);
    }
}
