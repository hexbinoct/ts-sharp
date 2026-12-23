// Ported from TypeScript v7.1.2: tsc/internal/ls/signaturehelp.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Flags = TsSharp.NodeBuilding.Flags;
using InternalFlags = TsSharp.NodeBuilding.InternalFlags;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using Signature = TsSharp.Checking.Signature;
using SignatureKind = TsSharp.Checking.SignatureKind;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

/// <summary>Go: a struct with three pointers, of which one is set.</summary>
internal abstract record Invocation;

internal sealed record callInvocation(Node node) : Invocation;

internal sealed record typeArgsInvocation(Node called) : Invocation;

/// <param name="signature">The signature of the function that the context asks for.</param>
/// <param name="node">Just for enclosingDeclaration for printing types.</param>
/// <param name="symbol">What has this signature.</param>
internal sealed record contextualInvocation(Signature signature, Node node, Symbol symbol) : Invocation;

internal sealed class argumentListInfo
{
    public bool isTypeParameterList;
    public Invocation invocation;
    public TextRange argumentsSpan;
    public int argumentIndex;

    /// <summary>argumentCount is the *apparent* number of arguments.</summary>
    public int argumentCount;
}

/// <summary>
/// Represents the signature of something callable. A signature
/// can have a label, like a function-name, a doc-comment, and
/// a set of parameters.
/// </summary>
internal sealed class signatureInformation
{
    /// <summary>The Label of this signature. Will be shown in the UI.</summary>
    public string Label;

    /// <summary>The human-readable doc-comment of this signature. Will be shown in the UI but can be omitted.</summary>
    public string Documentation;

    /// <summary>The Parameters of this signature.</summary>
    public signatureHelpParameter[] Parameters;

    /// <summary>Needed only here, not in lsp.</summary>
    public bool IsVariadic;

    /// <summary>Classified text runs for VS colorized label.</summary>
    public VSClassifiedTextRun[] ColorizedRuns = [];
}

internal readonly record struct signatureHelpItemInfo(bool isVariadic, signatureHelpParameter[] parameters, displayPartsWriter writer);

internal readonly record struct signatureHelpParameter(ParameterInformation parameterInfo, bool isRest = false, bool isOptional = false);

/// <summary>Either the candidates of a call, or a type (typeInfo).</summary>
internal readonly record struct CandidateOrTypeInfo(Signature[] candidates, Signature resolvedSignature, Symbol typeInfo);

public sealed partial class LanguageService
{
    // SignatureHelpTriggerCharacters and SignatureHelpRetriggerCharacters are the characters that trigger and
    // re-trigger signature help. They are advertised both in the static server capabilities and in the dynamic
    // content-mapper registration, so they live here to keep those two declarations in sync.
    public static ReadOnlySpan<string> SignatureHelpTriggerCharacters => new[] { "(", ",", "<" };

    public static ReadOnlySpan<string> SignatureHelpRetriggerCharacters => new[] { ")" };

    public (SignatureHelpResponse, Exception) ProvideSignatureHelp(Context ctx, DocumentUri documentURI, Position position, SignatureHelpContext context)
    {
        var (program, sourceFile) = getProgramAndFile(documentURI);
        var positions = converters.FromLSPPositionForSourceFile(sourceFile, position, Feature.SignatureHelp);
        foreach (var projection in positions)
        {
            if (!projection.Fidelity.IsSingleSegment())
            {
                continue;
            }
            if (GetSignatureHelpItems(ctx, projection.Position, program, projection.Script, context) is { } items)
            {
                return (items, null);
            }
        }
        return default;
    }

    private enum signatureHelpTriggerReasonKind
    {
        None = 0, // was undefined
        Invoked = 1, // was "invoked"
        CharacterTyped = 2, // was "characterTyped"
        Retriggered = 3, // was "retrigger"
    }

    public SignatureHelp GetSignatureHelpItems(Context ctx, int position, Program program, SourceFile sourceFile, SignatureHelpContext context)
    {
        var (typeChecker, done) = program.GetTypeCheckerForFile(ctx, sourceFile);
        try
        {
            // Decide whether to show signature help
            var startingToken = AstNavUtil.FindPrecedingToken(sourceFile, position);
            if (startingToken == null)
            {
                // We are at the beginning of the file
                return null;
            }

            // Emulate VS Code's toTsTriggerReason.
            var triggerReasonKind = context switch
            {
                null => signatureHelpTriggerReasonKind.None,
                { TriggerKind: SignatureHelpTriggerKind.TriggerCharacter, TriggerCharacter: not null } or { TriggerKind: SignatureHelpTriggerKind.ContentChange } =>
                    context.IsRetrigger ? signatureHelpTriggerReasonKind.Retriggered : signatureHelpTriggerReasonKind.CharacterTyped,
                _ => signatureHelpTriggerReasonKind.Invoked,
            };

            // Only need to be careful if the user typed a character and signature help wasn't showing.
            bool onlyUseSyntacticOwners = triggerReasonKind == signatureHelpTriggerReasonKind.CharacterTyped;

            // Bail out quickly in the middle of a string or comment, don't provide signature help unless the user explicitly requested it.
            if (onlyUseSyntacticOwners && (IsInString(sourceFile, position, startingToken) || isInComment(sourceFile, position, startingToken) != null))
            {
                return null;
            }

            bool isManuallyInvoked = triggerReasonKind == signatureHelpTriggerReasonKind.Invoked;
            var argumentInfo = getContainingArgumentInfo(startingToken, sourceFile, typeChecker, isManuallyInvoked, position);
            if (argumentInfo == null || ctx.Err() != null)
            {
                return null;
            }

            // Extra syntactic and semantic filtering of signature help
            var candidateInfo = getCandidateOrTypeInfo(argumentInfo, typeChecker, sourceFile, startingToken, onlyUseSyntacticOwners);

            if (ctx.Err() != null)
            {
                return null;
            }

            return candidateInfo switch
            {
                // For JS files, try a fallback that searches all source files for declarations
                // with matching names that have call signatures. This is a heuristic for untyped JS code.
                null => IsSourceFileJS(sourceFile) ? createJSSignatureHelpItems(ctx, argumentInfo, program, typeChecker) : null,
                { candidates: { } candidates, resolvedSignature: var resolvedSignature } =>
                    createSignatureHelpItems(ctx, candidates, resolvedSignature, argumentInfo, sourceFile, typeChecker, onlyUseSyntacticOwners),
                { typeInfo: var symbol } => createTypeHelpItems(ctx, symbol, argumentInfo, sourceFile, typeChecker),
            };
        }
        finally
        {
            done();
        }
    }

