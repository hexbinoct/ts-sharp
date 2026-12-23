// Ported from TypeScript v7.1.2: tsc/internal/ls/linkedediting.go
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
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    // allow the client to match more than valid tag names. This allows linked editing when typing is in progress or tag name is incomplete
    private const string jsxTagWordPattern = "[a-zA-Z0-9:\\-\\._$]*";

    public (LinkedEditingRangeResponse, Exception) ProvideLinkedEditingRange(Context ctx, LinkedEditingRangeParams @params)
    {
        var (_, sourceFile) = getProgramAndFile(@params.TextDocument.Uri);
        var positions = converters.FromLSPPositionForSourceFile(sourceFile, @params.Position, Feature.LinkedEditing);
        if (positions is not [var mapped] || !mapped.Fidelity.IsExact())
        {
            return default;
        }
        sourceFile = mapped.Script;
        int position = mapped.Position;
        var token = AstNavUtil.FindPrecedingToken(sourceFile, position);

        if (token == null || token.Parent.Kind == Kind.SourceFile)
        {
            return default;
        }

        if (IsJsxFragment(token.Parent.Parent))
        {
            var fragment = token.Parent.Parent.AsJsxFragment();
            var openFragment = fragment.OpeningFragment;
            var closeFragment = fragment.ClosingFragment;
            if (((openFragment.Flags | closeFragment.Flags) & NodeFlags.ThisNodeOrAnySubNodesHasError) != 0)
            {
                return default;
            }

            int openPos = AstNavUtil.GetStartOfNode(openFragment, sourceFile, false) + "<".Length;
            int closePos = AstNavUtil.GetStartOfNode(closeFragment, sourceFile, false) + "</".Length;

            // only allows linked editing right after opening bracket: <| ></| >
            if (position != openPos && position != closePos)
            {
                return default;
            }

            var (openLineChar, openFidelity) = converters.ToLSPPositionForFeature(sourceFile, openPos, Feature.LinkedEditing);
            var (closeLineChar, closeFidelity) = converters.ToLSPPositionForFeature(sourceFile, closePos, Feature.LinkedEditing);
            if (!openFidelity.IsExact() || !closeFidelity.IsExact())
            {
                return default;
            }
            return (new LinkedEditingRanges
            {
                Ranges =
                [
                    new Range(openLineChar, openLineChar), // only return start position for opening tag since the length of a fragment is always 3 and it is unlikely user will type in the middle of a fragment tag
                    new Range(closeLineChar, closeLineChar),
                ],
                WordPattern = jsxTagWordPattern,
            }, null);
        }
        else
        {
            // determines if the cursor is in an element tag
            var tag = FindAncestor(token.Parent, static n => IsJsxOpeningElement(n) || IsJsxClosingElement(n));
            if (tag == null)
            {
                return default;
            }

            var jsxElement = tag.Parent.AsJsxElement();
            var openTag = jsxElement.OpeningElement;
            var closeTag = jsxElement.ClosingElement;

            int openTagNameStart = AstNavUtil.GetStartOfNode(openTag.TagName(), sourceFile, false);
            int openTagNameEnd = openTag.TagName().End();
            int closeTagNameStart = AstNavUtil.GetStartOfNode(closeTag.TagName(), sourceFile, false);
            int closeTagNameEnd = closeTag.TagName().End();
            // do not return linked cursors if tags are not well-formed
            if (openTagNameStart == AstNavUtil.GetStartOfNode(openTag, sourceFile, false) || closeTagNameStart == AstNavUtil.GetStartOfNode(closeTag, sourceFile, false)
                || openTagNameEnd == openTag.End() || closeTagNameEnd == closeTag.End())
            {
                return default;
            }
            // only return linked cursors if the cursor is within a tag name
            if (!(openTagNameStart <= position && position <= openTagNameEnd || closeTagNameStart <= position && position <= closeTagNameEnd))
            {
                return default;
            }

            // only return linked cursors if text in both tags is identical
            if (ScannerUtil.GetTextOfNode(openTag.TagName()) != ScannerUtil.GetTextOfNode(closeTag.TagName()))
            {
                return default;
            }

            var (openRange, openFidelity) = converters.ToLSPRangeForFeature(sourceFile, new TextRange(openTagNameStart, openTagNameEnd), Feature.LinkedEditing);
            var (closeRange, closeFidelity) = converters.ToLSPRangeForFeature(sourceFile, new TextRange(closeTagNameStart, closeTagNameEnd), Feature.LinkedEditing);
            if (!openFidelity.IsExact() || !closeFidelity.IsExact())
            {
                return default;
            }

            return (new LinkedEditingRanges { Ranges = [openRange, closeRange], WordPattern = jsxTagWordPattern }, null);
        }
    }
}
