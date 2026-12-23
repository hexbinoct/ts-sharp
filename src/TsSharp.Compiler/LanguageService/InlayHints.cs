// Ported from TypeScript v7.1.2: tsc/internal/ls/inlay_hints.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Evaluation;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Flags = TsSharp.NodeBuilding.Flags;
using Kind = TsSharp.Ast.Kind;
using Signature = TsSharp.Checking.Signature;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    public (InlayHintResponse, Exception) ProvideInlayHint(Context ctx, InlayHintParams @params)
    {
        var userPreferences = UserPreferences();
        var inlayHintPreferences = userPreferences.InlayHintsPreferences;
        if (!isAnyInlayHintEnabled(inlayHintPreferences))
        {
            return default;
        }

        var (program, file) = getProgramAndFile(@params.TextDocument.Uri);
        var quotePreference = LsUtilities.GetQuotePreference(file, userPreferences);

        var result = new List<InlayHint>();
        foreach (var mapped in converters.FromLSPRangeIntersectingForSourceFile(file, @params.Range, Feature.InlayHints))
        {
            var projection = mapped.Script;
            var (checker, done) = program.GetTypeCheckerForFile(ctx, projection);
            try
            {
                new inlayHintState(ctx, mapped.Span, inlayHintPreferences, quotePreference, projection, checker, converters, result).Visit(projection);
            }
            finally
            {
                done();
            }
        }
        return (result.ToArray(), null);
    }
}

