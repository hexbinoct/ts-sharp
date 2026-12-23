// Ported from TypeScript v7.1.2: tsc/internal/ls/hover.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using Flags = TsSharp.NodeBuilding.Flags;
using InternalFlags = TsSharp.NodeBuilding.InternalFlags;
using Kind = TsSharp.Ast.Kind;
using Range = TsSharp.Lsp.LsProto.Range;
using Signature = TsSharp.Checking.Signature;
using SignatureKind = TsSharp.Checking.SignatureKind;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

/// <summary>Where a declaration is, for the links in documentation.</summary>
internal delegate (Location location, Fidelity fidelity) documentationLocationMapper(SourceFile file, TextRange fileRange);

/// <summary>symbolDisplayInfo holds the result of getSymbolDisplayPartsDocumentationAndSymbolKind.</summary>
internal readonly record struct symbolDisplayInfo(displayPartsWriter displayParts, Node declaration = null);

public sealed partial class LanguageService
{
    public (HoverResponse, Exception) ProvideHover(Context ctx, HoverParams @params)
    {
        var caps = LsProtoUtil.GetClientCapabilities(ctx);
        var contentFormat = LsProtoUtil.PreferredMarkupKind(caps.TextDocument.Hover.ContentFormat);

        int verbosityLevel = @params.VerbosityLevel ?? 0;

        var (program, file) = getProgramAndFile(@params.TextDocument.Uri);
        var positions = converters.FromLSPPositionForSourceFile(file, @params.Position, Feature.Hover);
        var hovers = new List<Hover>();
        foreach (var projection in positions)
        {
            if (!projection.Fidelity.IsSingleSegment())
            {
                continue;
            }
            file = projection.Script;
            int position = projection.Position;
            var node = AstNavUtil.GetTouchingPropertyName(file, position);
            if (IsSourceFile(node) || IsPropertyAccessOrQualifiedName(node) && LanguageServiceUtil.isInComment(file, position, node) == null)
            {
                // Avoid giving quickInfo for the sourceFile as a whole or inside the comment of a/**/.b
                continue;
            }
            var (c, done) = program.GetTypeCheckerForFile(ctx, file);
            try
            {
                if (getHover(c, node, contentFormat, verbosityLevel, caps) is { } hover)
                {
                    hovers.Add(hover);
                }
            }
            finally
            {
                done();
            }
        }
        if (hovers.Count == 0)
        {
            return default;
        }
        if (hovers.Count == 1)
        {
            return (hovers[0], null);
        }

        var combined = hovers[0];
        var contents = new List<string>(hovers.Count);
        var rawContents = new List<VSImageElementOrClassifiedTextElementOrContainerElement>();
        var commonRange = combined.Range;
        foreach (var hover in hovers)
        {
            string content = hover.Contents.MarkupContent.Value.TrimEnd('\n');
            if (!contents.Contains(content))
            {
                contents.Add(content);
                if (hover.VSRawContent != null)
                {
                    rawContents.Add(hover.VSRawContent);
                }
            }
            combined.CanIncreaseVerbosity = combined.CanIncreaseVerbosity || hover.CanIncreaseVerbosity;
            if (commonRange == null || hover.Range == null || commonRange != hover.Range)
            {
                commonRange = null;
            }
        }
        combined.Contents.MarkupContent.Value = string.Join(contentFormat == MarkupKind.Markdown ? "\n\n---\n\n" : "\n\n", contents);
        combined.Range = commonRange;
        combined.VSRawContent = rawContents.Count switch
        {
            0 => null,
            1 => rawContents[0].ContainerElement,
            _ => new VSContainerElement
            {
                Style = VSContainerElementStyle.Stacked,
                Elements = rawContents.ToArray(),
            },
        };
        return (combined, null);
    }

    /// <summary>The body of the loop of Go's ProvideHover. Null if there is nothing to say about the node.</summary>
    private Hover getHover(Checker c, Node node, MarkupKind contentFormat, int verbosityLevel, ResolvedClientCapabilities caps)
    {
        var rangeNode = LanguageServiceUtil.getNodeForQuickInfo(node);
        var symbol = LanguageServiceUtil.getSymbolAtLocationForQuickInfo(c, rangeNode);

        // Always create VerbosityContext for hover so that canExpandSymbol can signal
        // canIncreaseVerbosity even at Level 0. The nodebuilder also detects expandable
        // types at Level 0 via shouldExpandType (maxExpansionDepth = 0).
        int maxTruncLen = UserPreferences().MaximumHoverLength;
        if (maxTruncLen <= 0)
        {
            maxTruncLen = 500;
        }
        var vc = new VerbosityContext
        {
            Level = verbosityLevel,
            MaxTruncationLength = maxTruncLen,
        };

        bool vsCapability = caps.VSSupportsVisualStudioExtensions;
        var (quickInfo, documentation, vsDocumentation, quickInfoRuns) = getQuickInfoAndDocumentationForSymbol(c, symbol, rangeNode, contentFormat, vc, vsCapability);
        if (quickInfo == "")
        {
            return null;
        }
        var rangeFile = GetSourceFileOfNode(rangeNode);
        var textRange = LanguageServiceUtil.getRangeOfNode(rangeNode, rangeFile, null /*endNode*/);
        var (hoverRange, hoverFidelity) = converters.ToLSPRangeForFeature(rangeFile, textRange, Feature.Hover);

        var hover = new Hover
        {
            Contents = new MarkupContent
            {
                Kind = contentFormat,
                Value = (contentFormat == MarkupKind.Markdown ? LanguageServiceUtil.formatQuickInfo(quickInfo) : quickInfo) + documentation,
            },
        };
        if (hoverFidelity.IsSingleSegment())
        {
            hover.Range = hoverRange;
        }

        if (caps.Experimental.HoverVerbosityLevel)
        {
            hover.CanIncreaseVerbosity = vc.CanIncreaseVerbosity && !vc.Truncated;
        }

        // Clients that support Visual Studio extensions (e.g. VS itself, when Corsa/Native TS Preview is
        // enabled) render `_vs_rawContent` in place of `contents`. Without it, VS shows plain markdown
        // with no symbol icon and no syntax coloring, unlike the legacy TSServer-backed hover path.
        if (vsCapability && quickInfoRuns.Length > 0)
        {
            var kind = ScriptElementKind.Keyword;
            var modifiers = ScriptElementKindModifier.None;
            if (symbol != null)
            {
                // Resolve aliases to their target before computing the icon kind, so e.g. `import { x }`
                // shows the icon for whatever `x` actually is (const, function, ...) rather than a
                // generic alias icon. GetSymbolModifiers already accounts for the alias target itself.
                var iconSymbol = symbol;
                if ((symbol.Flags() & SymbolFlags.Alias) != 0 && c.GetAliasedSymbol(symbol) is { } resolved)
                {
                    iconSymbol = resolved;
                }
                kind = LsUtilities.GetSymbolKind(c, iconSymbol, rangeNode);
                modifiers = LsUtilities.GetSymbolModifiers(c, symbol);
            }
            var imageId = LanguageServiceUtil.getVSHoverImageId(kind, modifiers);
            string docText = vsDocumentation.TrimStart('\n');
            VSClassifiedTextRun[] documentationRuns = docText == ""
                ? []
                : [new VSClassifiedTextRun { ClassificationTypeName = ClassificationTypeName.Text.ToString(), Text = docText }];
            hover.VSRawContent = LanguageServiceUtil.buildVSHoverRawContent(imageId, quickInfoRuns, documentationRuns);
        }
        return hover;
    }

