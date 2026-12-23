// Ported from TypeScript v7.1.2: tsc/internal/ls/autoinsert.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    public (VSOnAutoInsertResponse, Exception) ProvideOnAutoInsert(Context ctx, VSOnAutoInsertParams @params)
    {
        if (UserPreferences().AutoClosingTags.IsFalse() || @params.VSCh != ">")
        {
            return default;
        }

        var (_, sourceFile) = getProgramAndFile(@params.VSTextDocument.Uri);
        var positions = converters.FromLSPPositionForSourceFile(sourceFile, @params.VSPosition, Feature.AutoInsert);
        if (positions is not [var mapped] || !mapped.Fidelity.IsExact())
        {
            return default;
        }

        var token = AstNavUtil.FindPrecedingToken(mapped.Script, mapped.Position);
        if (token == null)
        {
            return default;
        }

        string closingText;
        if (elementOf(token, Kind.JsxOpeningElement, Kind.JsxElement) is { } element && isUnclosedTag(element.AsJsxElement()))
        {
            // Slight divergence from Strada - we don't use the verbatim text from the opening tag.
            closingText = "</" + EntityNameToString(element.AsJsxElement().OpeningElement.TagName(), ScannerUtil.GetTextOfNode) + ">";
        }
        else if (elementOf(token, Kind.JsxOpeningFragment, Kind.JsxFragment) is { } fragment && isUnclosedFragment(fragment.AsJsxFragment()))
        {
            closingText = "</>";
        }
        else
        {
            return default;
        }

        return (new VSOnAutoInsertResponseItem
        {
            VSTextEditFormat = InsertTextFormat.Snippet,
            VSTextEdit = new TextEdit
            {
                Range = new Range(@params.VSPosition, @params.VSPosition),
                // Tag names can contain `$` (valid JSX identifier characters), so
                // escape the closing text to avoid being interpreted as a snippet
                // placeholder/variable.
                NewText = "$0" + escapeSnippetText(closingText),
            },
        }, null);

        // The element whose opening tag the token ends, or whose text it is.
        static Node elementOf(Node token, Kind opening, Kind element) =>
            token.Kind == Kind.GreaterThanToken && token.Parent.Kind == opening ? token.Parent.Parent
            : IsJsxText(token) && token.Parent.Kind == element ? token.Parent
            : null;
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isUnclosedTag(JsxElement node)
    {
        var openingElement = node.OpeningElement;
        if (!TagNamesAreEquivalent(openingElement.TagName(), node.ClosingElement.TagName()))
        {
            return true;
        }
        return IsJsxElement(node.Parent) && node.Parent.AsJsxElement() is var parent
            && TagNamesAreEquivalent(openingElement.TagName(), parent.OpeningElement.TagName()) && isUnclosedTag(parent);
    }

    internal static bool isUnclosedFragment(JsxFragment node) =>
        (node.ClosingFragment.Flags & NodeFlags.ThisNodeHasError) != 0
        || IsJsxFragment(node.Parent) && isUnclosedFragment(node.Parent.AsJsxFragment());
}
