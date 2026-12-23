// Ported from TypeScript v7.1.2: tsc/internal/ls/jsdoc.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using Kind = TsSharp.Ast.Kind;

namespace TsSharp.LanguageServices;

/// <summary>
/// JSDocTagInfo mirrors Strada's `JSDocTagInfo`, but renders the tag's text as a
/// plain string instead of `SymbolDisplayPart[]`.
/// </summary>
public readonly record struct JSDocTagInfo(string Name, string Text);

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// GetSymbolDocumentationComment renders a symbol's documentation comment as plain text.
    /// It backs the API's Symbol.getDocumentationComment and mirrors Strada's
    /// getJsDocCommentsFromDeclarations: comments are gathered from each unique declaration,
    /// deduplicated, and joined with line breaks. Like Strada, it does not resolve aliases —
    /// consumers resolve aliases themselves (via getAliasedSymbol) and re-query if desired.
    /// </summary>
    public static string GetSymbolDocumentationComment(Checker c, Symbol symbol)
    {
        if (symbol == null)
        {
            return "";
        }
        var parts = new List<string>();
        var seen = new HashSet<Node>();
        foreach (var decl in symbol.Declarations() ?? [])
        {
            if (decl == null || !seen.Add(decl))
            {
                continue;
            }
            string doc = getDocumentationFromDeclaration(noMappedLocation, c, symbol, decl, decl, MarkupKind.PlainText, true /*commentOnly*/);
            if (doc != "" && !parts.Contains(doc))
            {
                parts.Add(doc);
            }
        }
        return string.Join('\n', parts);
    }

    /// <summary>
    /// GetSymbolJSDocTags collects a symbol's JSDoc tags. It backs the API's Symbol.getJsDocTags
    /// and mirrors Strada's getJsDocTagsFromDeclarations, except each tag's text is rendered as a
    /// plain string rather than SymbolDisplayPart[]. Tags with no text have an empty Text field.
    /// </summary>
    public static List<JSDocTagInfo> GetSymbolJSDocTags(Symbol symbol)
    {
        var infos = new List<JSDocTagInfo>();
        if (symbol == null)
        {
            return infos;
        }
        var seen = new HashSet<Node>();
        foreach (var decl in symbol.Declarations() ?? [])
        {
            if (decl == null || !seen.Add(decl))
            {
                continue;
            }
            var tags = declarationJSDocTags(decl);
            // Skip comments containing @typedef/@callback since they're not associated with a
            // particular declaration, unless they also carry @param/@return (treated as local docs).
            bool hasTypedef = CoreUtil.Some<Node>(tags, static t => t.Kind is Kind.JSDocTypedefTag or Kind.JSDocCallbackTag);
            bool hasParamOrReturn = CoreUtil.Some<Node>(tags, static t => t.Kind is Kind.JSDocParameterTag or Kind.JSDocReturnTag);
            if (hasTypedef && !hasParamOrReturn)
            {
                continue;
            }
            foreach (var tag in tags)
            {
                infos.Add(new JSDocTagInfo(tag.TagName().Text(), getJSDocTagText(tag)));
            }
        }
        return infos;
    }

    /// <summary>
    /// declarationJSDocTags returns the JSDoc tags associated with a declaration, walking the
    /// JSDoc comment location chain like the checker's getAllJSDocTags.
    /// </summary>
    internal static Node[] declarationJSDocTags(Node node)
    {
        if ((node.Flags & NodeFlags.JSDoc) == 0)
        {
            for (var current = node; current != null; current = GetNextJSDocCommentLocation(current))
            {
                if (getJSDoc(current)?.AsJSDoc().Tags is { } tags)
                {
                    return tags.Nodes;
                }
            }
        }
        return [];
    }

    /// <summary>
    /// getJSDocTagText renders the text of a single JSDoc tag as a plain string, mirroring
    /// Strada's getCommentDisplayParts collapsed from SymbolDisplayPart[] to a string.
    /// </summary>
    internal static string getJSDocTagText(Node tag)
    {
        string comment = ScannerUtil.GetTextOfJSDocComment(tag.CommentList());
        // The text of the node and the comment, or only the comment without a node.
        string addComment(Node node) =>
            node == null ? comment
            : comment == "" ? ScannerUtil.GetTextOfNode(node)
            : ScannerUtil.GetTextOfNode(node) + " " + comment;
        switch (tag.Kind)
        {
            case Kind.JSDocThrowsTag:
                return addComment(tag.AsJSDocThrowsTag().TypeExpression);
            case Kind.JSDocImplementsTag:
                return addComment(tag.AsJSDocImplementsTag().ClassName);
            case Kind.JSDocAugmentsTag:
                return addComment(tag.AsJSDocAugmentsTag().ClassName);
            case Kind.JSDocTemplateTag:
                var templateTag = tag.AsJSDocTemplateTag();
                var b = new StringBuilder();
                if (templateTag.Constraint != null)
                {
                    b.Append(ScannerUtil.GetTextOfNode(templateTag.Constraint));
                }
                if (templateTag.TypeParameters != null)
                {
                    var typeParameters = templateTag.TypeParameters.Nodes;
                    for (int i = 0; i < typeParameters.Length; i++)
                    {
                        if (i == 0 && b.Length != 0)
                        {
                            b.Append(' ');
                        }
                        if (i != 0)
                        {
                            b.Append(", ");
                        }
                        b.Append(ScannerUtil.GetTextOfNode(typeParameters[i]));
                    }
                }
                if (comment != "")
                {
                    if (b.Length != 0)
                    {
                        b.Append(' ');
                    }
                    b.Append(comment);
                }
                return b.ToString();
            case Kind.JSDocTypeTag:
                return addComment(tag.AsJSDocTypeTag().TypeExpression);
            case Kind.JSDocSatisfiesTag:
                return addComment(tag.AsJSDocSatisfiesTag().TypeExpression);
            case Kind.JSDocSeeTag:
                return addComment(tag.AsJSDocSeeTag().NameExpression);
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                return addComment(tag.Name());
            default:
                return comment;
        }
    }

    internal static Node getJSDoc(Node node) => CoreUtil.LastOrNil<Node>(node.JSDoc(null));

    internal static Node getJSDocOrTag(Checker c, Node node, Set<Symbol> seenSymbols)
    {
        if (node == null)
        {
            return null;
        }
        if (getJSDoc(node) is { } ownJSDoc)
        {
            return ownJSDoc;
        }
        if (IsParameterDeclaration(node))
        {
            var name = node.Name();
            // For binding patterns, match JSDoc @param tags by position rather than by name
            return IsBindingPattern(name)
                ? getJSDocParameterTagByPosition(c, node)
                : getMatchingJSDocTag(c, node.Parent, name.Text(), isMatchingParameterTag, seenSymbols);
        }
        else if (IsTypeParameterDeclaration(node))
        {
            return getMatchingJSDocTag(c, node.Parent, node.Name().Text(), isMatchingTemplateTag, seenSymbols);
        }
        else if (IsVariableDeclaration(node) && IsVariableDeclarationList(node.Parent) && CoreUtil.FirstOrNil<Node>(node.Parent.AsVariableDeclarationList().Declarations.Nodes) == node)
        {
            return getJSDocOrTag(c, node.Parent.Parent, seenSymbols);
        }
        else if ((IsFunctionExpressionOrArrowFunction(node) || IsClassExpression(node)) &&
            (IsVariableDeclaration(node.Parent) || IsPropertyDeclaration(node.Parent) || IsPropertyAssignment(node.Parent)) && node.Parent.Initializer() == node)
        {
            return getJSDocOrTag(c, node.Parent, seenSymbols);
        }
        else if (IsBindingElement(node) && IsObjectBindingPattern(node.Parent))
        {
            var name = node.PropertyNameOrName();
            if (IsIdentifier(name) && c.GetTypeAtLocation(node.Parent) is { } objectType && c.GetPropertyOfType(objectType, name.Text()) is { } prop)
            {
                foreach (var d in prop.Declarations() ?? [])
                {
                    if (getJSDoc(d) is { } jsdoc)
                    {
                        return jsdoc;
                    }
                }
            }
        }
        if (node.Symbol() is { } symbol && node.Parent != null)
        {
            if (IsFunctionDeclaration(node) || IsMethodDeclaration(node) || IsMethodSignatureDeclaration(node) || IsConstructorDeclaration(node) || IsConstructSignatureDeclaration(node))
            {
                var firstSignature = CoreUtil.Find<Node>(symbol.Declarations(), IsFunctionLike);
                if (firstSignature != null && node != firstSignature && getJSDocOrTag(c, firstSignature, seenSymbols) is { } jsDoc)
                {
                    return jsDoc;
                }
            }
            if (IsClassOrInterfaceLike(node.Parent))
            {
                var classType = c.GetDeclaredTypeOfSymbol(node.Parent.Symbol());
                // For static members, use the checker's base constructor type resolution.
                // This correctly handles intersection constructor types from mixins
                // (e.g., typeof MixinClass & T) by preserving the full intersection.
                var baseTypes = HasStaticModifier(node)
                    ? [c.GetApparentType(c.GetBaseConstructorTypeOfClass(classType))]
                    : c.GetBaseTypes(classType);
                foreach (var baseType in baseTypes ?? [])
                {
                    if (c.GetPropertyOfType(baseType, symbol.Name()) is { } prop && prop.ValueDeclaration() != null && seenSymbols.AddIfAbsent(prop)
                        && getJSDocOrTag(c, prop.ValueDeclaration(), seenSymbols) is { } jsDoc)
                    {
                        return jsDoc;
                    }
                }
            }
        }
        return null;
    }

    internal static Node getMatchingJSDocTag(Checker c, Node node, string name, Func<Node, string, bool> match, Set<Symbol> seenSymbols)
    {
        if (getJSDocOrTag(c, node, seenSymbols) is { Kind: Kind.JSDoc } jsdoc && jsdoc.AsJSDoc().Tags is { } tags)
        {
            foreach (var tag in tags.Nodes)
            {
                if (match(tag, name))
                {
                    return tag;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// getJSDocParameterTagByPosition finds a JSDoc @param tag for a binding pattern parameter by position.
    /// Since binding patterns don't have a simple name, we match the @param tag at the same index as the parameter.
    /// </summary>
    internal static Node getJSDocParameterTagByPosition(Checker c, Node param)
    {
        var parent = param.Parent;
        if (parent == null)
        {
            return null;
        }

        // Find the parameter's index in the parent's parameters list
        int paramIndex = Array.IndexOf(parent.Parameters(), param);
        if (paramIndex < 0)
        {
            return null;
        }

        // Get the JSDoc for the parent function/method
        if (getJSDocOrTag(c, parent, new Set<Symbol>()) is not { Kind: Kind.JSDoc } jsdoc || jsdoc.AsJSDoc().Tags is not { } tags)
        {
            return null;
        }

        int paramTagIndex = 0;
        foreach (var tag in tags.Nodes)
        {
            if (tag.Kind == Kind.JSDocParameterTag)
            {
                if (paramTagIndex == paramIndex)
                {
                    return tag;
                }
                paramTagIndex++;
            }
        }
        return null;
    }

    internal static bool isMatchingParameterTag(Node tag, string name) =>
        tag.Kind == Kind.JSDocParameterTag && isNodeWithName(tag, name);

    internal static bool isMatchingTemplateTag(Node tag, string name)
    {
        if (tag.Kind == Kind.JSDocTemplateTag)
        {
            foreach (var tp in tag.TypeParameters() ?? [])
            {
                if (isNodeWithName(tp, name))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static bool isNodeWithName(Node node, string name)
    {
        var nodeName = node.Name();
        return IsIdentifier(nodeName) && nodeName.Text() == name;
    }

    internal static (Location, Fidelity) noMappedLocation(SourceFile file, TextRange fileRange) => (default, Fidelity.None);
}