    internal (string quickInfo, string documentation, string vsDocumentation, VSClassifiedTextRun[] quickInfoRuns) getQuickInfoAndDocumentationForSymbol(
        Checker c, Symbol symbol, Node node, MarkupKind contentFormat, VerbosityContext vc, bool vsCapability)
    {
        var info = LanguageServiceUtil.getQuickInfoAndDeclarationAtLocation(c, symbol, node, vc, vsCapability, LanguageServiceUtil.getMeaningFromLocation(node));
        string quickInfo = info.displayParts.String();
        if (quickInfo == "")
        {
            return ("", "", "", null);
        }

        var getMappedLocation = documentationLocationMapper(Feature.Hover);
        string documentation = LanguageServiceUtil.getDocumentationForSymbol(getMappedLocation, c, symbol, node, info.declaration, contentFormat, false /*commentOnly*/);

        // VS's rich hover (_vs_rawContent) renders documentation as plain colorized text with no Markdown
        // parser, so it can't use the tag section (@param/@returns/@example/@see, etc.) that
        // getDocumentationFromDeclaration renders with '*@tag*' bolding and ```-fenced @example blocks --
        // those would show up as literal asterisks/backticks. This also matches the legacy TSServer-backed
        // VS hover (TypeScript-VS's HoverService.cs), which only ever surfaced the JSDoc summary
        // (TSServer's quickinfo `documentation`) and never included the tag section at all (TSServer
        // exposes tags via a separate `tags` field that legacy VS hover never read). So request
        // comment-only, plain-text documentation for the VS path instead of reusing `documentation`.
        string vsDocumentation = vsCapability
            ? LanguageServiceUtil.getDocumentationForSymbol(getMappedLocation, c, symbol, node, info.declaration, MarkupKind.PlainText, true /*commentOnly*/)
            : "";

        return (quickInfo, documentation, vsDocumentation, info.displayParts.GetRuns());
    }

    internal documentationLocationMapper documentationLocationMapper(Feature feature) =>
        (file, fileRange) => sourceFileRangeToLSPLocationForFeature(file, fileRange, feature);
}

public static partial class LanguageServiceUtil
{
    internal const SymbolFormatFlags symbolFormatFlags = SymbolFormatFlags.WriteTypeParametersOrArguments | SymbolFormatFlags.UseOnlyExternalAliasing | SymbolFormatFlags.AllowAnyNodeKind | SymbolFormatFlags.UseAliasDefinedOutsideCurrentScope;
    internal const TypeFormatFlags typeFormatFlags = TypeFormatFlags.UseAliasDefinedOutsideCurrentScope | TypeFormatFlags.UseInstantiationExpressions;

    /// <summary>
    /// getDocumentationForSymbol tries each documentation source in turn (call-signature documentation,
    /// declaration JSDoc, root-symbol JSDoc, alias target JSDoc) and returns the first non-empty result,
    /// formatted for contentFormat. commentOnly restricts the result to the JSDoc summary, excluding the
    /// @tag section.
    /// </summary>
    internal static string getDocumentationForSymbol(documentationLocationMapper getMappedLocation, Checker c, Symbol symbol, Node node, Node declaration, MarkupKind contentFormat, bool commentOnly)
    {
        string documentation = documentationFromSignature(getMappedLocation, c, symbol, getCallOrNewExpression(node), node, contentFormat, commentOnly);
        if (documentation != "")
        {
            return documentation;
        }

        documentation = documentationFromRootSymbols(getMappedLocation, c, symbol, node, contentFormat, commentOnly);
        if (documentation != "")
        {
            return documentation;
        }

        documentation = getDocumentationFromDeclaration(getMappedLocation, c, symbol, declaration, node, contentFormat, commentOnly);
        if (documentation != "")
        {
            return documentation;
        }

        return documentationFromAlias(getMappedLocation, c, symbol, node, contentFormat, commentOnly);
    }

    internal static string documentationFromSignature(documentationLocationMapper getMappedLocation, Checker c, Symbol symbol, Node node, Node location, MarkupKind contentFormat, bool commentOnly)
    {
        if (node == null)
        {
            return "";
        }
        var declaration = c.GetResolvedSignature(node)?.Declaration();
        if (declaration == null)
        {
            return "";
        }
        if (IsCallSignatureDeclaration(declaration) || IsConstructSignatureDeclaration(declaration))
        {
            return getDocumentationFromDeclaration(getMappedLocation, c, symbol, declaration, location, contentFormat, commentOnly);
        }
        return "";
    }

    internal static string documentationFromAlias(documentationLocationMapper getMappedLocation, Checker c, Symbol symbol, Node node, MarkupKind contentFormat, bool commentOnly)
    {
        if (symbol == null || (symbol.Flags() & SymbolFlags.Alias) == 0)
        {
            return "";
        }

        var aliasedSymbol = c.GetAliasedSymbol(symbol);
        if (aliasedSymbol == null || aliasedSymbol == c.GetUnknownSymbol())
        {
            return "";
        }

        foreach (var candidate in (ReadOnlySpan<Symbol>)[aliasedSymbol, aliasedSymbol.ExportSymbol()])
        {
            if (candidate == null || (candidate.ValueDeclaration() ?? CoreUtil.FirstOrNil<Node>(candidate.Declarations())) is not { } aliasedDeclaration)
            {
                continue;
            }

            string documentation = getDocumentationFromDeclaration(getMappedLocation, c, candidate, aliasedDeclaration, node, contentFormat, commentOnly);
            if (documentation != "")
            {
                return documentation;
            }
        }

        return "";
    }