    /// <summary>
    /// createJSSignatureHelpItems is a fallback for JavaScript files when normal signature help
    /// doesn't produce results. It searches all source files for declarations with matching names
    /// that have call signatures.
    /// </summary>
    private SignatureHelp createJSSignatureHelpItems(Context ctx, argumentListInfo argumentInfo, Program program, Checker c)
    {
        if (argumentInfo.invocation is contextualInvocation)
        {
            return null;
        }
        // See if we can find some symbol with the call expression name that has call signatures.
        var expression = getExpressionFromInvocation(argumentInfo);
        if (!IsPropertyAccessExpression(expression))
        {
            return null;
        }
        string name = expression.Name().Text();
        if (name == "")
        {
            return null;
        }

        foreach (var sf in program.GetSourceFiles())
        {
            var visitor = new namedDeclarationVisitor(this, ctx, sf, name, argumentInfo, c);
            visitor.Visit(sf);
            if (visitor.result != null)
            {
                return visitor.result;
            }
        }
        return null;
    }

    /// <summary>Go: <c>findSignatureHelpFromNamedDeclarations</c>.</summary>
    private struct namedDeclarationVisitor(LanguageService l, Context ctx, SourceFile sourceFile, string name, argumentListInfo argumentInfo, Checker c) : INodeVisitor
    {
        public SignatureHelp result = null;

        public bool Visit(Node node)
        {
            if (GetDeclarationName(node) == name && node.Symbol() is { } symbol
                && c.GetTypeOfSymbolAtLocation(symbol, node) is { } t
                && c.GetCallSignatures(t) is { Length: > 0 } callSignatures)
            {
                result = l.createSignatureHelpItems(ctx, callSignatures, callSignatures[0], argumentInfo, sourceFile, c, true /*useFullPrefix*/);
                if (result != null)
                {
                    return true;
                }
            }
            return node.ForEachChild(ref this);
        }
    }

    private SignatureHelp createSignatureHelpItems(Context ctx, Signature[] candidates, Signature resolvedSignature, argumentListInfo argumentInfo, SourceFile sourceFile, Checker c, bool useFullPrefix)
    {
        var caps = LsProtoUtil.GetClientCapabilities(ctx);
        var sigInfoCaps = caps.TextDocument.SignatureHelp.SignatureInformation;
        var docFormat = LsProtoUtil.PreferredMarkupKind(sigInfoCaps.DocumentationFormat);
        bool vsCapability = caps.VSSupportsVisualStudioExtensions;

        var enclosingDeclaration = getEnclosingDeclarationFromInvocation(argumentInfo.invocation);
        if (enclosingDeclaration == null)
        {
            return null;
        }
        Symbol callTargetSymbol;
        if (argumentInfo.invocation is contextualInvocation contextual)
        {
            callTargetSymbol = contextual.symbol;
        }
        else
        {
            callTargetSymbol = c.GetSymbolAtLocation(getExpressionFromInvocation(argumentInfo));
            if (callTargetSymbol == null && useFullPrefix && resolvedSignature.Declaration() != null)
            {
                callTargetSymbol = resolvedSignature.Declaration().Symbol();
            }
        }

        string callTargetDisplayParts = "";
        // A contextual signature for an anonymous inline function type (e.g. a callback
        // argument) has a synthetic symbol whose name is an internal marker such as
        // "\xFEtype". There is no meaningful name to show, so render the signature with
        // no prefix (as we already do when there is no call target symbol) rather than
        // leaking the internal name.
        if (callTargetSymbol != null && !callTargetSymbol.Name().StartsWith(InternalSymbolNamePrefixChar))
        {
            callTargetDisplayParts = useFullPrefix
                ? c.SymbolToStringEx(callTargetSymbol, sourceFile, SymbolFlags.None, SymbolFormatFlags.UseAliasDefinedOutsideCurrentScope)
                : c.SymbolToString(callTargetSymbol);
        }

        int selectedItemIndex = 0;
        var flattenedSignatures = new List<signatureInformation>();
        foreach (var candidateSignature in candidates)
        {
            var item = getSignatureHelpItem(candidateSignature, argumentInfo.isTypeParameterList, callTargetDisplayParts, callTargetSymbol, enclosingDeclaration, sourceFile, c, docFormat, vsCapability);
            if (candidateSignature == resolvedSignature)
            {
                selectedItemIndex = flattenedSignatures.Count;
                if (item.Length > 1)
                {
                    int fits = Array.FindIndex(item, j => j.IsVariadic || j.Parameters.Length >= argumentInfo.argumentCount);
                    selectedItemIndex += Math.Max(fits, 0);
                }
            }
            flattenedSignatures.AddRange(item);
        }

        if (flattenedSignatures.Count == 0)
        {
            return null;
        }

        // Check client capabilities for activeParameter handling
        bool supportsPerSignatureActiveParam = sigInfoCaps.ActiveParameterSupport;
        bool supportsNullActiveParam = sigInfoCaps.NoActiveParameterSupport;

        // Converting []signatureInformation to []*lsproto.SignatureInformation
        var signatures = new SignatureInformation[flattenedSignatures.Count];
        for (int i = 0; i < signatures.Length; i++)
        {
            var item = flattenedSignatures[i];
            signatures[i] = new SignatureInformation
            {
                Label = item.Label,
                Documentation = item.Documentation != null
                    ? new MarkupContent { Kind = docFormat, Value = item.Documentation }
                    : (StringOrMarkupContent?)null,
                Parameters = Array.ConvertAll(item.Parameters, static param => param.parameterInfo),

                // Set VS-specific colorized label if we have classified runs
                VSColorizedLabel = item.ColorizedRuns.Length > 0 ? new VSClassifiedTextElement { Runs = item.ColorizedRuns } : null,

                // If client supports per-signature activeParameter, set it on each SignatureInformation
                ActiveParameter = supportsPerSignatureActiveParam ? computeActiveParameter(item, argumentInfo.argumentIndex, supportsNullActiveParam) : null,
            };
        }

        return new SignatureHelp
        {
            Signatures = signatures,
            ActiveSignature = (uint)selectedItemIndex,

            // If client doesn't support per-signature activeParameter, set it on the top-level SignatureHelp
            ActiveParameter = supportsPerSignatureActiveParam
                ? null
                : computeActiveParameter(flattenedSignatures[selectedItemIndex], argumentInfo.argumentIndex, supportsNullActiveParam),
        };
    }

