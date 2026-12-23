// Ported from TypeScript v7.1.2: tsc/internal/ls/codeactions_missingmemberfixer.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.Change;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;
using Flags = TsSharp.NodeBuilding.Flags;
using InternalFlags = TsSharp.NodeBuilding.InternalFlags;
using Kind = TsSharp.Ast.Kind;
using NodeFactory = TsSharp.Ast.NodeFactory;
using Program = TsSharp.Compiling.Program;
using Type = TsSharp.Checking.Type;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.LanguageServices;

[Flags]
internal enum preserveOptionalFlags
{
    None,
    Method = 1 << 0,
    Property = 1 << 1,
    All = Method | Property,
}

internal sealed class missingMemberFixer(
    Tracker changeTracker,
    Program program,
    Checker typeChecker,
    UserPreferences preferences,
    ImportAdder importAdder,
    Locale locale)
{
    private readonly NodeFactory factory = changeTracker.NodeFactory;

    private (NodeBuilder nodeBuilder, Dictionary<Node, Symbol> idToSymbol) createNodeBuilder()
    {
        var idToSymbol = new Dictionary<Node, Symbol>();
        return (CheckerUtil.NewNodeBuilderEx(typeChecker, changeTracker.EmitContext, idToSymbol), idToSymbol);
    }

    public List<Node> createMemberFromSymbol(Symbol symbol, Node enclosingDeclaration, SourceFile sourceFile, Node body, preserveOptionalFlags preserveOptional, bool @abstract)
    {
        ReadOnlySpan<Node> declarations = symbol.Declarations();
        var declaration = declarations.IsEmpty ? null : declarations[0];

        var quotePreference = LsUtilities.GetQuotePreference(sourceFile, preferences);
        bool ambient = (enclosingDeclaration.Flags & NodeFlags.Ambient) != 0;
        bool signatureOnly = ambient || @abstract;
        bool optional = (symbol.Flags() & SymbolFlags.Optional) != 0;
        var kind = declaration?.Kind ?? Kind.PropertySignature;
        var declarationName = LanguageServiceUtil.createDeclarationName(factory, typeChecker, symbol, declaration, quotePreference);
        var modifiers = createModifiers(symbol, declaration);

        var flags = Flags.NoTruncation;
        if (quotePreference == QuotePreference.Single)
        {
            flags |= Flags.UseSingleQuotesForStringLiteralType;
        }

        var t = typeChecker.GetWidenedType(typeChecker.GetTypeOfSymbolAtLocation(symbol, enclosingDeclaration));
        List<Node> nodes = [];

        switch (kind)
        {
            case Kind.PropertySignature:
            case Kind.PropertyDeclaration:
            {
                var (nodeBuilder, idToSymbol) = createNodeBuilder();
                var typeNode = createTypeNode(t, enclosingDeclaration, flags, nodeBuilder, idToSymbol);
                var questionToken = optional && (preserveOptional & preserveOptionalFlags.Property) != 0 ? factory.NewToken(Kind.QuestionToken) : null;
                nodes.Add(factory.NewPropertyDeclaration(modifiers, LanguageServiceUtil.createPropertyName(factory, declarationName, quotePreference), questionToken, typeNode, null /*initializer*/));
                break;
            }

            case Kind.GetAccessor:
            case Kind.SetAccessor:
            {
                var (nodeBuilder, idToSymbol) = createNodeBuilder();
                var accessors = GetAllAccessorDeclarations(declarations, declaration);
                foreach (var accessor in (ReadOnlySpan<Node>)[accessors.FirstAccessor, accessors.SecondAccessor])
                {
                    if (accessor == null)
                    {
                        continue;
                    }
                    if (IsGetAccessorDeclaration(accessor))
                    {
                        nodes.Add(factory.NewGetAccessorDeclaration(
                            modifiers, LanguageServiceUtil.createPropertyName(factory, declarationName, quotePreference),
                            null /*typeParameters*/, null /*parameters*/, createTypeNode(t, enclosingDeclaration, flags, nodeBuilder, idToSymbol), null /*fullSignature*/, createBody(body, quotePreference, signatureOnly)));
                    }

                    if (IsSetAccessorDeclaration(accessor))
                    {
                        var parameter = CheckerUtil.GetSetAccessorValueParameter(accessor) ?? throw new InvalidOperationException("Expected set accessor to have a parameter.");
                        nodes.Add(factory.NewSetAccessorDeclaration(
                            modifiers, LanguageServiceUtil.createPropertyName(factory, declarationName, quotePreference),
                            null /*typeParameters*/, LanguageServiceUtil.createDummyParameters(factory, 1, [parameter.Name().Text()], [createTypeNode(t, enclosingDeclaration, flags, nodeBuilder, idToSymbol)], 1, IsInJSFile(enclosingDeclaration)),
                            null /*type*/, null /*fullSignature*/, createBody(body, quotePreference, signatureOnly)));
                    }
                }
                break;
            }

            case Kind.MethodSignature:
            case Kind.MethodDeclaration:
            {
                var signatures = getCallSignatures(t);
                bool preserveOptionalMethod = optional && (preserveOptional & preserveOptionalFlags.Method) != 0;
                if (signatures.Length == 0)
                {
                    break;
                }

                if (declarations.Length == 1)
                {
                    add(createSignatureDeclarationFromSignature(signatures[0], Kind.MethodDeclaration, sourceFile, enclosingDeclaration, createBody(body, quotePreference, signatureOnly), modifiers, declarationName, preserveOptionalMethod));
                    break;
                }

                foreach (var signature in signatures)
                {
                    if (signature.Declaration() != null && (signature.Declaration().Flags & NodeFlags.Ambient) != 0)
                    {
                        continue;
                    }
                    add(createSignatureDeclarationFromSignature(signature, Kind.MethodDeclaration, sourceFile, enclosingDeclaration, null /*body*/, modifiers, declarationName, preserveOptionalMethod));
                }

                if (signatureOnly)
                {
                    break;
                }

                if (declarations.Length > signatures.Length)
                {
                    var signature = typeChecker.GetSignatureFromDeclaration(declarations[^1]);
                    add(createSignatureDeclarationFromSignature(signature, Kind.MethodDeclaration, sourceFile, enclosingDeclaration, createBody(body, quotePreference, false /*signatureOnly*/), modifiers, declarationName, preserveOptionalMethod));
                }
                else
                {
                    add(createSignatureDeclarationFromSignatures(signatures, declarationName, preserveOptionalMethod, modifiers, quotePreference, body, enclosingDeclaration));
                }
                break;
            }
        }
        return nodes;

        void add(Node method)
        {
            if (method != null)
            {
                nodes.Add(method);
            }
        }
    }

    private Signature[] getCallSignatures(Type t)
    {
        if (!t.IsUnion())
        {
            return typeChecker.GetCallSignatures(t) ?? [];
        }
        List<Signature> signatures = [];
        foreach (var type in t.Types())
        {
            signatures.AddRange(typeChecker.GetCallSignatures(type) ?? []);
        }
        return signatures.ToArray();
    }

    private Node createTypeNode(Type t, Node enclosingDeclaration, Flags flags, NodeBuilder nodeBuilder, Dictionary<Node, Symbol> idToSymbol) =>
        importTypeNode(nodeBuilder.TypeToTypeNode(t, enclosingDeclaration, flags, InternalFlags.None, null /*tracker*/), idToSymbol);

    private ModifierList createModifiers(Symbol symbol, Node declaration)
    {
        var modifierFlags = ModifierFlags.None;
        if (declaration != null)
        {
            var effective = CheckerUtil.GetDeclarationModifierFlagsFromSymbol(symbol);
            modifierFlags = effective & ModifierFlags.Static;
            if ((effective & ModifierFlags.Public) != 0)
            {
                modifierFlags |= ModifierFlags.Public;
            }
            else if ((effective & ModifierFlags.Protected) != 0)
            {
                modifierFlags |= ModifierFlags.Protected;
            }
            if (IsAutoAccessorPropertyDeclaration(declaration))
            {
                modifierFlags |= ModifierFlags.Accessor;
            }
        }
        if (shouldAddOverrideKeyword(declaration))
        {
            modifierFlags |= ModifierFlags.Override;
        }
        return modifierFlags == ModifierFlags.None ? null : factory.NewModifierList(CreateModifiersFromModifierFlags(modifierFlags, factory.NewModifier));
    }

    private bool shouldAddOverrideKeyword(Node declaration) =>
        declaration != null && program.Options().NoImplicitOverride.IsTrue() && HasAbstractModifier(declaration);

    private Node createSignatureDeclarationFromSignature(
        Signature signature,
        Kind kind,
        SourceFile sourceFile,
        Node enclosingDeclaration,
        Node body,
        ModifierList modifiers,
        Node name,
        bool optional)
    {
        var quotePreference = LsUtilities.GetQuotePreference(sourceFile, preferences);
        var flags = Flags.NoTruncation | Flags.SuppressAnyReturnType | Flags.AllowEmptyTuple;
        if (quotePreference == QuotePreference.Single)
        {
            flags |= Flags.UseSingleQuotesForStringLiteralType;
        }

        var (nodeBuilder, idToSymbol) = createNodeBuilder();
        var signatureDeclaration = nodeBuilder.SignatureToSignatureDeclaration(signature, kind, enclosingDeclaration, flags, InternalFlags.AllowUnresolvedNames, null /*tracker*/);
        if (signatureDeclaration == null)
        {
            return null;
        }

        bool isJS = IsInJSFile(enclosingDeclaration);
        var parameters = signatureDeclaration.ParameterList();
        var typeParameters = isJS ? null : signatureDeclaration.TypeParameterList();
        var typeNode = isJS ? null : signatureDeclaration.Type();

        if (typeParameters != null && typeParameters.Nodes.Length > 0)
        {
            var nodes = new List<Node>(typeParameters.Nodes.Length);
            foreach (var tp in typeParameters.Nodes)
            {
                if (tp == null)
                {
                    continue;
                }

                if (IsTypeParameterDeclaration(tp))
                {
                    var typeParameter = tp.AsTypeParameterDeclaration();
                    nodes.Add(factory.UpdateTypeParameterDeclaration(
                        typeParameter,
                        typeParameter.Modifiers(),
                        typeParameter.Name(),
                        importTypeNode(typeParameter.Constraint, idToSymbol),
                        typeParameter.Expression,
                        importTypeNode(typeParameter.DefaultType, idToSymbol)));
                }
                else
                {
                    nodes.Add(tp);
                }
            }
            typeParameters = factory.NewNodeList(nodes.ToArray());
        }

        if (parameters != null)
        {
            var nodes = new List<Node>(parameters.Nodes.Length);
            foreach (var p in parameters.Nodes)
            {
                if (p == null)
                {
                    continue;
                }

                var parameter = p.AsParameterDeclaration();
                nodes.Add(factory.UpdateParameterDeclaration(
                    parameter,
                    parameter.Modifiers(),
                    parameter.DotDotDotToken,
                    parameter.Name(),
                    isJS ? null : parameter.QuestionToken,
                    importTypeNode(parameter.Type, idToSymbol),
                    parameter.Initializer));
            }
            parameters = factory.NewNodeList(nodes.ToArray());
        }

        typeNode = importTypeNode(typeNode, idToSymbol);

        var questionToken = optional ? factory.NewToken(Kind.QuestionToken) : null;

        switch (kind)
        {
            case Kind.FunctionExpression:
            {
                var fn = signatureDeclaration.AsFunctionExpression();
                return factory.UpdateFunctionExpression(fn, modifiers, fn.AsteriskToken, name != null && IsIdentifier(name) ? name : null, typeParameters, parameters, typeNode, fn.FullSignature, body ?? fn.Body);
            }

            case Kind.ArrowFunction:
            {
                var fn = signatureDeclaration.AsArrowFunction();
                return factory.UpdateArrowFunction(fn, modifiers, typeParameters, parameters, typeNode, fn.FullSignature, fn.EqualsGreaterThanToken, body ?? fn.Body);
            }

            case Kind.MethodDeclaration:
            {
                var method = signatureDeclaration.AsMethodDeclaration();
                return factory.UpdateMethodDeclaration(method, modifiers, method.AsteriskToken, createMethodName(name, quotePreference), questionToken, typeParameters, parameters, typeNode, method.FullSignature, body);
            }

            case Kind.FunctionDeclaration:
            {
                var fn = signatureDeclaration.AsFunctionDeclaration();
                return factory.UpdateFunctionDeclaration(fn, modifiers, fn.AsteriskToken, name != null && IsIdentifier(name) ? name : null, typeParameters, parameters, typeNode, fn.FullSignature, body ?? fn.Body);
            }
        }

        return null;
    }

    // DIVERGENCE: Go passes a missing name to createPropertyName, too, because it evaluates both results, and would crash there.
    private Node createMethodName(Node name, QuotePreference quotePreference) =>
        name == null ? factory.NewIdentifier("") : LanguageServiceUtil.createPropertyName(factory, name, quotePreference);

    private Node createSignatureDeclarationFromSignatures(
        Signature[] signatures,
        Node name,
        bool optional,
        ModifierList modifiers,
        QuotePreference quotePreference,
        Node body,
        Node enclosingDeclaration)
    {
        if (signatures.Length == 0)
        {
            return null;
        }

        var (nodeBuilder, idToSymbol) = createNodeBuilder();
        var maxArgsSignature = signatures[0];
        int minArgumentCount = signatures[0].MinArgumentCount();

        bool hasRestParameter = false;
        foreach (var signature in signatures)
        {
            minArgumentCount = Math.Min(minArgumentCount, signature.MinArgumentCount());
            if (signature.HasRestParameter())
            {
                hasRestParameter = true;
            }
            if (parametersOf(signature).Length >= parametersOf(maxArgsSignature).Length && (!signature.HasRestParameter() || maxArgsSignature.HasRestParameter()))
            {
                maxArgsSignature = signature;
            }
        }

        int maxNonRestArgs = parametersOf(maxArgsSignature).Length - (maxArgsSignature.HasRestParameter() ? 1 : 0);
        List<string> parameterNames = [];
        foreach (var symbol in parametersOf(maxArgsSignature))
        {
            parameterNames.Add(symbol.Name());
        }
        var parameters = LanguageServiceUtil.createDummyParameters(factory, maxNonRestArgs, parameterNames, [] /*types*/, minArgumentCount, IsInJSFile(enclosingDeclaration));

        if (hasRestParameter)
        {
            string restParameterName = "rest";
            if (maxNonRestArgs < parameterNames.Count && parameterNames[maxNonRestArgs] != "")
            {
                restParameterName = parameterNames[maxNonRestArgs];
            }

            var questionToken = maxNonRestArgs >= minArgumentCount ? factory.NewToken(Kind.QuestionToken) : null;

            parameters.Nodes = [.. parameters.Nodes, factory.NewParameterDeclaration(
                null /*modifiers*/, factory.NewToken(Kind.DotDotDotToken),
                factory.NewIdentifier(restParameterName), questionToken,
                factory.NewArrayTypeNode(factory.NewKeywordTypeNode(Kind.UnknownKeyword)), null /*initializer*/)];
        }

        return factory.NewMethodDeclaration(
            modifiers, null /*asteriskToken*/, createMethodName(name, quotePreference), optional ? factory.NewToken(Kind.QuestionToken) : null,
            null /*typeParameters*/, parameters, getReturnTypeFromSignatures(signatures, enclosingDeclaration, nodeBuilder, idToSymbol),
            null /*fullSignature*/, createBody(body, quotePreference, false /*signatureOnly*/));

        static Symbol[] parametersOf(Signature signature) => signature.Parameters() ?? [];
    }

    private Node getReturnTypeFromSignatures(Signature[] signatures, Node enclosingDeclaration, NodeBuilder nodeBuilder, Dictionary<Node, Symbol> idToSymbol)
    {
        var returnTypes = Array.ConvertAll(signatures, typeChecker.GetReturnTypeOfSignature);
        var unionType = typeChecker.GetUnionType(returnTypes);
        return importTypeNode(nodeBuilder.TypeToTypeNode(unionType, enclosingDeclaration, Flags.NoTruncation, InternalFlags.AllowUnresolvedNames, null /*typeArguments*/), idToSymbol);
    }

    private Node importTypeNode(Node typeNode, Dictionary<Node, Symbol> idToSymbol)
    {
        if (typeNode == null || importAdder == null)
        {
            return typeNode;
        }

        var (importedTypeNode, symbols) = AutoImportUtil.TryGetAutoImportableReferenceFromTypeNode(typeNode, idToSymbol);
        if (importedTypeNode != null)
        {
            foreach (var symbol in symbols)
            {
                addImport(symbol);
            }
            return importedTypeNode;
        }

        // DIVERGENCE: Go goes through this map in random order, here it is the order in which the node builder met the names.
        // The import adder sorts what it adds, so the order can only decide between two symbols of one name.
        var seen = new HashSet<Symbol>();
        foreach (var symbol in idToSymbol.Values)
        {
            if (symbol != null && seen.Add(symbol))
            {
                addImport(symbol);
            }
        }
        return typeNode;

        void addImport(Symbol symbol)
        {
            var exportSymbol = getExportedSymbol(symbol);
            if (exportSymbol != null)
            {
                importAdder.AddImportFromExportedSymbol(exportSymbol, true /*isValidTypeOnlyUseSite*/);
            }
        }
    }

    private Symbol getExportedSymbol(Symbol symbol)
    {
        symbol = typeChecker.GetExportSymbolOfSymbol(symbol);
        return symbol?.Parent() == null ? null : symbol;
    }

    public Node createIndexSignatureDeclarationFromType(Node classDeclaration, Type implementedType, Type keyType)
    {
        var indexInfo = typeChecker.GetIndexInfoOfType(implementedType, keyType);
        if (indexInfo == null)
        {
            return null;
        }

        var builder = CheckerUtil.NewNodeBuilder(typeChecker, changeTracker.EmitContext);
        return builder.IndexInfoToIndexSignatureDeclaration(indexInfo, classDeclaration, Flags.None, InternalFlags.None, null);
    }

    private Node createBody(Node body, QuotePreference quotePreference, bool signatureOnly)
    {
        if (signatureOnly)
        {
            return null;
        }
        return body == null ? createStubbedMethodBody(quotePreference) : factory.DeepCloneNode(body);
    }

    private Node createStubbedMethodBody(QuotePreference quotePreference) =>
        factory.NewBlock(factory.NewNodeList(
        [
            factory.NewThrowStatement(
                factory.NewNewExpression(
                    factory.NewIdentifier("Error"), null /*typeArguments*/, factory.NewNodeList(
                    [
                        factory.NewStringLiteral(Diagnostics.Method_not_implemented.Localize(locale), quotePreference == QuotePreference.Single ? TokenFlags.SingleQuote : TokenFlags.None),
                    ]))),
        ]), true /*multiLine*/);
}