    internal static string documentationFromRootSymbols(documentationLocationMapper getMappedLocation, Checker c, Symbol symbol, Node node, MarkupKind contentFormat, bool commentOnly)
    {
        if (symbol == null)
        {
            return "";
        }

        var rootSymbols = c.GetRootSymbols(symbol);
        if (rootSymbols is not { Length: > 1 })
        {
            return "";
        }

        var docs = new List<string>();
        foreach (var rootSymbol in rootSymbols)
        {
            if (rootSymbol == null)
            {
                continue;
            }
            var declarations = rootSymbol.Declarations();
            if (declarations is not { Length: > 0 })
            {
                declarations = rootSymbol.ValueDeclaration() is { } valueDeclaration ? [valueDeclaration] : [];
            }
            foreach (var declaration in declarations)
            {
                string documentation = getDocumentationFromDeclaration(getMappedLocation, c, rootSymbol, declaration, node, contentFormat, commentOnly);
                if (documentation != "" && !docs.Contains(documentation))
                {
                    docs.Add(documentation);
                }
            }
        }
        return string.Join('\n', docs);
    }

    internal static string getDocumentationFromDeclaration(documentationLocationMapper getMappedLocation, Checker c, Symbol symbol, Node declaration, Node location, MarkupKind contentFormat, bool commentOnly)
    {
        if (declaration == null)
        {
            return "";
        }
        bool isMarkdown = contentFormat == MarkupKind.Markdown;
        var jsdoc = getJSDocOrTag(c, declaration, new Set<Symbol>());
        if (jsdoc == null || (declaration.Flags & NodeFlags.Reparsed) == 0 && containsTypedefTag(jsdoc))
        {
            return "";
        }
        var b = new StringBuilder();
        writeComments(getMappedLocation, b, c, jsdoc.Comments(), isMarkdown);
        if (jsdoc.Kind != Kind.JSDoc || commentOnly || jsdoc.AsJSDoc().Tags is not { } tags)
        {
            return b.ToString();
        }
        foreach (var tag in tags.Nodes)
        {
            if (tag.Kind is Kind.JSDocTypeTag or Kind.JSDocTypedefTag or Kind.JSDocCallbackTag)
            {
                continue;
            }
            b.Append("\n\n");
            if (isMarkdown)
            {
                b.Append("*@").Append(tag.TagName().Text()).Append('*');
            }
            else
            {
                b.Append('@').Append(tag.TagName().Text());
            }
            switch (tag.Kind)
            {
                case Kind.JSDocParameterTag:
                case Kind.JSDocPropertyTag:
                    writeOptionalEntityName(b, tag.Name());
                    break;
                case Kind.JSDocAugmentsTag:
                    writeOptionalEntityName(b, tag.ClassName().AsTypeReferenceNode().TypeName);
                    break;
                case Kind.JSDocTemplateTag:
                    var typeParameters = tag.TypeParameters();
                    for (int i = 0; i < typeParameters.Length; i++)
                    {
                        if (i != 0)
                        {
                            b.Append(',');
                        }
                        writeOptionalEntityName(b, typeParameters[i].Name());
                    }
                    break;
            }
            var comments = tag.Comments();
            if (tag.Kind == Kind.JSDocUnknownTag && tag.TagName().Text() == "example")
            {
                const string captionStart = "<caption>", captionStop = "</caption>";
                string commentText = ScannerUtil.GetTextOfJSDocComment(tag.CommentList());
                if (commentText.StartsWith(captionStart, StringComparison.Ordinal))
                {
                    int captionEnd = commentText.IndexOf(captionStop, StringComparison.Ordinal);
                    if (captionEnd > 0)
                    {
                        b.Append(" — ").Append(commentText.AsSpan()[captionStart.Length..captionEnd]);
                        commentText = commentText[(captionEnd + captionStop.Length)..];
                        // Trim leading blank lines from commentText
                        while (true)
                        {
                            var s1 = commentText.AsSpan().TrimStart(" \t");
                            var s2 = s1.TrimStart("\r\n");
                            if (s1.Length == s2.Length)
                            {
                                break;
                            }
                            commentText = s2.ToString();
                        }
                    }
                }
                b.Append('\n');
                // UTF16: longer than six units, as in bytes: "```" twice and the line break between them.
                if (commentText.Length > 6 && commentText.StartsWith("```", StringComparison.Ordinal) && commentText.EndsWith("```", StringComparison.Ordinal) && commentText.Contains('\n'))
                {
                    b.Append(commentText).Append('\n');
                }
                else
                {
                    writeCode(b, "tsx", commentText);
                }
            }
            else if (tag.Kind == Kind.JSDocSeeTag && tag.AsJSDocSeeTag().NameExpression is { } nameExpression)
            {
                b.Append(" — ");
                writeNameLink(getMappedLocation, b, c, nameExpression.Name(), "", false /*quote*/, isMarkdown);
                if (comments is { Length: > 0 })
                {
                    b.Append(' ');
                    writeComments(getMappedLocation, b, c, comments, isMarkdown);
                }
            }
            else if (tag.Kind == Kind.JSDocThrowsTag && tag.AsJSDocThrowsTag().TypeExpression is { } typeExpression)
            {
                b.Append(" — ");
                b.Append(ScannerUtil.GetTextOfNode(typeExpression));
                if (comments is { Length: > 0 })
                {
                    b.Append(' ');
                    writeComments(getMappedLocation, b, c, comments, isMarkdown);
                }
            }
            else if (comments is { Length: > 0 })
            {
                b.Append(' ');
                if (comments[0].Kind != Kind.JSDocText || !comments[0].Text().StartsWith('-'))
                {
                    b.Append("— ");
                }
                writeComments(getMappedLocation, b, c, comments, isMarkdown);
            }
        }
        return b.ToString();
    }

    internal static string formatQuickInfo(string quickInfo)
    {
        var b = new StringBuilder(quickInfo.Length + 32);
        writeCode(b, "typescript", quickInfo);
        return b.ToString();
    }

    internal static bool shouldGetType(Node node) => node.Kind switch
    {
        // If we're in a JSDoc node with no associated symbol, no binding has taken place for the node and
        // we can't answer questions about types of declaration nodes (such as property declarations).
        Kind.Identifier => !((node.Flags & NodeFlags.JSDoc) != 0 && IsDeclarationName(node)) && !IsLabelName(node) && !IsTagName(node) && !IsConstTypeReference(node.Parent),
        Kind.ThisKeyword or Kind.ThisType or Kind.SuperKeyword or Kind.NamedTupleMember => true,
        Kind.MetaProperty => IsImportMeta(node),
        _ => false,
    };