/// <param name="result">Gets the hints.</param>
internal struct inlayHintState(
    Context ctx, TextRange span, InlayHintsPreferences preferences, QuotePreference quotePreference, SourceFile file, Checker checker, Converters converters, List<InlayHint> result) : INodeVisitor
{
    public bool Visit(Node node)
    {
        if (node == null || node.End() - node.Pos() == 0 || (node.Flags & NodeFlags.Reparsed) != 0)
        {
            return false;
        }

        switch (node.Kind)
        {
            case Kind.ModuleDeclaration:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.FunctionDeclaration:
            case Kind.ClassExpression:
            case Kind.FunctionExpression:
            case Kind.MethodDeclaration:
            case Kind.ArrowFunction:
                if (ctx.Err() != null)
                {
                    return true;
                }
                break;
        }

        if (!span.Intersects(node.Loc) || IsTypeNode(node))
        {
            return false;
        }

        if (preferences.IncludeInlayVariableTypeHints.IsTrue() && IsVariableDeclaration(node))
        {
            visitVariableLikeDeclaration(node);
        }
        else if (preferences.IncludeInlayPropertyDeclarationTypeHints.IsTrue() && IsPropertyDeclaration(node))
        {
            visitVariableLikeDeclaration(node);
        }
        else if (preferences.IncludeInlayEnumMemberValueHints.IsTrue() && IsEnumMember(node))
        {
            visitEnumMember(node);
        }
        else if (shouldShowParameterNameHints(preferences) && (IsCallExpression(node) || IsNewExpression(node)))
        {
            visitCallOrNewExpression(node);
        }
        else
        {
            if (preferences.IncludeInlayFunctionParameterTypeHints.IsTrue() && IsFunctionLikeDeclaration(node) && HasContextSensitiveParameters(node))
            {
                visitFunctionLikeForParameterType(node);
            }
            if (preferences.IncludeInlayFunctionLikeReturnTypeHints.IsTrue() && isSignatureSupportingReturnAnnotation(node))
            {
                visitFunctionDeclarationLikeForReturnType(node);
            }
        }
        return node.ForEachChild(ref this);
    }

    /// <param name="decl">FunctionDeclaration | MethodDeclaration | GetAccessor | FunctionExpression | ArrowFunction</param>
    private readonly void visitFunctionDeclarationLikeForReturnType(Node decl)
    {
        if (IsArrowFunction(decl) && AstNavUtil.FindChildOfKind(decl, Kind.OpenParenToken, file) == null)
        {
            return;
        }

        if (decl.Type() != null || decl.Body() == null || checker.GetSignatureFromDeclaration(decl) is not { } signature)
        {
            return;
        }

        var typePredicate = checker.GetTypePredicateOfSignature(signature);
        if (typePredicate != null && typePredicate.Type() != null)
        {
            addTypeHints(typePredicateToInlayHintParts(typePredicate), getTypeAnnotationPosition(decl));
            return;
        }

        var returnType = checker.GetReturnTypeOfSignature(signature);
        if (isModuleReferenceType(returnType))
        {
            return;
        }

        addTypeHints(typeToInlayHintParts(returnType), getTypeAnnotationPosition(decl));
    }

    private readonly void visitCallOrNewExpression(Node expr)
    {
        if (expr.Arguments() is not { Length: > 0 } args || checker.GetResolvedSignature(expr) is not { } signature)
        {
            return;
        }

        // A spread makes the effective argument count unknown, but explicit arguments after the last
        // spread still have a known offset from the end.
        int argumentCount = args.Length;
        int lastSpreadIndex = Array.FindLastIndex(args, static arg => IsSpreadElement(SkipParentheses(arg)));
        if (lastSpreadIndex >= 0)
        {
            argumentCount = -1;
        }
        int signatureParamPos = 0;
        bool hasUncertainTupleSpread = false;
        for (int i = 0; i < args.Length; i++)
        {
            var arg = SkipParentheses(args[i]);
            int spreadArgs = 0;
            bool skipSpreadHint = false;
            if (IsSpreadElement(arg))
            {
                var spreadType = checker.GetTypeAtLocation(arg.Expression());
                if (spreadType.IsTupleType())
                {
                    var tupleType = spreadType.Target().AsTupleType();
                    spreadArgs = getRequiredTupleElementCount(tupleType);
                    // Optional or variable tuple elements make subsequent positional hints ambiguous.
                    hasUncertainTupleSpread = hasUncertainTupleSpread || spreadArgs < tupleType.ElementInfos().Length;
                    skipSpreadHint = tupleType.FixedLength() == 0;
                }
            }
            if (shouldShowLiteralParameterNameHintsOnly(preferences) && !isHintableLiteral(arg))
            {
                signatureParamPos++;
                continue;
            }
            if (skipSpreadHint)
            {
                continue;
            }

            int offsetFromEnd = lastSpreadIndex >= 0 && i > lastSpreadIndex ? args.Length - i : -1;
            var identifierInfo = getParameterIdentifierInfoAtPosition(signature, signatureParamPos, argumentCount, offsetFromEnd, hasUncertainTupleSpread && !IsSpreadElement(arg));
            signatureParamPos += spreadArgs > 0 ? spreadArgs : 1;
            if (identifierInfo is not { } info)
            {
                continue;
            }

            bool parameterNameNotSameAsArgument = preferences.IncludeInlayParameterNameHintsWhenArgumentMatchesName.IsTrue()
                || !identifierOrAccessExpressionPostfixMatchesParameterName(arg, info.name);
            if (!parameterNameNotSameAsArgument && !info.isRestParameter)
            {
                continue;
            }

            if (leadingCommentsContainsParameterName(arg, info.name))
            {
                continue;
            }

            addParameterHints(info.name, info.parameter, AstNavUtil.GetStartOfNode(args[i], file, false /*includeJSDoc*/), info.isRestParameter);
        }
    }

    private readonly void visitEnumMember(Node member)
    {
        if (member.Initializer() == null && checker.GetConstantValue(member) is { } enumValue)
        {
            addEnumMemberValueHints(EvaluatorUtil.AnyToString(enumValue), member.End());
        }
    }

    private readonly void visitVariableLikeDeclaration(Node decl)
    {
        if (decl.Initializer() == null && !(IsPropertyDeclaration(decl) && (checker.GetTypeAtLocation(decl).Flags() & TypeFlags.Any) == 0)
            || IsBindingPattern(decl.Name()) || IsVariableDeclaration(decl) && !isHintableDeclaration(decl))
        {
            return;
        }

        if (decl.Type() != null)
        {
            return;
        }

        var declarationType = checker.GetTypeAtLocation(decl);
        if (isModuleReferenceType(declarationType))
        {
            return;
        }

        var hintParts = typeToInlayHintParts(declarationType);
        if (!preferences.IncludeInlayVariableTypeHintsWhenTypeMatchesName.IsTrue() && !IsComputedPropertyName(decl.Name()))
        {
            var hintText = new StringBuilder();
            foreach (var part in hintParts)
            {
                hintText.Append(part.Value);
            }
            if (StringUtil.EquateStringCaseInsensitive(decl.Name().Text(), hintText.ToString()))
            {
                return;
            }
        }
        addTypeHints(hintParts, decl.Name().End());
    }

    private readonly void visitFunctionLikeForParameterType(Node node)
    {
        if (checker.GetSignatureFromDeclaration(node) is not { } signature)
        {
            return;
        }

        int pos = 0;
        foreach (var param in node.Parameters() ?? [])
        {
            if (isHintableDeclaration(param))
            {
                addParameterTypeHint(param, IsThisParameter(param) ? signature.ThisParameter() : signature.Parameters()[pos]);
            }
            if (!IsThisParameter(param))
            {
                pos++;
            }
        }
    }

    private readonly void addParameterTypeHint(Node node, Symbol symbol)
    {
        if (node.Type() == null && symbol != null && getParameterDeclarationTypeHints(symbol) is { } typeHints)
        {
            addTypeHints(typeHints, (node.QuestionToken() ?? node.Name()).End());
        }
    }

    private readonly List<InlayHintLabelPart> getParameterDeclarationTypeHints(Symbol symbol)
    {
        var valueDeclaration = symbol.ValueDeclaration();
        if (valueDeclaration == null || !IsParameterDeclaration(valueDeclaration))
        {
            return null;
        }

        var signatureParamType = checker.GetTypeOfSymbolAtLocation(symbol, valueDeclaration);
        return isModuleReferenceType(signatureParamType) ? null : typeToInlayHintParts(signatureParamType);
    }

    private const Flags typeNodeFlags = Flags.IgnoreErrors | Flags.AllowUniqueESSymbolType | Flags.UseAliasDefinedOutsideCurrentScope;

    private readonly List<InlayHintLabelPart> typeToInlayHintParts(Type t)
    {
        var idToSymbol = new Dictionary<Node, Symbol>();
        // !!! Avoid type node reuse so we collect identifier symbols.
        var typeNode = checker.TypeToTypeNode(t, null /*enclosingDeclaration*/, typeNodeFlags, idToSymbol);
        Debug.Assert(typeNode != null, "should always get typenode");
        return getInlayHintLabelParts(typeNode, idToSymbol);
    }

    private readonly List<InlayHintLabelPart> typePredicateToInlayHintParts(TypePredicate typePredicate)
    {
        var idToSymbol = new Dictionary<Node, Symbol>();
        // !!! Avoid type node reuse so we collect identifier symbols.
        var typeNode = checker.TypePredicateToTypePredicateNode(typePredicate, null /*enclosingDeclaration*/, typeNodeFlags, idToSymbol);
        Debug.Assert(typeNode != null, "should always get typePredicateNode");
        return getInlayHintLabelParts(typeNode, idToSymbol);
    }

    private readonly void addTypeHints(List<InlayHintLabelPart> hint, int position)
    {
        var (lspPosition, fidelity) = converters.ToLSPPositionForFeature(file, position, Feature.InlayHints);
        if (!fidelity.IsNone())
        {
            result.Add(new InlayHint
            {
                Label = (InlayHintLabelPart[])[new InlayHintLabelPart { Value = ": " }, .. hint],
                Position = lspPosition,
                Kind = InlayHintKind.Type,
                PaddingLeft = true,
            });
        }
    }

    private readonly void addEnumMemberValueHints(string text, int position)
    {
        var (lspPosition, fidelity) = converters.ToLSPPositionForFeature(file, position, Feature.InlayHints);
        if (!fidelity.IsNone())
        {
            result.Add(new InlayHint { Label = "= " + text, Position = lspPosition, PaddingLeft = true });
        }
    }

    private readonly void addParameterHints(string text, Node parameter, int position, bool isFirstVariadicArgument)
    {
        var (lspPosition, fidelity) = converters.ToLSPPositionForFeature(file, position, Feature.InlayHints);
        if (!fidelity.IsNone())
        {
            result.Add(new InlayHint
            {
                Label = (InlayHintLabelPart[])[getNodeDisplayPart(isFirstVariadicArgument ? "..." + text : text, parameter), new InlayHintLabelPart { Value = ":" }],
                Position = lspPosition,
                Kind = InlayHintKind.Parameter,
                PaddingRight = true,
            });
        }
    }

    private readonly List<InlayHintLabelPart> getInlayHintLabelParts(Node node, Dictionary<Node, Symbol> idToSymbol)
    {
        var writer = new inlayHintLabelWriter(this, idToSymbol);
        writer.visitForDisplayParts(node);
        return writer.parts;
    }

    internal readonly InlayHintLabelPart getNodeDisplayPart(string text, Node node)
    {
        var file = GetSourceFileOfNode(node);
        int pos = AstNavUtil.GetStartOfNode(node, file, false /*includeJSDoc*/);
        // The location is an optional go-to target for the name. Only attach it when the name maps back to a
        // single concrete span in the original text; an approximate or synthesized mapping would point the
        // user somewhere wrong, so it is better to omit the target than to fabricate one.
        var (location, fidelity) = converters.ToLSPLocationForFeature(file, new TextRange(pos, node.End()), Feature.InlayHints);
        return new InlayHintLabelPart { Value = text, Location = fidelity.IsSingleSegment() ? location : null };
    }

    internal readonly string getLiteralText(Node node)
    {
        switch (node.Kind)
        {
            case Kind.StringLiteral:
                return quotePreference == QuotePreference.Single
                    ? "'" + PrinterUtil.EscapeString(node.Text(), QuoteChar.SingleQuote) + "'"
                    : "\"" + PrinterUtil.EscapeString(node.Text(), QuoteChar.DoubleQuote) + "\"";
            case Kind.TemplateHead:
            case Kind.TemplateMiddle:
            case Kind.TemplateTail:
                string rawText = node.RawText();
                if (string.IsNullOrEmpty(rawText))
                {
                    rawText = PrinterUtil.EscapeString(node.Text(), QuoteChar.Backtick);
                }
                return node.Kind switch
                {
                    Kind.TemplateHead => "`" + rawText + "${",
                    Kind.TemplateMiddle => "}" + rawText + "${",
                    _ => "}" + rawText + "`",
                };
        }
        return node.Text();
    }

    private readonly record struct parameterInfo(Node parameter, string name, bool isRestParameter);

    private readonly parameterInfo? getParameterIdentifierInfoAtPosition(Signature signature, int pos, int argumentCount, int offsetFromEnd, bool uncertainTupleSpread)
    {
        var parameters = signature.Parameters() ?? [];
        int paramCount = parameters.Length - (signature.HasRestParameter() ? 1 : 0);
        if (pos < paramCount)
        {
            // In g(a, b?, ...rest), g(...x, "end") can't assign "end" to b when x is [number, number?].
            if (uncertainTupleSpread || getParameterDeclarationIdentifier(parameters[pos]) is not { } paramId)
            {
                return null;
            }
            return new parameterInfo(paramId, paramId.Text(), false);
        }

        if (paramCount >= parameters.Length)
        {
            return null;
        }
        var restParameter = parameters[paramCount];
        if (getParameterDeclarationIdentifier(restParameter) is not { } restId)
        {
            return null;
        }

        var restType = checker.GetTypeOfSymbol(restParameter);
        if (restType.IsTupleType())
        {
            var tupleType = restType.Target().AsTupleType();
            var elementInfos = tupleType.ElementInfos();
            int index = pos - paramCount;
            int restArgumentCount = argumentCount - paramCount;
            int firstVariableIndex = tupleType.FixedLength();
            int trailingFixedCount = CheckerUtil.GetEndElementCount(tupleType, ElementFlags.Fixed);
            // Optional trailing elements may be omitted, so only required ones can be aligned from the end.
            int requiredTrailingCount = CheckerUtil.GetEndElementCount(tupleType, ElementFlags.Required);
            // With [...head: T, first?: number], optional<T>(...x, 1) might consume 1 in T.
            if (uncertainTupleSpread && (offsetFromEnd <= 0 || offsetFromEnd > requiredTrailingCount))
            {
                return null;
            }
            int variableCount = elementInfos.Length - firstVariableIndex - trailingFixedCount;
            if (trailingFixedCount > 0 && variableCount > 0)
            {
                if (offsetFromEnd > 0 && offsetFromEnd <= requiredTrailingCount)
                {
                    // In [...middle: string[], last: string], f(...xs, "end") has a known last argument.
                    index = elementInfos.Length - offsetFromEnd;
                }
                else if (offsetFromEnd > trailingFixedCount)
                {
                    // In f(...xs, "middle", "end"), "middle" cannot be the trailing last element.
                    return null;
                }
                else if (argumentCount >= 0 && restArgumentCount >= firstVariableIndex + trailingFixedCount)
                {
                    // With no spread, [...middle: string[], last: string] assigns the last argument to last.
                    int trailingStart = restArgumentCount - trailingFixedCount;
                    if (index >= trailingStart)
                    {
                        // fn(true, 1, "a", "b", "end") associates "end" with last, not middle.
                        index = elementInfos.Length - (restArgumentCount - index);
                    }
                    else if (index >= firstVariableIndex && (variableCount > 1 || index > firstVariableIndex))
                    {
                        // In [...middle: string[], last: string], only the first middle argument gets a hint;
                        // with multiple variadics, none can be assigned to a particular rest element.
                        return null;
                    }
                }
            }
            if (index < elementInfos.Length && elementInfos[index].LabeledDeclaration() is { } associatedName)
            {
                Debug.Assert(IsIdentifier(associatedName.Name()));
                var dotDotDotToken = IsNamedTupleMember(associatedName)
                    ? associatedName.AsNamedTupleMember().DotDotDotToken
                    : associatedName.AsParameterDeclaration().DotDotDotToken;
                return new parameterInfo(associatedName.Name(), associatedName.Name().Text(), dotDotDotToken != null);
            }

            return null;
        }

        // In g(...x, "end") with x: [number, number?], the rest position of "end" is uncertain.
        return !uncertainTupleSpread && pos == paramCount ? new parameterInfo(restId, restParameter.Name(), true) : null;
    }

    private readonly bool leadingCommentsContainsParameterName(Node node, string name)
    {
        if (!ScannerUtil.IsIdentifierText(name, file.LanguageVariant))
        {
            return false;
        }

        foreach (var r in getLeadingCommentRangesOfNode(node, file))
        {
            var commentText = file.Text().AsSpan(r.Pos(), r.End() - r.Pos());
            while (!commentText.IsEmpty && isTrimmed(commentText[0]))
            {
                commentText = commentText[1..];
            }
            while (!commentText.IsEmpty && isTrimmed(commentText[^1]))
            {
                commentText = commentText[..^1];
            }
            if (commentText.SequenceEqual(name))
            {
                return true;
            }
        }

        return false;

        static bool isTrimmed(char ch) => CharUtil.IsSpace(ch) || ch is '/' or '*';
    }

    private readonly int getTypeAnnotationPosition(Node decl) =>
        AstNavUtil.FindChildOfKind(decl, Kind.CloseParenToken, file) is { } closeParenToken ? closeParenToken.End() : decl.ParameterList().End();
}