public static partial class LanguageServiceUtil
{
    internal static NodeList createDummyParameters(NodeFactory factory, int argCount, List<string> names, Node[] types, int minArgumentCount, bool inJS)
    {
        var parameters = new Node[argCount];
        var parameterNameCounts = new Dictionary<string, int>();

        for (int i = 0; i < argCount; i++)
        {
            string parameterName = i < names.Count && names[i] != "" ? names[i] : "arg" + i.ToString(CultureInfo.InvariantCulture);

            parameterNameCounts.TryGetValue(parameterName, out int count);
            parameterNameCounts[parameterName] = count + 1;

            if (count > 0)
            {
                parameterName += count.ToString(CultureInfo.InvariantCulture);
            }

            var questionToken = i >= minArgumentCount ? factory.NewToken(Kind.QuestionToken) : null;

            var typeNode = inJS ? null
                : i < types.Length && types[i] != null ? types[i]
                : factory.NewKeywordTypeNode(Kind.UnknownKeyword);
            parameters[i] = factory.NewParameterDeclaration(null /*modifiers*/, null /*dotDotDotToken*/, factory.NewIdentifier(parameterName), questionToken, typeNode, null /*initializer*/);
        }
        return factory.NewNodeList(parameters);
    }

    internal static Node createDeclarationName(NodeFactory factory, Checker typeChecker, Symbol symbol, Node declaration, QuotePreference quotePreference)
    {
        if ((symbol.CheckFlags() & CheckFlags.Mapped) != 0)
        {
            var nameType = typeChecker.GetNameTypeOfSymbol(symbol);
            if (nameType != null && (nameType.Flags() & TypeFlags.NumberLiteral) != 0)
            {
                // Numeric keys keep numeric syntax; a negative key needs a computed name, as in [-1].
                string name = CheckerUtil.GetPropertyNameFromType(nameType);
                return name.StartsWith('-')
                    ? factory.NewComputedPropertyName(factory.NewPrefixUnaryExpression(Kind.MinusToken, factory.NewNumericLiteral(name[1..], TokenFlags.None)))
                    : factory.NewNumericLiteral(name, TokenFlags.None);
            }
            if (nameType != null && CheckerUtil.IsTypeUsableAsPropertyName(nameType))
            {
                return createPropertyNameFromText(factory, CheckerUtil.GetPropertyNameFromType(nameType), quotePreference);
            }
        }
        return declaration?.Name() is { } declared ? declared.Clone(factory) : createPropertyNameFromText(factory, symbol.Name(), quotePreference);
    }

    private static Node createPropertyNameFromText(NodeFactory factory, string name, QuotePreference quotePreference) =>
        ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard)
            ? factory.NewIdentifier(name)
            : factory.NewStringLiteral(name, quotePreference == QuotePreference.Single ? TokenFlags.SingleQuote : TokenFlags.None);

    internal static Node createPropertyName(NodeFactory factory, Node node, QuotePreference quotePreference) =>
        IsIdentifier(node) && node.Text() == "constructor"
            ? factory.NewComputedPropertyName(factory.NewStringLiteral(node.Text(), quotePreference == QuotePreference.Single ? TokenFlags.SingleQuote : TokenFlags.None))
            : factory.DeepCloneNode(node);
}