    /// <summary>
    /// getQuickInfoAndDeclarationAtLocation builds classified display parts using displayPartsWriter when vsCapability is true.
    /// When vsCapability is false, it still builds the plain text string but skips classification runs.
    /// </summary>
    internal static symbolDisplayInfo getQuickInfoAndDeclarationAtLocation(Checker c, Symbol symbol, Node node, VerbosityContext vc, bool vsCapability, SemanticMeaning meaning)
    {
        var container = getContainerNode(node);
        vc ??= new VerbosityContext();
        var dpw = new displayPartsWriter(vsCapability);

        // Source file for printer context
        var sourceFile = GetSourceFileOfNode(node);

        // nodeBuilderFlags for classified output (same as signatureHelpNodeBuilderFlags)
        const Flags classifiedNodeBuilderFlags = Flags.IgnoreErrors | Flags.UseAliasDefinedOutsideCurrentScope | Flags.WriteTypeParametersInQualifiedName;
        EmitContext displayEmitContext = null;

        // writeTypeClassified writes a type to dpw with proper classification (punctuation, symbols, keywords).
        // Falls back to flat text when vsCapability is false or when TypeToTypeNode fails.
        void writeTypeClassified(Type t, Node enclosing, TypeFormatFlags flags)
        {
            flags |= TypeFormatFlags.MultilineObjectLiterals;
            if (!vsCapability)
            {
                dpw.Write(c.TypeToStringEx(t, enclosing, flags, vc));
                return;
            }
            var emitContext = displayEmitContext ??= PrinterUtil.NewEmitContext();
            var idToSymbol = new Dictionary<Node, Symbol>();
            var nb = CheckerUtil.NewNodeBuilderEx(c, emitContext, idToSymbol);
            var combinedFlags = (Flags)(flags & TypeFormatFlags.NodeBuilderFlagsMask) | classifiedNodeBuilderFlags;
            var typeNode = nb.TypeToTypeNode(t, enclosing, combinedFlags, InternalFlags.None, null);
            if (typeNode == null)
            {
                dpw.Write(c.TypeToStringEx(t, enclosing, flags, vc));
                return;
            }
            writeClassified(typeNode, sourceFile, emitContext, idToSymbol, dpw);
        }

        // writeSignatureClassified writes a signature to dpw with proper classification.
        void writeSignatureClassified(Signature sig, Node enclosing, TypeFormatFlags flags)
        {
            flags |= TypeFormatFlags.MultilineObjectLiterals;
            if (!vsCapability)
            {
                dpw.Write(c.SignatureToStringEx(sig, enclosing, flags, vc));
                return;
            }
            bool isConstructor = (sig.Flags() & SignatureFlags.Construct) != 0 && (flags & TypeFormatFlags.WriteCallStyleSignature) == 0;
            var sigOutput = (flags & TypeFormatFlags.WriteArrowStyleSignature) != 0
                ? isConstructor ? Kind.ConstructorType : Kind.FunctionType
                : isConstructor ? Kind.ConstructSignature : Kind.CallSignature;
            var emitContext = displayEmitContext ??= PrinterUtil.NewEmitContext();
            var idToSymbol = new Dictionary<Node, Symbol>();
            var nb = CheckerUtil.NewNodeBuilderEx(c, emitContext, idToSymbol);
            var combinedFlags = (Flags)(flags & TypeFormatFlags.NodeBuilderFlagsMask) | classifiedNodeBuilderFlags;
            var sigNode = nb.SignatureToSignatureDeclaration(sig, sigOutput, enclosing, combinedFlags, InternalFlags.None, null);
            if (sigNode == null)
            {
                dpw.Write(c.SignatureToStringEx(sig, enclosing, flags, vc));
                return;
            }
            writeClassified(sigNode, sourceFile, emitContext, idToSymbol, dpw);
        }

        // writeSymbolClassified writes a symbol name to dpw with proper classification based on symbol flags.
        // Without vsCapability the classification is not used.
        void writeSymbolClassified(Symbol symbol, Node enclosing) =>
            dpw.WriteSymbol(c.SymbolToStringEx(symbol, enclosing, SymbolFlags.None, symbolFormatFlags), symbol);

        void writeModuleImportAttributes(Symbol symbol)
        {
            var declaration = CoreUtil.Find<Node>(symbol.Declarations(), static declaration =>
                IsModuleDeclaration(declaration) && declaration.AsModuleDeclaration().Attributes != null);
            if (declaration == null)
            {
                return;
            }
            Node attributes = declaration.AsModuleDeclaration().Attributes;
            var emitContext = displayEmitContext ??= PrinterUtil.NewEmitContext();
            emitContext.SetEmitFlags(attributes, EmitFlags.EFSingleLine);
            dpw.WriteKeyword(" with ");
            writeClassified(attributes, GetSourceFileOfNode(declaration), emitContext, null, dpw);
        }

        if (node.Kind == Kind.ThisKeyword && IsInExpressionContext(node) || IsThisInTypeQuery(node))
        {
            dpw.WriteKeyword("this");
            dpw.WritePunctuation(": ");
            writeTypeClassified(c.GetTypeAtLocation(node), container, typeFormatFlags);
            return new symbolDisplayInfo(dpw);
        }
        if (symbol == null)
        {
            if (shouldGetType(node))
            {
                writeTypeClassified(c.GetTypeAtLocation(node), container, typeFormatFlags);
            }
            return new symbolDisplayInfo(dpw);
        }
        HashSet<Symbol> visitedAliases = null;
        int aliasLevel = 0;
        Node firstDeclaration = null;
        void setDeclaration(Node declaration) => firstDeclaration ??= declaration;

        void writeKindInParentheses(string kind)
        {
            dpw.WritePunctuation("(");
            dpw.Write(kind);
            dpw.WritePunctuation(") ");
        }

        void writeNewLine()
        {
            if (dpw.GetTextPos() != 0)
            {
                dpw.Write("\n");
            }
            if (aliasLevel != 0)
            {
                writeKindInParentheses("alias");
            }
        }

        void writeSignatures(ReadOnlySpan<Signature> signatures, string prefix, bool parenthesized, Symbol symbol)
        {
            for (int i = 0; i < signatures.Length; i++)
            {
                writeNewLine();
                if (i == 3 && signatures.Length >= 5)
                {
                    dpw.WriteComment(string.Create(CultureInfo.InvariantCulture, $"// +{signatures.Length - 3} more overloads"));
                    break;
                }
                if (parenthesized)
                {
                    writeKindInParentheses(prefix);
                }
                else
                {
                    dpw.WriteKeyword(prefix);
                }
                writeSymbolClassified(symbol, container);
                if ((symbol.Flags() & SymbolFlags.Optional) != 0)
                {
                    dpw.WritePunctuation("?");
                }
                writeSignatureClassified(signatures[i], container, typeFormatFlags | TypeFormatFlags.WriteCallStyleSignature | TypeFormatFlags.WriteTypeArgumentsOfSignature);
            }
        }

        void writeTypeParams(Type[] @params)
        {
            if (@params is not { Length: > 0 })
            {
                return;
            }
            dpw.WritePunctuation("<");
            for (int i = 0; i < @params.Length; i++)
            {
                var tp = @params[i];
                if (i != 0)
                {
                    dpw.WritePunctuation(", ");
                }
                writeSymbolClassified(tp.Symbol(), null);
                if (c.GetConstraintOfTypeParameter(tp) is { } cons)
                {
                    dpw.WriteKeyword(" extends ");
                    writeTypeClassified(cons, null, typeFormatFlags);
                }
                if (c.GetDefaultFromTypeParameter(tp) is { } def)
                {
                    dpw.WriteOperator(" = ");
                    writeTypeClassified(def, null, typeFormatFlags);
                }
            }
            dpw.WritePunctuation(">");
        }

        bool symbolWasExpanded = false;
        bool canExpandSymbol(Symbol symbol)
        {
            // Only offer symbol-level expansion for types that tryExpandSymbol handles:
            // class, interface, enum, namespace/module. For functions/variables/properties,
            // the node builder's probeTypeExpandability detects expandable type components.
            if ((symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface | SymbolFlags.Namespace)) == 0)
            {
                return false;
            }
            var t = (symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) != 0
                ? c.GetDeclaredTypeOfSymbol(symbol)
                : c.GetTypeOfSymbolAtLocation(symbol, node);
            if (t == null || c.IsLibTypeForHoverVerbosity(t))
            {
                return false;
            }
            if (vc.Level > 0)
            {
                return true;
            }
            // At level 0, signal that expansion is possible but don't expand
            vc.CanIncreaseVerbosity = true;
            return false;
        }