    private signatureInformation[] getSignatureHelpItem(Signature candidate, bool isTypeParameterList, string callTargetSymbol, Symbol callTargetSym, Node enclosingDeclaration, SourceFile sourceFile, Checker c, MarkupKind docFormat, bool vsCapability)
    {
        var emitContext = PrinterUtil.NewEmitContext();
        var infos = isTypeParameterList
            ? itemInfoForTypeParameters(candidate, c, enclosingDeclaration, sourceFile, vsCapability, emitContext)
            : itemInfoForParameters(candidate, c, enclosingDeclaration, sourceFile, docFormat, vsCapability, emitContext);

        var suffixDpw = returnTypeToDisplayParts(candidate, c, enclosingDeclaration, sourceFile, vsCapability, emitContext);

        // Generate documentation from the signature's declaration
        string documentation = null;
        if (candidate.Declaration() is { } declaration)
        {
            string doc = getDocumentationFromDeclaration(documentationLocationMapper(Feature.SignatureHelp), c, null, declaration, null, docFormat, true /*commentOnly*/);
            if (doc != "")
            {
                documentation = doc;
            }
        }

        var result = new signatureInformation[infos.Length];
        for (int i = 0; i < infos.Length; i++)
        {
            var labelDpw = new displayPartsWriter(vsCapability);
            if (callTargetSymbol != "")
            {
                labelDpw.WriteSymbol(callTargetSymbol, callTargetSym);
            }
            labelDpw.WriteFrom(infos[i].writer);
            labelDpw.WriteFrom(suffixDpw);

            result[i] = new signatureInformation
            {
                Label = labelDpw.String(),
                Documentation = documentation,
                Parameters = infos[i].parameters,
                IsVariadic = infos[i].isVariadic,
                ColorizedRuns = labelDpw.GetRuns(),
            };
        }
        return result;
    }

    /// <summary>
    /// The items for a cursor in the type arguments: their parameters are the type parameters. (Go also makes the
    /// items of the parameters, and does not use them.)
    /// </summary>
    private static signatureHelpItemInfo[] itemInfoForTypeParameters(Signature candidateSignature, Checker c, Node enclosingDeclaration, SourceFile sourceFile, bool vsCapability, EmitContext emitContext)
    {
        var builder = CheckerUtil.NewNodeBuilder(c, emitContext);
        var p = signatureHelpPrinter(emitContext);

        var signatureHelpTypeParameters = createSignatureHelpParametersForTypeParameters(
            (candidateSignature.Target() ?? candidateSignature).TypeParameters(), sourceFile, enclosingDeclaration, builder, p);

        // Creating type parameter display label
        var dpw = new displayPartsWriter(vsCapability);
        writeTypeParameterList(dpw, signatureHelpTypeParameters);

        // Creating display label for parameters like, (a: string, b: number)
        var lists = c.GetExpandedParameters(candidateSignature, false) ?? [];
        var result = new signatureHelpItemInfo[lists.Length];
        for (int i = 0; i < lists.Length; i++)
        {
            var paramDpw = new displayPartsWriter(vsCapability);
            paramDpw.WriteFrom(dpw);
            paramDpw.WritePunctuation("(");
            var parameterList = lists[i] ?? [];
            for (int j = 0; j < parameterList.Length; j++)
            {
                if (j > 0)
                {
                    paramDpw.WritePunctuation(", ");
                }
                paramDpw.WriteFrom(parameterToDisplayParts(parameterList[j], enclosingDeclaration, builder, p, sourceFile, vsCapability));
            }
            paramDpw.WritePunctuation(")");

            result[i] = new signatureHelpItemInfo(isVariadic: false, signatureHelpTypeParameters, paramDpw);
        }
        return result;
    }

    private signatureHelpItemInfo[] itemInfoForParameters(Signature candidateSignature, Checker c, Node enclosingDeclaration, SourceFile sourceFile, MarkupKind docFormat, bool vsCapability, EmitContext emitContext)
    {
        var builder = CheckerUtil.NewNodeBuilder(c, emitContext);
        var p = signatureHelpPrinter(emitContext);

        var signatureHelpTypeParameters = createSignatureHelpParametersForTypeParameters(
            candidateSignature.TypeParameters(), sourceFile, enclosingDeclaration, builder, p);

        // Creating display label for type parameters like, <T, U>
        var dpw = new displayPartsWriter(vsCapability);
        if (signatureHelpTypeParameters.Length != 0)
        {
            writeTypeParameterList(dpw, signatureHelpTypeParameters);
        }

        // Creating display parts for parameters. For example, (a: string, b: number)
        var lists = c.GetExpandedParameters(candidateSignature, false) ?? [];
        var result = new signatureHelpItemInfo[lists.Length];
        for (int i = 0; i < lists.Length; i++)
        {
            var parameterList = lists[i] ?? [];
            var parameters = new signatureHelpParameter[parameterList.Length];
            var paramDpw = new displayPartsWriter(vsCapability);
            paramDpw.WriteFrom(dpw);
            paramDpw.WritePunctuation("(");

            for (int j = 0; j < parameterList.Length; j++)
            {
                if (j > 0)
                {
                    paramDpw.WritePunctuation(", ");
                }
                var paramParts = parameterToDisplayParts(parameterList[j], enclosingDeclaration, builder, p, sourceFile, vsCapability);
                paramDpw.WriteFrom(paramParts);
                parameters[j] = createSignatureHelpParameterFromLabel(parameterList[j], paramParts.String(), c, docFormat);
            }
            paramDpw.WritePunctuation(")");

            bool isVariadic = c.HasEffectiveRestParameter(candidateSignature)
                && (lists.Length == 1 || parameterList is [.., { } last] && (last.CheckFlags() & CheckFlags.RestParameter) != 0);
            result[i] = new signatureHelpItemInfo(isVariadic, parameters, paramDpw);
        }
        return result;
    }