/// <summary>Go: the closures of <c>getInlayHintLabelParts</c>.</summary>
internal readonly struct inlayHintLabelWriter(inlayHintState s, Dictionary<Node, Symbol> idToSymbol)
{
    public readonly List<InlayHintLabelPart> parts = [];

    private void add(string text) => parts.Add(new InlayHintLabelPart { Value = text });

    public void visitForDisplayParts(Node node)
    {
        if (node == null)
        {
            return;
        }

        string tokenString = ScannerUtil.TokenToString(node.Kind);
        if (!string.IsNullOrEmpty(tokenString))
        {
            add(tokenString);
            return;
        }

        if (IsLiteralExpression(node))
        {
            add(s.getLiteralText(node));
            return;
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
                var identifierText = node.Text();
                Node name = null;
                if (idToSymbol.TryGetValue(node, out var symbol) && symbol?.Declarations() is { Length: > 0 } declarations)
                {
                    name = GetNameOfDeclaration(declarations[0]);
                }
                if (name != null)
                {
                    parts.Add(s.getNodeDisplayPart(identifierText, name));
                }
                else
                {
                    add(identifierText);
                }
                break;
            case Kind.QualifiedName:
                visitForDisplayParts(node.AsQualifiedName().Left);
                add(".");
                visitForDisplayParts(node.AsQualifiedName().Right);
                break;
            case Kind.TypePredicate:
                if (node.AsTypePredicateNode().AssertsModifier != null)
                {
                    add("asserts ");
                }
                visitForDisplayParts(node.AsTypePredicateNode().ParameterName);
                if (node.Type() != null)
                {
                    add(" is ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.TypeReference:
                visitForDisplayParts(node.AsTypeReferenceNode().TypeName);
                if (node.TypeArguments() is { Length: > 0 })
                {
                    add("<");
                    visitDisplayPartList(node.TypeArguments(), ",");
                    add(">");
                }
                break;
            case Kind.TypeParameter:
                if (node.ModifierNodes() is { Length: > 0 })
                {
                    visitDisplayPartList(node.ModifierNodes(), "");
                }
                visitForDisplayParts(node.Name());
                if (node.AsTypeParameterDeclaration().Constraint != null)
                {
                    add(" extends ");
                    visitForDisplayParts(node.AsTypeParameterDeclaration().Constraint);
                }
                if (node.AsTypeParameterDeclaration().DefaultType != null)
                {
                    add(" = ");
                    visitForDisplayParts(node.AsTypeParameterDeclaration().DefaultType);
                }
                break;
            case Kind.Parameter:
                if (node.ModifierNodes() is { Length: > 0 })
                {
                    visitDisplayPartList(node.ModifierNodes(), " ");
                }
                if (node.AsParameterDeclaration().DotDotDotToken != null)
                {
                    add("...");
                }
                visitForDisplayParts(node.Name());
                if (node.QuestionToken() != null)
                {
                    add("?");
                }
                if (node.Type() != null)
                {
                    add(": ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.ConstructorType:
                add("new ");
                visitParametersAndTypeParameters(node);
                add(" => ");
                visitForDisplayParts(node.Type());
                break;
            case Kind.TypeQuery:
                add("typeof ");
                visitForDisplayParts(node.AsTypeQueryNode().ExprName);
                if (node.TypeArguments() is { Length: > 0 })
                {
                    add("<");
                    visitDisplayPartList(node.TypeArguments(), ", ");
                    add(">");
                }
                break;
            case Kind.TypeLiteral:
                add("{");
                if (node.Members() is { Length: > 0 })
                {
                    add(" ");
                    visitDisplayPartList(node.Members(), "; ");
                    add(" ");
                }
                add("}");
                break;
            case Kind.ArrayType:
                visitForDisplayParts(node.AsArrayTypeNode().ElementType);
                add("[]");
                break;
            case Kind.TupleType:
                add("[");
                visitDisplayPartList(node.Elements(), ", ");
                add("]");
                break;
            case Kind.NamedTupleMember:
                if (node.AsNamedTupleMember().DotDotDotToken != null)
                {
                    add("...");
                }
                visitForDisplayParts(node.Name());
                if (node.QuestionToken() != null)
                {
                    add("?");
                }
                add(": ");
                visitForDisplayParts(node.Type());
                break;
            case Kind.OptionalType:
                visitForDisplayParts(node.Type());
                add("?");
                break;
            case Kind.RestType:
                add("...");
                visitForDisplayParts(node.Type());
                break;
            case Kind.UnionType:
                if (node.AsUnionTypeNode().Types != null)
                {
                    visitDisplayPartList(node.AsUnionTypeNode().Types.Nodes, " | ");
                }
                break;
            case Kind.IntersectionType:
                if (node.AsIntersectionTypeNode().Types != null)
                {
                    visitDisplayPartList(node.AsIntersectionTypeNode().Types.Nodes, " & ");
                }
                break;
            case Kind.ConditionalType:
                visitForDisplayParts(node.AsConditionalTypeNode().CheckType);
                add(" extends ");
                visitForDisplayParts(node.AsConditionalTypeNode().ExtendsType);
                add(" ? ");
                visitForDisplayParts(node.AsConditionalTypeNode().TrueType);
                add(" : ");
                visitForDisplayParts(node.AsConditionalTypeNode().FalseType);
                break;
            case Kind.InferType:
                add("infer ");
                visitForDisplayParts(node.AsInferTypeNode().TypeParameter);
                break;
            case Kind.ParenthesizedType:
                add("(");
                visitForDisplayParts(node.Type());
                add(")");
                break;
            case Kind.TypeOperator:
                add(ScannerUtil.TokenToString(node.AsTypeOperatorNode().Operator));
                visitForDisplayParts(node.Type());
                break;
            case Kind.IndexedAccessType:
                visitForDisplayParts(node.AsIndexedAccessTypeNode().ObjectType);
                add("[");
                visitForDisplayParts(node.AsIndexedAccessTypeNode().IndexType);
                add("]");
                break;
            case Kind.MappedType:
                add("{ ");
                if (node.AsMappedTypeNode().ReadonlyToken != null)
                {
                    if (node.AsMappedTypeNode().ReadonlyToken.Kind == Kind.PlusToken)
                    {
                        add("+");
                    }
                    else if (node.AsMappedTypeNode().ReadonlyToken.Kind == Kind.MinusToken)
                    {
                        add("-");
                    }
                    add("readonly ");
                }
                add("[");
                visitForDisplayParts(node.AsMappedTypeNode().TypeParameter);
                if (node.AsMappedTypeNode().NameType != null)
                {
                    add(" as ");
                    visitForDisplayParts(node.AsMappedTypeNode().NameType);
                }
                add("]");
                if (node.QuestionToken() != null)
                {
                    if (node.QuestionToken().Kind == Kind.PlusToken)
                    {
                        add("+");
                    }
                    else if (node.QuestionToken().Kind == Kind.MinusToken)
                    {
                        add("-");
                    }
                    add("?");
                }
                add(": ");
                if (node.Type() != null)
                {
                    visitForDisplayParts(node.Type());
                }
                add("; }");
                break;
            case Kind.LiteralType:
                visitForDisplayParts(node.AsLiteralTypeNode().Literal);
                break;
            case Kind.FunctionType:
                visitParametersAndTypeParameters(node);
                add(" => ");
                visitForDisplayParts(node.Type());
                break;
            case Kind.ImportType:
                if (node.AsImportTypeNode().IsTypeOf)
                {
                    add("typeof ");
                }
                add("import(");
                visitForDisplayParts(node.AsImportTypeNode().Argument);
                add(")");
                if (node.AsImportTypeNode().Qualifier != null)
                {
                    add(".");
                    visitForDisplayParts(node.AsImportTypeNode().Qualifier);
                }
                if (node.TypeArguments() is { Length: > 0 })
                {
                    add("<");
                    visitDisplayPartList(node.TypeArguments(), ", ");
                    add(">");
                }
                break;
            case Kind.PropertySignature:
                if (node.ModifierNodes() is { Length: > 0 })
                {
                    visitDisplayPartList(node.ModifierNodes(), " ");
                    add(" ");
                }
                visitForDisplayParts(node.Name());
                if (node.PostfixToken() != null)
                {
                    add(ScannerUtil.TokenToString(node.PostfixToken().Kind));
                }
                if (node.Type() != null)
                {
                    add(": ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.IndexSignature:
                add("[");
                visitDisplayPartList(node.Parameters(), ", ");
                add("]");
                if (node.Type() != null)
                {
                    add(": ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.MethodSignature:
                if (node.ModifierNodes() is { Length: > 0 })
                {
                    visitDisplayPartList(node.ModifierNodes(), " ");
                    add(" ");
                }
                visitForDisplayParts(node.Name());
                if (node.PostfixToken() != null)
                {
                    add(ScannerUtil.TokenToString(node.PostfixToken().Kind));
                }
                visitParametersAndTypeParameters(node);
                if (node.Type() != null)
                {
                    add(": ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                if (node.ModifierNodes() is { Length: > 0 })
                {
                    visitDisplayPartList(node.ModifierNodes(), " ");
                    add(" ");
                }
                if (node.Kind == Kind.GetAccessor)
                {
                    add("get ");
                }
                else
                {
                    add("set ");
                }
                visitForDisplayParts(node.Name());
                visitParametersAndTypeParameters(node);
                if (node.Type() != null)
                {
                    add(": ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.CallSignature:
                visitParametersAndTypeParameters(node);
                if (node.Type() != null)
                {
                    add(": ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.ConstructSignature:
                add("new ");
                visitParametersAndTypeParameters(node);
                if (node.Type() != null)
                {
                    add(": ");
                    visitForDisplayParts(node.Type());
                }
                break;
            case Kind.ArrayBindingPattern:
                add("[");
                visitDisplayPartList(node.Elements(), ", ");
                add("]");
                break;
            case Kind.ObjectBindingPattern:
                add("{");
                if (node.Elements() is { Length: > 0 })
                {
                    add(" ");
                    visitDisplayPartList(node.Elements(), ", ");
                    add(" ");
                }
                add("}");
                break;
            case Kind.BindingElement:
                visitForDisplayParts(node.Name());
                break;
            case Kind.PrefixUnaryExpression:
                add(ScannerUtil.TokenToString(node.AsPrefixUnaryExpression().Operator));
                visitForDisplayParts(node.AsPrefixUnaryExpression().Operand);
                break;
            case Kind.TemplateLiteralType:
                visitForDisplayParts(node.AsTemplateLiteralTypeNode().Head);
                foreach (var span in node.AsTemplateLiteralTypeNode().TemplateSpans.Nodes)
                {
                    visitForDisplayParts(span);
                }
                break;
            case Kind.TemplateHead:
                add(s.getLiteralText(node));
                break;
            case Kind.TemplateLiteralTypeSpan:
                visitForDisplayParts(node.Type());
                visitForDisplayParts(node.AsTemplateLiteralTypeSpan().Literal);
                break;
            case Kind.TemplateMiddle:
            case Kind.TemplateTail:
                add(s.getLiteralText(node));
                break;
            case Kind.ThisType:
                add("this");
                break;
            case Kind.ComputedPropertyName:
                add("[");
                visitForDisplayParts(node.Expression());
                add("]");
                break;
            case Kind.PropertyAccessExpression:
                visitForDisplayParts(node.Expression());
                add(".");
                visitForDisplayParts(node.Name());
                break;
            case Kind.ElementAccessExpression:
                visitForDisplayParts(node.Expression());
                add("[");
                visitForDisplayParts(node.AsElementAccessExpression().ArgumentExpression);
                add("]");
                break;
            default:
                Debug.FailBadSyntaxKind(node);
                break;
        }
    }

    private void visitDisplayPartList(ReadOnlySpan<Node> nodes, string separator)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            if (i > 0)
            {
                add(separator);
            }
            visitForDisplayParts(nodes[i]);
        }
    }

    private void visitParametersAndTypeParameters(Node node)
    {
        if (node.TypeParameters() is { Length: > 0 } typeParameters)
        {
            add("<");
            visitDisplayPartList(typeParameters, ", ");
            add(">");
        }
        add("(");
        visitDisplayPartList(node.Parameters(), ", ");
        add(")");
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool shouldShowParameterNameHints(InlayHintsPreferences preferences) =>
        preferences.IncludeInlayParameterNameHints is IncludeInlayParameterNameHints.Literals or IncludeInlayParameterNameHints.All;

    internal static bool shouldShowLiteralParameterNameHintsOnly(InlayHintsPreferences preferences) =>
        preferences.IncludeInlayParameterNameHints == IncludeInlayParameterNameHints.Literals;

    /// <summary>node is FunctionDeclaration | ArrowFunction | FunctionExpression | MethodDeclaration | GetAccessor</summary>
    internal static bool isSignatureSupportingReturnAnnotation(Node node) =>
        node.Kind is Kind.ArrowFunction or Kind.FunctionExpression or Kind.FunctionDeclaration or Kind.MethodDeclaration or Kind.GetAccessor;

    internal static bool isHintableDeclaration(Node node)
    {
        if ((IsPartOfParameterDeclaration(node) || IsVariableDeclaration(node) && IsVarConst(node)) && node.Initializer() is { } nodeInitializer)
        {
            var initializer = SkipParentheses(nodeInitializer);
            return !(isHintableLiteral(initializer) || IsNewExpression(initializer) || IsObjectLiteralExpression(initializer) || IsAssertionExpression(initializer));
        }
        return true;
    }

    internal static bool isHintableLiteral(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PrefixUnaryExpression:
                var operand = node.AsPrefixUnaryExpression().Operand;
                return IsLiteralExpression(operand) || IsIdentifier(operand) && IsInfinityOrNaNString(operand.Text());
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NullKeyword:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.TemplateExpression:
                return true;
            case Kind.Identifier:
                string name = node.Text();
                return name == "undefined" || IsInfinityOrNaNString(name);
        }
        return IsLiteralExpression(node);
    }

    internal static bool isModuleReferenceType(Type t) => t.Symbol() is { } symbol && (symbol.Flags() & SymbolFlags.Module) != 0;

    internal static Node getParameterDeclarationIdentifier(Symbol symbol) =>
        symbol.ValueDeclaration() is { } declaration && IsParameterDeclaration(declaration) && IsIdentifier(declaration.Name()) ? declaration.Name() : null;

    internal static bool identifierOrAccessExpressionPostfixMatchesParameterName(Node expr, string parameterName) =>
        IsIdentifier(expr) ? expr.Text() == parameterName
        : IsPropertyAccessExpression(expr) && expr.Name().Text() == parameterName;

    internal static bool isAnyInlayHintEnabled(InlayHintsPreferences preferences) =>
        preferences.IncludeInlayParameterNameHints != IncludeInlayParameterNameHints.None
        || preferences.IncludeInlayFunctionParameterTypeHints.IsTrue()
        || preferences.IncludeInlayVariableTypeHints.IsTrue()
        || preferences.IncludeInlayPropertyDeclarationTypeHints.IsTrue()
        || preferences.IncludeInlayFunctionLikeReturnTypeHints.IsTrue()
        || preferences.IncludeInlayEnumMemberValueHints.IsTrue();
}