        // tryExpandSymbol checks if a symbol can be expanded at the current verbosity level.
        bool tryExpandSymbol(Symbol symbol, SymbolFlags meaning)
        {
            if (symbolWasExpanded)
            {
                return true;
            }
            if (canExpandSymbol(symbol))
            {
                var expandVC = new VerbosityContext
                {
                    Level = vc.Level - 1,
                    MaxTruncationLength = vc.MaxTruncationLength,
                };
                string expanded = c.ExpandSymbolForHover(symbol, meaning, expandVC);
                if (expanded != "")
                {
                    vc.CanIncreaseVerbosity = vc.CanIncreaseVerbosity || expandVC.CanIncreaseVerbosity;
                    vc.Truncated = vc.Truncated || expandVC.Truncated;
                    dpw.Write(expanded);
                    symbolWasExpanded = true;
                    return true;
                }
            }
            return false;
        }

        void writeSymbol(Symbol symbol)
        {
            // Recursively write all meanings of alias
            if ((symbol.Flags() & SymbolFlags.Alias) != 0 && (visitedAliases ??= []).Add(symbol))
            {
                var aliasedSymbol = c.GetAliasedSymbol(symbol);
                if (aliasedSymbol != c.GetUnknownSymbol())
                {
                    aliasLevel++;
                    writeSymbol(aliasedSymbol);
                    aliasLevel--;
                }
            }
            const SymbolFlags allMeanings = SymbolFlags.Value | SymbolFlags.Signature | SymbolFlags.Type | SymbolFlags.Namespace;
            var flags = symbol.Flags() & meaning switch
            {
                SemanticMeaning.Value => SymbolFlags.Value | SymbolFlags.Signature,
                SemanticMeaning.Type => SymbolFlags.Type,
                SemanticMeaning.Namespace => SymbolFlags.Namespace,
                _ => allMeanings,
            };
            if (flags == 0)
            {
                if (aliasLevel != 0 || dpw.GetTextPos() != 0)
                {
                    return;
                }
                flags = symbol.Flags() & allMeanings;
                if (flags == 0)
                {
                    return;
                }
            }
            if ((flags & SymbolFlags.Property) != 0 && symbol.ValueDeclaration() != null && IsMethodDeclaration(symbol.ValueDeclaration()))
            {
                flags = SymbolFlags.Method;
            }
            if ((flags & (SymbolFlags.Variable | SymbolFlags.Property | SymbolFlags.Accessor)) != 0)
            {
                writeNewLine();
                if ((symbol.CheckFlags() & CheckFlags.IndexSymbol) != 0)
                {
                    writeKindInParentheses("index");
                    if (symbol.Parent() != null)
                    {
                        writeSymbolClassified(symbol.Parent(), null);
                    }
                    dpw.WritePunctuation("[");
                    var infos = c.GetIndexInfosOfIndexSymbol(symbol);
                    for (int i = 0; i < infos.Length; i++)
                    {
                        if (i != 0)
                        {
                            dpw.WritePunctuation(" | ");
                        }
                        writeTypeClassified(infos[i].KeyType(), container, typeFormatFlags);
                    }
                    dpw.WritePunctuation("]: ");
                }
                else
                {
                    if ((flags & SymbolFlags.Property) != 0)
                    {
                        writeKindInParentheses("property");
                    }
                    else if ((flags & SymbolFlags.Accessor) != 0)
                    {
                        writeKindInParentheses("accessor");
                    }
                    else if (symbol.ValueDeclaration() is { } decl)
                    {
                        decl = GetRootDeclaration(decl);
                        if (IsParameterDeclaration(decl))
                        {
                            writeKindInParentheses("parameter");
                        }
                        else if (IsVarLet(decl))
                        {
                            dpw.WriteKeyword("let ");
                        }
                        else if (IsVarConst(decl))
                        {
                            dpw.WriteKeyword("const ");
                        }
                        else if (IsVarUsing(decl))
                        {
                            dpw.WriteKeyword("using ");
                        }
                        else if (IsVarAwaitUsing(decl))
                        {
                            dpw.WriteKeyword("await ");
                            dpw.WriteKeyword("using ");
                        }
                        else
                        {
                            dpw.WriteKeyword("var ");
                        }
                    }
                    if (symbol.Name() == InternalSymbolNameExportEquals && symbol.Parent() != null && (symbol.Parent().Flags() & SymbolFlags.Module) != 0)
                    {
                        dpw.Write("exports");
                    }
                    else
                    {
                        writeSymbolClassified(symbol, container);
                    }
                    if ((symbol.Flags() & SymbolFlags.Optional) != 0)
                    {
                        dpw.WritePunctuation("?");
                    }
                    dpw.WritePunctuation(": ");
                }
                if (getCallOrNewExpression(node) is { } callNode)
                {
                    var signatureFlags = typeFormatFlags | TypeFormatFlags.WriteTypeArgumentsOfSignature | TypeFormatFlags.WriteArrowStyleSignature;
                    if (IsCallExpression(callNode))
                    {
                        signatureFlags |= TypeFormatFlags.WriteCallStyleSignature;
                    }
                    writeSignatureClassified(c.GetResolvedSignature(callNode), container, signatureFlags);
                }
                else
                {
                    var t = c.GetTypeOfSymbolAtLocation(symbol, node);
                    // If the type is a constrained type parameter, support expansion:
                    // Level 0: show just "T", signal canIncreaseVerbosity
                    // Level 1+: show "T extends Constraint" with the constraint expanded at level-1
                    if (t.Symbol() != null && (t.Symbol().Flags() & SymbolFlags.TypeParameter) != 0 && c.GetConstraintOfTypeParameter(t) != null)
                    {
                        if (vc.Level > 0)
                        {
                            var expandVC = new VerbosityContext
                            {
                                Level = vc.Level - 1,
                                MaxTruncationLength = vc.MaxTruncationLength,
                            };
                            dpw.Write(typeParameterToString(c, t, container, expandVC));
                            vc.CanIncreaseVerbosity = vc.CanIncreaseVerbosity || expandVC.CanIncreaseVerbosity;
                            vc.Truncated = vc.Truncated || expandVC.Truncated;
                        }
                        else
                        {
                            writeTypeClassified(t, container, typeFormatFlags);
                            vc.CanIncreaseVerbosity = true;
                        }
                    }
                    else
                    {
                        writeTypeClassified(t, container, typeFormatFlags);
                    }
                }
                setDeclaration(symbol.ValueDeclaration() ?? CoreUtil.FirstOrNil<Node>(symbol.Declarations()));
            }
            if ((flags & SymbolFlags.EnumMember) != 0)
            {
                writeNewLine();
                writeKindInParentheses("enum member");
                var t = c.GetTypeOfSymbol(symbol);
                writeTypeClassified(t, container, typeFormatFlags);
                if ((t.Flags() & TypeFlags.Literal) != 0)
                {
                    dpw.WriteOperator(" = ");
                    dpw.WriteLiteral(t.AsLiteralType().String());
                }
                setDeclaration(symbol.ValueDeclaration());
            }
            if ((flags & (SymbolFlags.Function | SymbolFlags.Method)) != 0)
            {
                bool isMethod = (flags & SymbolFlags.Method) != 0;
                string prefix = isMethod ? "method" : "function ";
                if (IsIdentifier(node) && (IsFunctionLikeDeclaration(node.Parent) || IsMethodSignatureDeclaration(node.Parent)) && node.Parent.Name() == node && CoreUtil.Contains(symbol.Declarations(), node.Parent))
                {
                    setDeclaration(node.Parent);
                    writeSignatures([c.GetSignatureFromDeclaration(node.Parent)], prefix, isMethod, symbol);
                }
                else
                {
                    var signatures = getSignaturesAtLocation(c, symbol, SignatureKind.Call, node);
                    if (signatures is [var signature] && signature.Declaration() is { } d && (d.Flags & NodeFlags.JSDoc) == 0)
                    {
                        setDeclaration(d);
                    }
                    writeSignatures(signatures, prefix, isMethod, symbol);
                }
                setDeclaration(symbol.ValueDeclaration());
            }
            if ((flags & (SymbolFlags.Class | SymbolFlags.Interface)) != 0)
            {
                if (node.Kind == Kind.ThisKeyword || IsThisInTypeQuery(node))
                {
                    writeNewLine();
                    dpw.WriteKeyword("this");
                }
                else if (node.Kind == Kind.ConstructorKeyword && (IsConstructorDeclaration(node.Parent) || IsConstructSignatureDeclaration(node.Parent)))
                {
                    setDeclaration(node.Parent);
                    writeSignatures([c.GetSignatureFromDeclaration(node.Parent)], "constructor ", false, symbol);
                }
                else
                {
                    Signature[] signatures = null;
                    if ((flags & SymbolFlags.Class) != 0 && getCallOrNewExpression(node) != null)
                    {
                        signatures = getSignaturesAtLocation(c, symbol, SignatureKind.Construct, node);
                    }
                    if (signatures is [var signature])
                    {
                        if (signature.Declaration() is { } d && (d.Flags & NodeFlags.JSDoc) == 0)
                        {
                            setDeclaration(d);
                        }
                        writeSignatures(signatures, "constructor ", false, symbol);
                    }
                    else
                    {
                        writeNewLine();
                        if ((flags & SymbolFlags.Class) != 0)
                        {
                            var classExpression = GetDeclarationOfKind(symbol, Kind.ClassExpression);
                            if (classExpression != null)
                            {
                                // Local class expression: show "(local class)" prefix
                                writeKindInParentheses("local class");
                            }
                            if (!tryExpandSymbol(symbol, flags))
                            {
                                if (classExpression == null)
                                {
                                    if (CoreUtil.Some<Node>(symbol.Declarations(), static d => IsClassDeclaration(d) && HasAbstractModifier(d)))
                                    {
                                        dpw.WriteKeyword("abstract ");
                                    }
                                    dpw.WriteKeyword("class ");
                                }
                                writeSymbolClassified(symbol, container);
                                writeTypeParams(c.GetDeclaredTypeOfSymbol(symbol).AsInterfaceType().LocalTypeParameters());
                            }
                        }
                        else if (!tryExpandSymbol(symbol, flags))
                        {
                            dpw.WriteKeyword("interface ");
                            writeSymbolClassified(symbol, container);
                            writeTypeParams(c.GetDeclaredTypeOfSymbol(symbol).AsInterfaceType().LocalTypeParameters());
                        }
                    }
                }
                setDeclaration((flags & SymbolFlags.Class) != 0
                    ? symbol.ValueDeclaration()
                    : CoreUtil.Find<Node>(symbol.Declarations(), IsInterfaceDeclaration));
            }
            if ((flags & SymbolFlags.Enum) != 0)
            {
                writeNewLine();
                if (!tryExpandSymbol(symbol, flags))
                {
                    if (CoreUtil.Some<Node>(symbol.Declarations(), static d => IsEnumDeclaration(d) && IsEnumConst(d)))
                    {
                        dpw.WriteKeyword("const ");
                    }
                    dpw.WriteKeyword("enum ");
                    writeSymbolClassified(symbol, container);
                }
                setDeclaration(CoreUtil.Find<Node>(symbol.Declarations(), IsEnumDeclaration));
            }
            if ((flags & SymbolFlags.Module) != 0)
            {
                writeNewLine();
                if (!tryExpandSymbol(symbol, flags))
                {
                    bool isModule = symbol.ValueDeclaration() is { } valueDeclaration && (IsSourceFile(valueDeclaration) || IsAmbientModule(valueDeclaration));
                    dpw.WriteKeyword(isModule ? "module " : "namespace ");
                    writeSymbolClassified(symbol, container);
                    writeModuleImportAttributes(symbol);
                }
                setDeclaration(CoreUtil.Find<Node>(symbol.Declarations(), IsModuleDeclaration));
            }
            if ((flags & SymbolFlags.TypeParameter) != 0)
            {
                writeNewLine();
                writeKindInParentheses("type parameter");
                if (IsIdentifier(node) && IsTypeReferenceNode(node.Parent) && CheckerUtil.IsDistributedTypeParameter(c.GetTypeAtLocation(node.Parent)))
                {
                    writeKindInParentheses("distributed");
                }
                var tp = c.GetDeclaredTypeOfSymbol(symbol);
                writeSymbolClassified(symbol, container);
                if (c.GetConstraintOfTypeParameter(tp) is { } cons)
                {
                    dpw.WriteKeyword(" extends ");
                    writeTypeClassified(cons, container, typeFormatFlags);
                }
                // Show context: "in ClassName<T>" or "in funcName<T>(...)"
                if (symbol.Parent() != null)
                {
                    // Class/Interface type parameter
                    dpw.WriteKeyword(" in ");
                    writeSymbolClassified(symbol.Parent(), container);
                    if (c.GetDeclaredTypeOfSymbol(symbol.Parent()).AsInterfaceType() is { } parentType)
                    {
                        writeTypeParams(parentType.LocalTypeParameters());
                    }
                }
                else if (GetDeclarationOfKind(symbol, Kind.TypeParameter)?.Parent is { } declaration)
                {
                    // Method/function type parameter
                    if (IsFunctionLike(declaration))
                    {
                        dpw.WriteKeyword(" in ");
                        if (declaration.Kind == Kind.ConstructSignature)
                        {
                            dpw.WriteKeyword("new ");
                        }
                        else if (declaration.Kind != Kind.CallSignature && declaration.Name() != null)
                        {
                            writeSymbolClassified(declaration.Symbol(), container);
                        }
                        if (c.GetSignatureFromDeclaration(declaration) is { } sig)
                        {
                            writeSignatureClassified(sig, container, typeFormatFlags | TypeFormatFlags.WriteTypeArgumentsOfSignature);
                        }
                    }
                    else if (IsTypeAliasDeclaration(declaration))
                    {
                        dpw.WriteKeyword(" in ");
                        dpw.WriteKeyword("type ");
                        writeSymbolClassified(declaration.Symbol(), container);
                        if (declaration.Symbol() is { } declSymbol)
                        {
                            writeTypeParams(c.GetTypeAliasTypeParameters(declSymbol));
                        }
                    }
                }
                setDeclaration(CoreUtil.Find<Node>(symbol.Declarations(), IsTypeParameterDeclaration));
            }
            if ((flags & SymbolFlags.TypeAlias) != 0)
            {
                writeNewLine();
                dpw.WriteKeyword("type ");
                writeSymbolClassified(symbol, container);
                writeTypeParams(c.GetTypeAliasTypeParameters(symbol));
                dpw.WriteOperator(" = ");
                var typeAliasType = node.Parent != null && IsConstTypeReference(node.Parent)
                    ? c.GetTypeAtLocation(node.Parent)
                    : c.GetDeclaredTypeOfSymbol(symbol);
                writeTypeClassified(typeAliasType, container, typeFormatFlags | TypeFormatFlags.InTypeAlias);
                setDeclaration(CoreUtil.Find<Node>(symbol.Declarations(), IsTypeOrJSTypeAliasDeclaration));
            }
            if ((flags & SymbolFlags.Signature) != 0)
            {
                writeNewLine();
                writeTypeClassified(c.GetTypeOfSymbol(symbol), container, typeFormatFlags);
            }
        }
        writeSymbol(symbol);