    /// <summary>createSignatureHelpParameterFromLabel creates a signatureHelpParameter from a pre-computed label string.</summary>
    private signatureHelpParameter createSignatureHelpParameterFromLabel(Symbol parameter, string label, Checker c, MarkupKind docFormat)
    {
        StringOrMarkupContent? documentation = null;
        if (parameter.ValueDeclaration() is { } declaration)
        {
            string doc = getDocumentationFromDeclaration(documentationLocationMapper(Feature.SignatureHelp), c, null, declaration, null, docFormat, true /*commentOnly*/);
            if (doc != "")
            {
                documentation = new MarkupContent { Kind = docFormat, Value = doc };
            }
        }
        return new signatureHelpParameter(
            new ParameterInformation { Label = label, Documentation = documentation },
            isRest: (parameter.CheckFlags() & CheckFlags.RestParameter) != 0,
            isOptional: (parameter.CheckFlags() & CheckFlags.OptionalParameter) != 0);
    }
}

public static partial class LanguageServiceUtil
{
    internal static SignatureHelp createTypeHelpItems(Context ctx, Symbol symbol, argumentListInfo argumentInfo, SourceFile sourceFile, Checker c)
    {
        if (c.GetLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol) is not { Length: > 0 } typeParameters)
        {
            return null;
        }
        var item = getTypeHelpItem(symbol, typeParameters, getEnclosingDeclarationFromInvocation(argumentInfo.invocation), sourceFile, c);

        // If client supports per-signature activeParameter, set it on SignatureInformation, otherwise on the
        // top-level SignatureHelp.
        bool supportsPerSignatureActiveParam = LsProtoUtil.GetClientCapabilities(ctx).TextDocument.SignatureHelp.SignatureInformation.ActiveParameterSupport;
        UintegerOrNull? activeParameter = new UintegerOrNull((uint)argumentInfo.argumentIndex);

        return new SignatureHelp
        {
            Signatures =
            [
                new SignatureInformation
                {
                    Label = item.Label,
                    Parameters = Array.ConvertAll(item.Parameters, static param => param.parameterInfo),
                    ActiveParameter = supportsPerSignatureActiveParam ? activeParameter : null,
                },
            ],
            ActiveSignature = 0,
            ActiveParameter = supportsPerSignatureActiveParam ? null : activeParameter,
        };
    }

    internal static signatureInformation getTypeHelpItem(Symbol symbol, Type[] typeParameters, Node enclosingDeclaration, SourceFile sourceFile, Checker c)
    {
        var emitContext = PrinterUtil.NewEmitContext();
        var builder = CheckerUtil.NewNodeBuilder(c, emitContext);
        var parameters = createSignatureHelpParametersForTypeParameters(typeParameters, sourceFile, enclosingDeclaration, builder, signatureHelpPrinter(emitContext));

        // Creating display label
        var displayParts = new displayPartsWriter(false /*vsCapability*/);
        displayParts.Write(c.SymbolToString(symbol));
        writeTypeParameterList(displayParts, parameters);

        return new signatureInformation { Label = displayParts.String(), Parameters = parameters };
    }

    /// <summary>
    /// computeActiveParameter calculates the active parameter index for a signature,
    /// handling variadic signatures and null support appropriately.
    /// </summary>
    internal static UintegerOrNull? computeActiveParameter(signatureInformation sig, int argumentIndex, bool supportsNull)
    {
        int paramCount = sig.Parameters.Length;
        if (paramCount == 0)
        {
            // No parameters, return nil (omit the field)
            return null;
        }

        uint activeParam = (uint)argumentIndex;

        if (sig.IsVariadic)
        {
            int firstRest = Array.FindIndex(sig.Parameters, static p => p.isRest);
            if (-1 < firstRest && firstRest < paramCount - 1)
            {
                // Middle rest parameter - we can't accurately highlight, so indicate "no active parameter"
                // Client doesn't support null, use out-of-range index (defaults to 0 per LSP spec)
                return supportsNull ? default(UintegerOrNull) : new UintegerOrNull((uint)paramCount);
            }
            // Clamp to last parameter for trailing rest parameters
            activeParam = Math.Min(activeParam, (uint)(paramCount - 1));
        }

        return new UintegerOrNull(activeParam);
    }

    internal static displayPartsWriter returnTypeToDisplayParts(Signature candidateSignature, Checker c, Node enclosingDeclaration, SourceFile sourceFile, bool vsCapability, EmitContext emitContext)
    {
        var dpw = new displayPartsWriter(vsCapability);

        // Add ": " prefix
        dpw.WritePunctuation(": ");

        if (c.GetTypePredicateOfSignature(candidateSignature) is { } predicate)
        {
            dpw.Write(c.TypePredicateToString(predicate));
        }
        else
        {
            var returnType = c.GetReturnTypeOfSignature(candidateSignature);
            var typeNode = c.TypeToTypeNode(returnType, enclosingDeclaration, signatureHelpNodeBuilderFlags, null);
            if (typeNode != null)
            {
                // Use a temporary writer for p.Write since the printer calls Clear() on its writer
                var tempDpw = new displayPartsWriter(vsCapability);
                signatureHelpPrinter(emitContext).Write(typeNode, sourceFile, tempDpw, null);
                dpw.WriteFrom(tempDpw);
            }
            else
            {
                dpw.Write(c.TypeToString(returnType));
            }
        }
        return dpw;
    }

    private const Flags signatureHelpNodeBuilderFlags = Flags.OmitParameterModifiers | Flags.IgnoreErrors | Flags.UseAliasDefinedOutsideCurrentScope;

    internal static Printer signatureHelpPrinter(EmitContext emitContext) =>
        PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF }, new PrintHandlers(), emitContext);

    internal static void writeTypeParameterList(displayPartsWriter dpw, signatureHelpParameter[] typeParameters)
    {
        dpw.WritePunctuation("<");
        for (int i = 0; i < typeParameters.Length; i++)
        {
            if (i > 0)
            {
                dpw.WritePunctuation(", ");
            }
            dpw.WriteClassified(typeParameters[i].parameterInfo.Label.String, ClassificationTypeName.TypeParameterName);
        }
        dpw.WritePunctuation(">");
    }

    internal static displayPartsWriter parameterToDisplayParts(Symbol param, Node enclosingDeclaration, NodeBuilder builder, Printer p, SourceFile sourceFile, bool vsCapability)
    {
        var paramNode = builder.SymbolToParameterDeclaration(param, enclosingDeclaration, signatureHelpNodeBuilderFlags, InternalFlags.None, null);
        // Use a temporary writer for p.Write since the printer calls Clear() on its writer
        var tempDpw = new displayPartsWriter(vsCapability);
        p.Write(paramNode, sourceFile, tempDpw, null);
        return tempDpw;
    }

    internal static signatureHelpParameter[] createSignatureHelpParametersForTypeParameters(Type[] typeParameters, SourceFile sourceFile, Node enclosingDeclaration, NodeBuilder builder, Printer p)
    {
        var result = new signatureHelpParameter[typeParameters?.Length ?? 0];
        for (int i = 0; i < result.Length; i++)
        {
            string display = p.Emit(builder.TypeParameterToDeclaration(typeParameters[i], enclosingDeclaration, signatureHelpNodeBuilderFlags, InternalFlags.None, null), sourceFile);
            result[i] = new signatureHelpParameter(new ParameterInformation { Label = display });
        }
        return result;
    }

    internal static Node getEnclosingDeclarationFromInvocation(Invocation invocation) => invocation switch
    {
        callInvocation call => call.node,
        typeArgsInvocation typeArgs => typeArgs.called,
        _ => ((contextualInvocation)invocation).node,
    };

    internal static Node getExpressionFromInvocation(argumentListInfo argumentInfo) =>
        argumentInfo.invocation is callInvocation call
            ? GetInvokedExpression(call.node)
            : ((typeArgsInvocation)argumentInfo.invocation).called;

    internal static CandidateOrTypeInfo? getCandidateOrTypeInfo(argumentListInfo info, Checker c, SourceFile sourceFile, Node startingToken, bool onlyUseSyntacticOwners)
    {
        switch (info.invocation)
        {
            case callInvocation call:
                if (onlyUseSyntacticOwners && !isSyntacticOwner(startingToken, call.node, sourceFile))
                {
                    return null;
                }

                var (resolvedSignature, callCandidates) = CheckerUtil.GetResolvedSignatureForSignatureHelp(call.node, info.argumentCount, c);
                return callCandidates is { Length: > 0 } ? new CandidateOrTypeInfo(callCandidates, resolvedSignature, null) : null;

            case typeArgsInvocation { called: var called }:
                var container = IsIdentifier(called) ? called.Parent : called;
                if (onlyUseSyntacticOwners && !containsPrecedingToken(startingToken, sourceFile, container))
                {
                    return null;
                }

                if (getPossibleGenericSignatures(called, info.argumentCount, c) is { Length: > 0 } candidates)
                {
                    return new CandidateOrTypeInfo(candidates, candidates[0], null);
                }

                // No symbol can happen in the case of an unresolved symbol.
                return c.GetSymbolAtLocation(called) is { } symbol ? new CandidateOrTypeInfo(null, null, symbol) : null;

            default:
                var signature = ((contextualInvocation)info.invocation).signature;
                return new CandidateOrTypeInfo([signature], signature, null);
        }
    }

    internal static bool isSyntacticOwner(Node startingToken, Node node, SourceFile sourceFile)
    {
        if (!IsCallOrNewExpression(node))
        {
            return false;
        }
        return startingToken.Kind switch
        {
            Kind.OpenParenToken or Kind.CommaToken => getChildrenFromNonJSDocNode(node, sourceFile).Contains(startingToken),
            Kind.LessThanToken => containsPrecedingToken(startingToken, sourceFile, node.Expression()),
            _ => false,
        };
    }

    internal static bool containsPrecedingToken(Node startingToken, SourceFile sourceFile, Node container)
    {
        int pos = startingToken.Pos();
        // There's a possibility that `startingToken.parent` contains only `startingToken` and
        // missing nodes, none of which are valid to be returned by `findPrecedingToken`. In that
        // case, the preceding token we want is actually higher up the tree—almost definitely the
        // next parent, but theoretically the situation with missing nodes might be happening on
        // multiple nested levels.
        for (var currentParent = startingToken.Parent; currentParent != null; currentParent = currentParent.Parent)
        {
            var precedingToken = AstNavUtil.FindPrecedingTokenEx(sourceFile, pos, currentParent, true /*excludeJSDoc*/);
            if (precedingToken != null)
            {
                return RangeContainsRange(container.Loc, precedingToken.Loc);
            }
        }
        return false;
    }

    internal static argumentListInfo getContainingArgumentInfo(Node node, SourceFile sourceFile, Checker checker, bool isManuallyInvoked, int position)
    {
        argumentListInfo firstArgumentInfo = null;
        for (var n = node; !IsSourceFile(n) && (isManuallyInvoked || !IsBlock(n)); n = n.Parent)
        {
            // If the node is not a subspan of its parent, this is a big problem.
            // There have been crashes that might be caused by this violation.
            if (!RangeContainsRange(n.Parent.Loc, n.Loc))
            {
                Debug.Fail($"Not a subspan. Child: {n.KindString()}, parent: {n.Parent.KindString()}");
            }
            var argumentInfo = getImmediatelyContainingArgumentOrContextualParameterInfo(n, position, sourceFile, checker);
            if (argumentInfo != null)
            {
                // For contextual invocations (e.g., arrow functions with contextual types),
                // always return immediately without checking the position.
                // This ensures that when inside a callback's parameter list, we show the callback's
                // signature, not the outer call's signature.
                if (argumentInfo.invocation is contextualInvocation)
                {
                    return argumentInfo;
                }

                // Remember the first (innermost) argument info we find
                firstArgumentInfo ??= argumentInfo;

                // If the position is at the end boundary of an argument list, keep the
                // innermost call. This covers cases like foo(bar("x"|)) where the cursor is
                // still inside the inner invocation, just before its closing paren.
                if (argumentInfo.argumentsSpan.End == position)
                {
                    return argumentInfo;
                }

                // If any call's span contains the position, return it.
                // We walk from inner to outer, so this naturally prefers the innermost call
                // when multiple calls contain the position.
                if (argumentInfo.argumentsSpan.Contains(position))
                {
                    return argumentInfo;
                }
            }
        }

        // No call's span contains the position. Fall back to the innermost call we found.
        // This covers boundary positions that are still syntactically associated with that
        // invocation, such as being at the end of the argument list or on the close paren.
        return firstArgumentInfo;
    }

    internal static argumentListInfo getImmediatelyContainingArgumentOrContextualParameterInfo(Node node, int position, SourceFile sourceFile, Checker checker) =>
        tryGetParameterInfo(node, sourceFile, checker) ?? getImmediatelyContainingArgumentInfo(node, position, sourceFile, checker);

    /// <summary>
    /// Returns relevant information for the argument list and the current argument if we are
    /// in the argument of an invocation; returns undefined otherwise.
    /// </summary>
    internal static argumentListInfo getImmediatelyContainingArgumentInfo(Node node, int position, SourceFile sourceFile, Checker c)
    {
        var parent = node.Parent;
        if (IsCallOrNewExpression(parent))
        {
            // There are 3 cases to handle:
            //   1. The token introduces a list, and should begin a signature help session
            //   2. The token is either not associated with a list, or ends a list, so the session should end
            //   3. The token is buried inside a list, and should give signature help
            //
            // The following are examples of each:
            //
            //    Case 1:
            //          foo<#T, U>(#a, b)    -> The token introduces a list, and should begin a signature help session
            //    Case 2:
            //          fo#o<T, U>#(a, b)#   -> The token is either not associated with a list, or ends a list, so the session should end
            //    Case 3:
            //          foo<T#, U#>(a#, #b#) -> The token is buried inside a list, and should give signature help
            // Find out if 'node' is an argument, a type argument, or neither
            if (getArgumentOrParameterListInfo(node, sourceFile, c) is not { } info)
            {
                return null;
            }
            return new argumentListInfo
            {
                isTypeParameterList = parent.TypeArgumentList() is { } parentTypeArgumentList && parentTypeArgumentList.Pos() == info.list.Pos(),
                invocation = new callInvocation(parent),
                argumentsSpan = info.argumentsSpan,
                argumentIndex = info.argumentIndex,
                argumentCount = info.argumentCount,
            };
        }
        else if (isNoSubstitutionTemplateLiteral(node) && isTaggedTemplateExpression(parent))
        {
            // Check if we're actually inside the template;
            // otherwise we'll fall out and return undefined.
            return isInsideTemplateLiteral(node, position, sourceFile)
                ? getArgumentListInfoForTemplate(parent.AsTaggedTemplateExpression(), 0, sourceFile)
                : null;
        }
        else if (isTemplateHead(node) && parent.Parent.Kind == Kind.TaggedTemplateExpression)
        {
            int argumentIndex = isInsideTemplateLiteral(node, position, sourceFile) ? 0 : 1;
            return getArgumentListInfoForTemplate(parent.Parent.AsTaggedTemplateExpression(), argumentIndex, sourceFile);
        }
        else if (IsTemplateSpan(parent) && isTaggedTemplateExpression(parent.Parent.Parent))
        {
            var templateSpan = parent;
            var tagExpression = parent.Parent.Parent;

            // If we're just after a template tail, don't show signature help.
            if (isTemplateTail(node) && !isInsideTemplateLiteral(node, position, sourceFile))
            {
                return null;
            }

            int spanIndex = IndexOfNode(templateSpan.Parent.AsTemplateExpression().TemplateSpans.Nodes, templateSpan);
            int argumentIndex = getArgumentIndexForTemplatePiece(spanIndex, node, position, sourceFile);

            return getArgumentListInfoForTemplate(tagExpression.AsTaggedTemplateExpression(), argumentIndex, sourceFile);
        }
        else if (IsJsxOpeningLikeElement(parent))
        {
            // Provide a signature help for JSX opening element or JSX self-closing element.
            // This is not guarantee that JSX tag-name is resolved into stateless function component. (that is done in "getSignatureHelpItems")
            // i.e
            //      export function MainButton(props: ButtonProps, context: any): JSX.Element { ... }
            //      <MainButton /*signatureHelp*/
            int attributeSpanStart = parent.Attributes().Loc.Pos;
            int attributeSpanEnd = ScannerUtil.SkipTrivia(sourceFile.Text(), parent.Attributes().End());
            return new argumentListInfo
            {
                isTypeParameterList = false,
                invocation = new callInvocation(parent),
                // UTF16: Go gives the length as the end, so this span depends on byte offsets, too.
                argumentsSpan = new TextRange(attributeSpanStart, attributeSpanEnd - attributeSpanStart),
                argumentIndex = 0,
                argumentCount = 1,
            };
        }
        else if (getPossibleTypeArgumentsInfo(node, sourceFile) is { } typeArgInfo)
        {
            return new argumentListInfo
            {
                isTypeParameterList = true,
                invocation = new typeArgsInvocation(typeArgInfo.called),
                argumentsSpan = new TextRange(typeArgInfo.called.Pos(), node.End()),
                argumentIndex = typeArgInfo.nTypeArguments,
                argumentCount = typeArgInfo.nTypeArguments + 1,
            };
        }
        return null;
    }

    /// <summary>
    /// spanIndex is either the index for a given template span.
    /// This does not give appropriate results for a NoSubstitutionTemplateLiteral
    /// </summary>
    internal static int getArgumentIndexForTemplatePiece(int spanIndex, Node node, int position, SourceFile sourceFile)
    {
        // Because the TemplateStringsArray is the first argument, we have to offset each substitution expression by 1.
        // There are three cases we can encounter:
        //      1. We are precisely in the template literal (argIndex = 0).
        //      2. We are in or to the right of the substitution expression (argIndex = spanIndex + 1).
        //      3. We are directly to the right of the template literal, but because we look for the token on the left,
        //          not enough to put us in the substitution expression; we should consider ourselves part of
        //          the *next* span's expression by offsetting the index (argIndex = (spanIndex + 1) + 1).
        //
        // Example: f  `# abcd $#{#  1 + 1#  }# efghi ${ #"#hello"#  }  #  `
        //              ^       ^ ^       ^   ^          ^ ^      ^     ^
        // Case:        1       1 3       2   1          3 2      2     1
        Debug.Assert(position >= node.Pos(), "Assumed 'position' could not occur before node.");
        if (IsTemplateLiteralToken(node))
        {
            return isInsideTemplateLiteral(node, position, sourceFile) ? 0 : spanIndex + 2;
        }
        return spanIndex + 1;
    }

    internal static Node getAdjustedNode(Node node) =>
        node.Kind is Kind.OpenParenToken or Kind.CommaToken ? node : FindAncestor(node.Parent, IsParameterDeclaration);

    internal readonly record struct contextualSignatureLocationInfo(Type contextualType, int argumentIndex, int argumentCount, TextRange argumentsSpan);

    internal static int getSpreadElementCount(SpreadElement node, Checker c)
    {
        var spreadType = c.GetTypeAtLocation(node.Expression);
        return CheckerUtil.IsTupleType(spreadType) && spreadType.Target().AsTupleType() is { } tupleType
            ? getRequiredTupleElementCount(tupleType)
            : 0;
    }

    internal static int getRequiredTupleElementCount(TupleType tupleType)
    {
        int fixedLength = tupleType.FixedLength();
        var elementInfos = tupleType.ElementInfos();
        for (int i = 0; i < fixedLength; i++)
        {
            if ((elementInfos[i].TupleElementFlags() & ElementFlags.Required) == 0)
            {
                return i;
            }
        }
        return fixedLength;
    }

    internal static int getArgumentIndex(Node node, NodeList arguments, SourceFile sourceFile, Checker c) =>
        getArgumentIndexOrCount(getTokenFromNodeList(arguments, node.Parent, sourceFile), node, c);

    internal static int getArgumentCount(Node node, NodeList arguments, SourceFile sourceFile, Checker c) =>
        getArgumentIndexOrCount(getTokenFromNodeList(arguments, node.Parent, sourceFile), null, c);

    internal static int getArgumentIndexOrCount(List<Node> arguments, Node node, Checker c)
    {
        int argumentIndex = 0;
        bool skipComma = false;
        foreach (var arg in arguments)
        {
            if (node != null && arg == node)
            {
                if (!skipComma && arg.Kind == Kind.CommaToken)
                {
                    argumentIndex++;
                }
                return argumentIndex;
            }
            if (IsSpreadElement(arg))
            {
                argumentIndex += getSpreadElementCount(arg.AsSpreadElement(), c);
                skipComma = true;
                continue;
            }
            if (arg.Kind != Kind.CommaToken)
            {
                argumentIndex++;
                skipComma = true;
                continue;
            }
            if (skipComma)
            {
                skipComma = false;
                continue;
            }
            argumentIndex++;
        }
        if (node != null)
        {
            return argumentIndex;
        }
        // The argument count for a list is normally the number of non-comma children it has.
        // For example, if you have "Foo(a,b)" then there will be three children of the arg
        // list 'a' '<comma>' 'b'. So, in this case the arg count will be 2. However, there
        // is a small subtlety. If you have "Foo(a,)", then the child list will just have
        // 'a' '<comma>'. So, in the case where the last child is a comma, we increase the
        // arg count by one to compensate.
        return arguments is [.., { Kind: Kind.CommaToken }] ? argumentIndex + 1 : argumentIndex;
    }

    internal readonly record struct argumentOrParameterListInfo(NodeList list, int argumentIndex, int argumentCount, TextRange argumentsSpan);

    internal static argumentOrParameterListInfo? getArgumentOrParameterListInfo(Node node, SourceFile sourceFile, Checker c)
    {
        if (getArgumentOrParameterListAndIndex(node, sourceFile, c) is not var (list, argumentIndex))
        {
            return null;
        }
        int argumentCount = getArgumentCount(node, list, sourceFile, c);
        var argumentsSpan = getApplicableSpanForArguments(list, node, sourceFile);
        return new argumentOrParameterListInfo(list, argumentIndex, argumentCount, argumentsSpan);
    }

    internal static TextRange getApplicableSpanForArguments(NodeList argumentList, Node node, SourceFile sourceFile)
    {
        // We use full start and skip trivia on the end because we want to include trivia on
        // both sides. For example,
        //
        //    foo(   /*comment */     a, b, c      /*comment*/     )
        //        |                                               |
        //
        // The applicable span is from the first bar to the second bar (inclusive,
        // but not including parentheses).
        if (argumentList == null && node != null)
        {
            // If the user has just opened a list, and there are no arguments.
            // For example, foo(    )
            //                  |  |
            // The span should include positions inside the parentheses.
            int spanStart = node.End();
            int spanEnd = ScannerUtil.SkipTrivia(sourceFile.Text(), node.End());
            return new TextRange(spanStart, ensureMinimumSpanSize(spanStart, spanEnd));
        }
        int applicableSpanStart = argumentList.Pos();
        int applicableSpanEnd = ScannerUtil.SkipTrivia(sourceFile.Text(), argumentList.End());

        // If the argument list is empty (Pos == End), extend the span to include at least
        // one position. This handles foo(|) where the cursor is right after the opening paren.
        return new TextRange(applicableSpanStart, ensureMinimumSpanSize(applicableSpanStart, applicableSpanEnd));
    }

    /// <summary>
    /// ensureMinimumSpanSize ensures that a span includes at least one position.
    /// TextRange.Contains uses a half-open interval, so an empty span would not contain
    /// the cursor immediately after typing an opening paren in a call like foo(bar(|)).
    /// </summary>
    internal static int ensureMinimumSpanSize(int start, int end) => end <= start ? start + 1 : end;

    internal static (NodeList list, int argumentIndex)? getArgumentOrParameterListAndIndex(Node node, SourceFile sourceFile, Checker c)
    {
        if (node.Kind is Kind.LessThanToken or Kind.OpenParenToken)
        {
            // Find the list that starts right *after* the < or ( token.
            // If the user has just opened a list, consider this item 0.
            return (getChildListThatStartsWithOpenerToken(node.Parent, node), 0);
        }

        // findListItemInfo can return undefined if we are not in parent's argument list
        // or type argument list. This includes cases where the cursor is:
        //   - To the right of the closing parenthesis, non-substitution template, or template tail.
        //   - Between the type arguments and the arguments (greater than token)
        //   - On the target of the call (parent.func)
        //   - On the 'new' keyword in a 'new' expression
        var list = findContainingList(node, sourceFile);
        if (list == null)
        {
            return null;
        }
        // Find the index of the argument that contains the node.
        return (list, getArgumentIndex(node, list, sourceFile, c));
    }

    internal static NodeList getChildListThatStartsWithOpenerToken(Node parent, Node openerToken)
    {
        if (!IsCallOrNewExpression(parent))
        {
            return null;
        }
        return openerToken.Kind == Kind.LessThanToken
            ? parent.TypeArgumentList()
            : parent.ArgumentList();
    }

    internal static argumentListInfo tryGetParameterInfo(Node startingToken, SourceFile sourceFile, Checker c)
    {
        var node = getAdjustedNode(startingToken);
        if (node == null || getContextualSignatureLocationInfo(node, sourceFile, c) is not { } info)
        {
            return null;
        }

        // for optional function condition
        var nonNullableContextualType = c.GetNonNullableType(info.contextualType);
        if (nonNullableContextualType?.Symbol() is not { } symbol
            || c.GetSignaturesOfType(nonNullableContextualType, SignatureKind.Call) is not [.., var signature])
        {
            return null;
        }

        return new argumentListInfo
        {
            isTypeParameterList = false,
            invocation = new contextualInvocation(signature, startingToken, chooseBetterSymbol(symbol)),
            argumentsSpan = info.argumentsSpan,
            argumentIndex = info.argumentIndex,
            argumentCount = info.argumentCount,
        };
    }

    internal static Symbol chooseBetterSymbol(Symbol s)
    {
        if (s.Name() == InternalSymbolNameType)
        {
            foreach (var d in s.Declarations() ?? [])
            {
                if (IsFunctionTypeNode(d) && CanHaveSymbol(d.Parent))
                {
                    return d.Parent.Symbol();
                }
            }
        }
        return s;
    }

    internal static contextualSignatureLocationInfo? getContextualSignatureLocationInfo(Node node, SourceFile sourceFile, Checker c)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.ParenthesizedExpression:
            case Kind.MethodDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            {
                if (getArgumentOrParameterListInfo(node, sourceFile, c) is not { } info)
                {
                    return null;
                }
                var contextualType = IsMethodDeclaration(parent)
                    ? c.GetContextualTypeForObjectLiteralElement(parent, ContextFlags.None)
                    : c.GetContextualType(parent, ContextFlags.None);
                return contextualType != null
                    ? new contextualSignatureLocationInfo(contextualType, info.argumentIndex, info.argumentCount, info.argumentsSpan)
                    : null;
            }
            case Kind.BinaryExpression:
            {
                var highestBinary = getHighestBinary(parent);
                var contextualType = c.GetContextualType(highestBinary, ContextFlags.None);
                return node.Kind != Kind.OpenParenToken && contextualType != null
                    ? new contextualSignatureLocationInfo(
                        contextualType,
                        argumentIndex: countBinaryExpressionParameters(parent) - 1,
                        argumentCount: countBinaryExpressionParameters(highestBinary),
                        argumentsSpan: new TextRange(parent.Pos(), parent.End()))
                    : null;
            }
        }
        return null;
    }

    internal static Node getHighestBinary(Node b)
    {
        while (IsBinaryExpression(b.Parent))
        {
            b = b.Parent;
        }
        return b;
    }

    internal static int countBinaryExpressionParameters(Node b)
    {
        int count = 2;
        for (var left = b.AsBinaryExpression().Left; IsBinaryExpression(left); left = left.AsBinaryExpression().Left)
        {
            count++;
        }
        return count;
    }

    internal static List<Node> getTokenFromNodeList(NodeList nodeList, Node nodeListParent, SourceFile sourceFile)
    {
        var tokens = new List<Node>();
        if (nodeList == null || nodeListParent == null)
        {
            return tokens;
        }
        int left = nodeList.Pos();
        int nodeListIndex = 0;
        while (left < nodeList.End())
        {
            if (nodeList.Nodes.Length > nodeListIndex && left == nodeList.Nodes[nodeListIndex].Pos())
            {
                tokens.Add(nodeList.Nodes[nodeListIndex]);
                left = nodeList.Nodes[nodeListIndex].End();
                nodeListIndex++;
            }
            else
            {
                var scanner = ScannerUtil.GetScannerForSourceFile(sourceFile, left);
                int tokenEnd = scanner.TokenEnd();
                tokens.Add(sourceFile.GetOrCreateToken(scanner.Token(), scanner.TokenFullStart(), tokenEnd, nodeListParent, scanner.TokenFlags()));
                left = tokenEnd;
            }
        }
        return tokens;
    }

    internal static argumentListInfo getArgumentListInfoForTemplate(TaggedTemplateExpression tagExpression, int argumentIndex, SourceFile sourceFile)
    {
        // argumentCount is either 1 or (numSpans + 1) to account for the template strings array argument.
        int argumentCount = 1;
        if (!isNoSubstitutionTemplateLiteral(tagExpression.Template))
        {
            argumentCount = tagExpression.Template.AsTemplateExpression().TemplateSpans.Nodes.Length + 1;
        }
        if (argumentIndex != 0)
        {
            Debug.Assert(argumentIndex < argumentCount);
        }
        return new argumentListInfo
        {
            isTypeParameterList = false,
            invocation = new callInvocation(tagExpression),
            argumentIndex = argumentIndex,
            argumentCount = argumentCount,
            argumentsSpan = getApplicableRangeForTaggedTemplate(tagExpression, sourceFile),
        };
    }

    internal static TextRange getApplicableRangeForTaggedTemplate(TaggedTemplateExpression taggedTemplate, SourceFile sourceFile)
    {
        var template = taggedTemplate.Template;
        int applicableSpanStart = ScannerUtil.GetTokenPosOfNode(template, sourceFile, false);
        int applicableSpanEnd = template.End();

        // We need to adjust the end position for the case where the template does not have a tail.
        // Otherwise, we will not show signature help past the expression.
        // For example,
        //
        //      ` ${ 1 + 1 foo(10)
        //       |       |
        // This is because a Missing node has no width. However, what we actually want is to include trivia
        // leading up to the next token in case the user is about to type in a TemplateMiddle or TemplateTail.
        if (template.Kind == Kind.TemplateExpression)
        {
            var literal = template.AsTemplateExpression().TemplateSpans.Nodes[^1].AsTemplateSpan().Literal;
            if (literal.End() - literal.Pos() == 0)
            {
                applicableSpanEnd = ScannerUtil.SkipTrivia(sourceFile.Text(), applicableSpanEnd);
            }
        }

        // UTF16: Go gives the length as the end, so this span depends on byte offsets, too.
        return new TextRange(applicableSpanStart, applicableSpanEnd - applicableSpanStart);
    }
}