        return new symbolDisplayInfo(dpw, firstDeclaration);
    }

    /// <summary>
    /// Prints the node and adds the result to dpw. The printer has a writer of its own: it asks for the text position
    /// and for trailing white space.
    /// </summary>
    internal static void writeClassified(Node node, SourceFile sourceFile, EmitContext emitContext, Dictionary<Node, Symbol> idToSymbol, displayPartsWriter dpw)
    {
        var p = PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF }, new PrintHandlers(), emitContext);
        p.IdToSymbol = idToSymbol;
        var tempDpw = new displayPartsWriter(dpw.VSCapability);
        p.Write(node, sourceFile, tempDpw, null);
        dpw.WriteFrom(tempDpw);
    }

    /// <summary>typeParameterToString renders a type parameter declaration (e.g., "T extends FooType").</summary>
    internal static string typeParameterToString(Checker c, Type t, Node enclosingDeclaration, VerbosityContext vc) =>
        c.TypeParameterToStringEx(t, enclosingDeclaration, vc);

    internal static Node getNodeForQuickInfo(Node node)
    {
        if (node.Parent == null)
        {
            return node;
        }
        if (IsNewExpression(node.Parent) && node.Pos() == node.Parent.Pos())
        {
            return node.Parent.Expression();
        }
        if (IsNamedTupleMember(node.Parent) && node.Pos() == node.Parent.Pos())
        {
            return node.Parent;
        }
        if (IsImportMeta(node.Parent) && node.Parent.Name() == node)
        {
            return node.Parent;
        }
        if (IsJsxNamespacedName(node.Parent))
        {
            return node.Parent;
        }
        return node;
    }

    internal static Symbol getSymbolAtLocationForQuickInfo(Checker c, Node node)
    {
        if (getContainingObjectLiteralElement(node) is { } objectElement
            && c.GetContextualType(objectElement.Parent, ContextFlags.None) is { } contextualType
            && c.GetPropertySymbolsFromContextualType(objectElement, contextualType, false /*unionSymbolOk*/) is [var property])
        {
            return property;
        }
        return c.GetSymbolAtLocation(node);
    }

    internal static Signature[] getSignaturesAtLocation(Checker c, Symbol symbol, SignatureKind kind, Node node)
    {
        var signatures = c.GetSignaturesOfType(c.RemoveMissingOrUndefinedType(c.GetTypeOfSymbol(symbol)), kind);
        if (signatures is { Length: > 1 } || signatures is [var signature] && signature.TypeParameters() is { Length: > 0 })
        {
            if (getCallOrNewExpression(node) is { } callNode)
            {
                // We have a call or new expression, return the resolved signature
                return [c.GetResolvedSignature(callNode)];
            }
        }
        return signatures;
    }

    internal static Node getCallOrNewExpression(Node node)
    {
        if (IsSourceFile(node))
        {
            return null;
        }
        if (IsPropertyAccessExpression(node.Parent) && node.Parent.Name() == node)
        {
            node = node.Parent;
        }
        if ((IsCallExpression(node.Parent) || IsNewExpression(node.Parent)) && node.Parent.Expression() == node)
        {
            return node.Parent;
        }
        return null;
    }

    internal static bool containsTypedefTag(Node jsdoc) =>
        jsdoc.Kind == Kind.JSDoc && jsdoc.AsJSDoc().Tags is { } tags
        && CoreUtil.Some<Node>(tags.Nodes, static tag => tag.Kind is Kind.JSDocTypedefTag or Kind.JSDocCallbackTag);

    internal static void writeCode(StringBuilder b, string lang, string code)
    {
        if (code == "")
        {
            return;
        }
        // One more backtick than the longest run of them in the code.
        int ticks = 3;
        int run = 0;
        foreach (char ch in code)
        {
            run = ch == '`' ? run + 1 : 0;
            ticks = Math.Max(ticks, run + 1);
        }
        b.Append('`', ticks).Append(lang).Append('\n').Append(code).Append('\n').Append('`', ticks).Append('\n');
    }

    internal static void writeComments(documentationLocationMapper getMappedLocation, StringBuilder b, Checker c, Node[] comments, bool isMarkdown)
    {
        foreach (var comment in comments ?? [])
        {
            switch (comment.Kind)
            {
                case Kind.JSDocText:
                    b.Append(comment.Text());
                    break;
                case Kind.JSDocLink:
                case Kind.JSDocLinkPlain:
                    writeJSDocLink(getMappedLocation, b, c, comment, false /*quote*/, isMarkdown);
                    break;
                case Kind.JSDocLinkCode:
                    writeJSDocLink(getMappedLocation, b, c, comment, true /*quote*/, isMarkdown);
                    break;
            }
        }
    }

    internal static void writeJSDocLink(documentationLocationMapper getMappedLocation, StringBuilder b, Checker c, Node link, bool quote, bool isMarkdown)
    {
        var name = link.Name();
        string text = link.Text().Trim(' ');
        if (name == null)
        {
            writeQuotedString(b, text, quote && isMarkdown);
            return;
        }
        if (IsIdentifier(name) && name.Text() is "http" or "https" && text.StartsWith("://", StringComparison.Ordinal))
        {
            string linkText = name.Text() + text;
            string linkUri = linkText;
            int commentPos = linkText.AsSpan().IndexOfAny(' ', '|');
            if (commentPos >= 0)
            {
                linkUri = linkText[..commentPos];
                linkText = trimCommentPrefix(linkText.AsSpan(commentPos)).ToString();
                if (linkText == "")
                {
                    linkText = linkUri;
                }
            }
            if (isMarkdown)
            {
                writeMarkdownLink(b, linkText, linkUri, quote);
            }
            else
            {
                b.Append(linkText);
                if (linkText != linkUri)
                {
                    b.Append(" (").Append(linkUri).Append(')');
                }
            }
            return;
        }
        writeNameLink(getMappedLocation, b, c, name, text, quote, isMarkdown);
    }

    internal static void writeNameLink(documentationLocationMapper getMappedLocation, StringBuilder b, Checker c, Node name, string text, bool quote, bool isMarkdown)
    {
        if (getDeclarationsFromLocation(c, name) is [var declaration, ..])
        {
            var file = GetSourceFileOfNode(declaration);
            var node = GetNameOfDeclaration(declaration) ?? declaration;
            var (loc, fidelity) = getMappedLocation(file, createRangeFromNode(node, file));
            int prefixLen = text.StartsWith("()", StringComparison.Ordinal) ? 2 : 0;
            string linkText = trimCommentPrefix(text.AsSpan(prefixLen)).ToString();
            if (linkText == "")
            {
                linkText = getEntityNameString(name) + text[..prefixLen];
            }
            if (isMarkdown && fidelity.IsSingleSegment())
            {
                var (start, end) = (loc.Range.Start, loc.Range.End);
                string linkUri = string.Create(CultureInfo.InvariantCulture, $"{loc.Uri}#{start.Line + 1},{start.Character + 1}-{end.Line + 1},{end.Character + 1}");
                writeMarkdownLink(b, linkText, linkUri, quote);
            }
            else
            {
                b.Append(linkText);
            }
            return;
        }
        writeQuotedString(b, getEntityNameString(name) + (text != "" ? " " : "") + text, quote && isMarkdown);
    }

    internal static ReadOnlySpan<char> trimCommentPrefix(ReadOnlySpan<char> text)
    {
        text = text.TrimStart(' ');
        return (text.StartsWith('|') ? text[1..] : text).TrimStart(' ');
    }

    internal static void writeMarkdownLink(StringBuilder b, string text, string uri, bool quote)
    {
        b.Append('[');
        writeQuotedString(b, text, quote);
        b.Append("](").Append(uri).Append(')');
    }

    internal static void writeOptionalEntityName(StringBuilder b, Node name)
    {
        if (name != null)
        {
            b.Append(' ');
            writeQuotedString(b, getEntityNameString(name), true /*quote*/);
        }
    }

    internal static void writeQuotedString(StringBuilder b, string str, bool quote)
    {
        if (quote && !str.Contains('`'))
        {
            b.Append('`').Append(str).Append('`');
        }
        else
        {
            b.Append(str);
        }
    }

    internal static string getEntityNameString(Node name)
    {
        var b = new StringBuilder();
        writeEntityNameParts(b, name);
        return b.ToString();
    }

    internal static void writeEntityNameParts(StringBuilder b, Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                b.Append(node.Text());
                break;
            case Kind.QualifiedName:
                writeEntityNameParts(b, node.AsQualifiedName().Left);
                b.Append('.');
                writeEntityNameParts(b, node.AsQualifiedName().Right);
                break;
            case Kind.PropertyAccessExpression:
                writeEntityNameParts(b, node.Expression());
                b.Append('.');
                writeEntityNameParts(b, node.Name());
                break;
            case Kind.ParenthesizedExpression:
            case Kind.ExpressionWithTypeArguments:
                writeEntityNameParts(b, node.Expression());
                break;
            case Kind.JSDocNameReference:
                writeEntityNameParts(b, node.Name());
                break;
        }
    }
}
