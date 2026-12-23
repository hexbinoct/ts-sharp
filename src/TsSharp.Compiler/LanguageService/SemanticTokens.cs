// Ported from TypeScript v7.1.2: tsc/internal/ls/semantictokens.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;
using SignatureKind = TsSharp.Checking.SignatureKind;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

/// <summary>In the order of <see cref="LanguageServiceUtil.tokenTypes"/>.</summary>
internal enum tokenType
{
    None = -1,
    Namespace,
    Class,
    Enum,
    Interface,
    Struct,
    TypeParameter,
    Type,
    Parameter,
    Variable,
    Property,
    EnumMember,
    Decorator,
    Event,
    Function,
    Method, // Previously called "member" in TypeScript
    Macro,
    Label,
    Comment,
    String,
    Keyword,
    Number,
    Regexp,
    Operator,
}

/// <summary>In the order of <see cref="LanguageServiceUtil.tokenModifiers"/>.</summary>
[Flags]
internal enum tokenModifier
{
    None = 0,
    Declaration = 1 << 0,
    Definition = 1 << 1,
    Readonly = 1 << 2,
    Static = 1 << 3,
    Deprecated = 1 << 4,
    Abstract = 1 << 5,
    Async = 1 << 6,
    Modification = 1 << 7,
    Documentation = 1 << 8,
    DefaultLibrary = 1 << 9,
    Local = 1 << 10,
}

internal readonly record struct semanticToken(Node node, SourceFile file, tokenType tokenType, tokenModifier tokenModifier);

/// <summary>A token and its place in the original text. Go computes the place in each comparison of the sort.</summary>
internal readonly record struct placedSemanticToken(semanticToken token, Range range, Fidelity fidelity);

public sealed partial class LanguageService
{
    public (SemanticTokensResponse, Exception) ProvideSemanticTokens(Context ctx, DocumentUri documentURI)
    {
        var (program, file) = getProgramAndFile(documentURI);

        var tokens = new List<semanticToken>();
        foreach (var projection in (ReadOnlySpan<SourceFile>)[file, .. file.SupplementalSourceFiles() ?? []])
        {
            collectSemanticTokensInRange(ctx, projection, program, projection.Pos(), projection.End(), tokens);
        }
        return (createSemanticTokens(ctx, tokens), null);
    }

    public (SemanticTokensRangeResponse, Exception) ProvideSemanticTokensRange(Context ctx, DocumentUri documentURI, Range rng)
    {
        var (program, file) = getProgramAndFile(documentURI);

        var tokens = new List<semanticToken>();
        var mappedRanges = converters.FromLSPRangeIntersectingForSourceFile(file, rng, Feature.SemanticTokens);
        foreach (var mapped in mappedRanges)
        {
            collectSemanticTokensInRange(ctx, mapped.Script, program, mapped.Span.Pos, mapped.Span.End, tokens);
        }
        if (mappedRanges.Length > 1)
        {
            var seen = new HashSet<semanticToken>();
            tokens.RemoveAll(token => !seen.Add(token));
        }
        return (createSemanticTokens(ctx, tokens), null);
    }

    private SemanticTokensOrNull createSemanticTokens(Context ctx, List<semanticToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return default;
        }

        var placed = new placedSemanticToken[tokens.Count];
        for (int i = 0; i < placed.Length; i++)
        {
            var token = tokens[i];
            int start = ScannerUtil.GetTokenPosOfNode(token.node, token.file, false);
            var (range, fidelity) = converters.ToLSPRangeForFeature(token.file, new TextRange(start, token.node.End()), Feature.SemanticTokens);
            placed[i] = new placedSemanticToken(token, range, fidelity);
        }
        GoSort.SortFunc(placed.AsSpan(), static (a, b) =>
        {
            int result = a.range.Start.Line.CompareTo(b.range.Start.Line);
            if (result != 0) return result;
            result = a.range.Start.Character.CompareTo(b.range.Start.Character);
            if (result != 0) return result;
            result = a.token.file.PathKey().CompareTo(b.token.file.PathKey());
            return result != 0 ? result : a.token.node.Pos().CompareTo(b.token.node.Pos());
        });

        // Convert to LSP format (relative encoding)
        return new SemanticTokens { Data = encodeSemanticTokens(ctx, placed) };
    }

    private static void collectSemanticTokensInRange(Context ctx, SourceFile file, Program program, int spanStart, int spanEnd, List<semanticToken> tokens)
    {
        var (c, done) = program.GetTypeCheckerForFile(ctx, file);
        try
        {
            int start = tokens.Count;
            var collector = new semanticTokenCollector(ctx, c, file, program, spanStart, spanEnd, tokens);
            collector.Visit(file);

            // Check for cancellation after collection
            if (ctx.Err() != null)
            {
                tokens.RemoveRange(start, tokens.Count - start);
            }
        }
        finally
        {
            done();
        }
    }
}

internal struct semanticTokenCollector(Context ctx, Checker c, SourceFile file, Program program, int spanStart, int spanEnd, List<semanticToken> tokens) : INodeVisitor
{
    private bool inJSXElement = false;

    public bool Visit(Node node)
    {
        // Check for cancellation
        if (ctx.Err() != null)
        {
            return false;
        }

        if (node == null || (node.Flags & NodeFlags.Reparsed) != 0 || node.Pos() >= spanEnd || node.End() <= spanStart)
        {
            return false;
        }

        bool prevInJSXElement = inJSXElement;
        if (IsJsxElement(node) || IsJsxSelfClosingElement(node))
        {
            inJSXElement = true;
        }
        else if (IsJsxExpression(node))
        {
            inJSXElement = false;
        }

        if ((IsIdentifier(node) || IsPrivateIdentifier(node)) && !inJSXElement && !isInImportClause(node) && node.Text() is not ("" or "Infinity" or "NaN"))
        {
            addTokenOf(node);
        }

        node.ForEachChild(ref this);
        inJSXElement = prevInJSXElement;
        return false;
    }

    private readonly void addTokenOf(Node node)
    {
        var symbol = c.GetSymbolAtLocation(node);
        if (symbol == null)
        {
            return;
        }
        // Resolve aliases
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            symbol = c.GetAliasedSymbol(symbol);
        }

        var type = classifySymbol(symbol, getMeaningFromLocation(node));
        if (type == tokenType.None)
        {
            return;
        }
        var modifier = tokenModifier.None;

        // Check if this is a declaration
        if (node.Parent is { } parent && (IsBindingElement(parent) || tokenFromDeclarationMapping(parent.Kind) == type) && parent.Name() == node)
        {
            modifier |= tokenModifier.Declaration;
        }

        // Property declaration in constructor: reclassify parameters as properties in property access context
        if (type == tokenType.Parameter && IsRightSideOfQualifiedNameOrPropertyAccess(node))
        {
            type = tokenType.Property;
        }

        // Type-based reclassification
        type = reclassifyByType(c, node, type);

        // Get the value declaration to check modifiers
        if (symbol.ValueDeclaration() is { } decl)
        {
            var modifiers = GetCombinedModifierFlags(decl);

            if ((modifiers & ModifierFlags.Static) != 0)
            {
                modifier |= tokenModifier.Static;
            }
            if ((modifiers & ModifierFlags.Async) != 0)
            {
                modifier |= tokenModifier.Async;
            }
            if (type is not (tokenType.Class or tokenType.Interface)
                && ((modifiers & ModifierFlags.Readonly) != 0 || (GetCombinedNodeFlags(decl) & NodeFlags.Const) != 0 || (symbol.Flags() & SymbolFlags.EnumMember) != 0))
            {
                modifier |= tokenModifier.Readonly;
            }
            if (type is tokenType.Variable or tokenType.Function && isLocalDeclaration(decl, file))
            {
                modifier |= tokenModifier.Local;
            }
            if (isInDefaultLibrary(decl))
            {
                modifier |= tokenModifier.DefaultLibrary;
            }
        }
        else
        {
            foreach (var declaration in symbol.Declarations() ?? [])
            {
                if (isInDefaultLibrary(declaration))
                {
                    modifier |= tokenModifier.DefaultLibrary;
                    break;
                }
            }
        }

        tokens.Add(new semanticToken(node, file, type, modifier));
    }

    private readonly bool isInDefaultLibrary(Node decl) =>
        GetSourceFileOfNode(decl) is { } declSourceFile && program.IsSourceFileDefaultLibrary(declSourceFile.PathKey());
}

public static partial class LanguageServiceUtil
{
    /// <summary>tokenTypes defines the order of token types for encoding</summary>
    internal static readonly string[] tokenTypes =
    [
        SemanticTokenType.Namespace,
        SemanticTokenType.Class,
        SemanticTokenType.Enum,
        SemanticTokenType.Interface,
        SemanticTokenType.Struct,
        SemanticTokenType.TypeParameter,
        SemanticTokenType.Type,
        SemanticTokenType.Parameter,
        SemanticTokenType.Variable,
        SemanticTokenType.Property,
        SemanticTokenType.EnumMember,
        SemanticTokenType.Decorator,
        SemanticTokenType.Event,
        SemanticTokenType.Function,
        SemanticTokenType.Method,
        SemanticTokenType.Macro,
        SemanticTokenType.Label,
        SemanticTokenType.Comment,
        SemanticTokenType.String,
        SemanticTokenType.Keyword,
        SemanticTokenType.Number,
        SemanticTokenType.Regexp,
        SemanticTokenType.Operator,
    ];

    /// <summary>tokenModifiers defines the order of token modifiers for encoding</summary>
    internal static readonly string[] tokenModifiers =
    [
        SemanticTokenModifier.Declaration,
        SemanticTokenModifier.Definition,
        SemanticTokenModifier.Readonly,
        SemanticTokenModifier.Static,
        SemanticTokenModifier.Deprecated,
        SemanticTokenModifier.Abstract,
        SemanticTokenModifier.Async,
        SemanticTokenModifier.Modification,
        SemanticTokenModifier.Documentation,
        SemanticTokenModifier.DefaultLibrary,
        "local",
    ];

    /// <summary>
    /// SemanticTokensLegend returns the legend describing the token types and modifiers.
    /// It filters the legend to only include types and modifiers that the client supports,
    /// as indicated by clientCapabilities.
    /// </summary>
    public static SemanticTokensLegend SemanticTokensLegend(ResolvedSemanticTokensClientCapabilities clientCapabilities) => new()
    {
        TokenTypes = Array.FindAll(tokenTypes, t => clientCapabilities.TokenTypes.AsSpan().Contains(t)),
        TokenModifiers = Array.FindAll(tokenModifiers, m => clientCapabilities.TokenModifiers.AsSpan().Contains(m)),
    };

    /// <summary><see cref="tokenType.None"/> if the symbol has no class. Go also returns whether it has one.</summary>
    internal static tokenType classifySymbol(Symbol symbol, SemanticMeaning meaning)
    {
        var flags = symbol.Flags();
        if ((flags & SymbolFlags.Class) != 0)
        {
            return tokenType.Class;
        }
        if ((flags & SymbolFlags.Enum) != 0)
        {
            return tokenType.Enum;
        }
        if ((flags & SymbolFlags.TypeAlias) != 0)
        {
            return tokenType.Type;
        }
        if ((flags & SymbolFlags.Interface) != 0 && (meaning & SemanticMeaning.Type) != 0)
        {
            return tokenType.Interface;
        }
        if ((flags & SymbolFlags.TypeParameter) != 0)
        {
            return tokenType.TypeParameter;
        }

        // Check the value declaration
        var decl = symbol.ValueDeclaration() ?? CoreUtil.FirstOrNil<Node>(symbol.Declarations());
        if (decl == null)
        {
            return tokenType.None;
        }
        return tokenFromDeclarationMapping((IsBindingElement(decl) ? getDeclarationForBindingElement(decl) : decl).Kind);
    }

    internal static tokenType tokenFromDeclarationMapping(Kind kind) => kind switch
    {
        Kind.VariableDeclaration => tokenType.Variable,
        Kind.Parameter => tokenType.Parameter,
        Kind.PropertyDeclaration => tokenType.Property,
        Kind.ModuleDeclaration => tokenType.Namespace,
        Kind.EnumDeclaration => tokenType.Enum,
        Kind.EnumMember => tokenType.EnumMember,
        Kind.ClassDeclaration or Kind.ClassExpression => tokenType.Class,
        Kind.MethodDeclaration => tokenType.Method,
        Kind.FunctionDeclaration or Kind.FunctionExpression => tokenType.Function,
        Kind.MethodSignature => tokenType.Method,
        Kind.GetAccessor or Kind.SetAccessor => tokenType.Property,
        Kind.PropertySignature => tokenType.Property,
        Kind.InterfaceDeclaration => tokenType.Interface,
        Kind.TypeAliasDeclaration => tokenType.Type,
        Kind.TypeParameter => tokenType.TypeParameter,
        Kind.PropertyAssignment or Kind.ShorthandPropertyAssignment => tokenType.Property,
        _ => tokenType.None,
    };

    internal static tokenType reclassifyByType(Checker c, Node node, tokenType tt)
    {
        // Type-based reclassification for variables, properties, and parameters
        if (tt is not (tokenType.Variable or tokenType.Property or tokenType.Parameter) || c.GetTypeAtLocation(node) is not { } typ)
        {
            return tt;
        }

        // Check for constructor signatures (class-like)
        if (tt != tokenType.Parameter && test(c, typ, static (c, t) => c.GetSignaturesOfType(t, SignatureKind.Construct) is { Length: > 0 }))
        {
            return tokenType.Class;
        }

        // Check for call signatures (function-like)
        // Must have call signatures AND (no properties OR be used in call context)
        if (test(c, typ, static (c, t) => c.GetSignaturesOfType(t, SignatureKind.Call) is { Length: > 0 })
            && (!test(c, typ, static (_, t) => t.AsObjectType() is { } objType && objType.Properties() is { Length: > 0 }) || isExpressionInCallExpression(node)))
        {
            return tt == tokenType.Property ? tokenType.Method : tokenType.Function;
        }
        return tt;

        static bool test(Checker c, Type typ, Func<Checker, Type, bool> condition)
        {
            if (condition(c, typ))
            {
                return true;
            }
            if ((typ.Flags() & TypeFlags.Union) != 0)
            {
                foreach (var t in typ.AsUnionType().Types())
                {
                    if (condition(c, t))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }

    internal static bool isLocalDeclaration(Node decl, SourceFile sourceFile)
    {
        if (IsBindingElement(decl))
        {
            decl = getDeclarationForBindingElement(decl);
        }
        if (IsVariableDeclaration(decl))
        {
            var parent = decl.Parent;
            // Check if this is a catch clause parameter
            if (parent != null && IsCatchClause(parent))
            {
                return GetSourceFileOfNode(decl) == sourceFile;
            }
            if (parent != null && IsVariableDeclarationList(parent) && parent.Parent is { } grandparent)
            {
                return (!IsSourceFile(grandparent.Parent) || IsCatchClause(grandparent)) && GetSourceFileOfNode(decl) == sourceFile;
            }
        }
        else if (IsFunctionDeclaration(decl))
        {
            return decl.Parent is { } parent && !IsSourceFile(parent) && GetSourceFileOfNode(decl) == sourceFile;
        }
        return false;
    }

    internal static Node getDeclarationForBindingElement(Node element)
    {
        while (element.Parent is { } parent && IsBindingPattern(parent))
        {
            var grandparent = parent.Parent;
            if (grandparent == null || !IsBindingElement(grandparent))
            {
                return grandparent;
            }
            element = grandparent;
        }
        return element;
    }

    internal static bool isInImportClause(Node node) =>
        node.Parent is { } parent && (IsImportClause(parent) || IsImportSpecifier(parent) || IsNamespaceImport(parent));

    internal static bool isExpressionInCallExpression(Node node)
    {
        while (IsRightSideOfQualifiedNameOrPropertyAccess(node))
        {
            node = node.Parent;
        }
        return node.Parent is { } parent && IsCallExpression(parent) && parent.Expression() == node;
    }

    /// <summary>
    /// encodeSemanticTokens encodes tokens into the LSP format using relative positioning.
    /// It filters tokens based on client capabilities, only including types and modifiers that the client supports.
    /// </summary>
    internal static uint[] encodeSemanticTokens(Context ctx, ReadOnlySpan<placedSemanticToken> tokens)
    {
        // Mapping from server token types/modifiers to client indices; -1: the client does not support it
        var clientCapabilities = LsProtoUtil.GetClientCapabilities(ctx).TextDocument.SemanticTokens;
        var typeMapping = clientIndices(tokenTypes, clientCapabilities.TokenTypes);
        var modifierMapping = clientIndices(tokenModifiers, clientCapabilities.TokenModifiers);

        // Each token encodes 5 uint32 values: deltaLine, deltaChar, length, tokenType, tokenModifiers
        var encoded = new List<uint>(tokens.Length * 5);
        uint prevLine = 0;
        uint prevChar = 0;

        foreach (ref readonly var placed in tokens)
        {
            var token = placed.token;
            // Skip tokens with types not supported by the client
            int clientTypeIdx = typeMapping[(int)token.tokenType];
            if (clientTypeIdx < 0)
            {
                continue;
            }

            // Map modifiers to client-supported bit mask
            uint clientModifierMask = 0;
            for (int i = 0; i < modifierMapping.Length; i++)
            {
                if (((int)token.tokenModifier & (1 << i)) != 0 && modifierMapping[i] >= 0)
                {
                    clientModifierMask |= 1u << modifierMapping[i];
                }
            }

            // Semantic tokens must describe one concrete source segment; synthesized and cross-segment
            // tokens do not identify a coherent token in the original text.
            if (!placed.fidelity.IsExact())
            {
                continue;
            }
            var (startPos, endPos) = (placed.range.Start, placed.range.End);
            if (startPos.Line != endPos.Line)
            {
                throw new InvalidOperationException($"semantic tokens: token spans multiple lines: start=({startPos.Line},{startPos.Character}) end=({endPos.Line},{endPos.Character}) for token at offset {token.node.Pos()}");
            }

            // Length is the character difference when on the same line
            uint tokenLength = endPos.Character - startPos.Character;
            uint line = startPos.Line;
            uint character = startPos.Character;

            // Multiple virtual projections can describe the same original token; LSP requires one entry per
            // start position, so retain the first after sorting.
            if (encoded.Count > 0 && line == prevLine && character == prevChar)
            {
                continue;
            }
            if (encoded.Count > 0 && (line < prevLine || line == prevLine && character < prevChar))
            {
                throw new InvalidOperationException($"semantic tokens: positions must be strictly increasing: prev=({prevLine},{prevChar}) current=({line},{character}) for token at offset {token.node.Pos()}");
            }

            // Encode as: [deltaLine, deltaChar, length, tokenType, tokenModifiers]
            uint deltaLine = line - prevLine;
            encoded.AddRange([deltaLine, deltaLine == 0 ? character - prevChar : character, tokenLength, (uint)clientTypeIdx, clientModifierMask]);

            prevLine = line;
            prevChar = character;
        }

        return encoded.ToArray();

        static int[] clientIndices(string[] serverNames, ReadOnlySpan<string> clientNames)
        {
            var result = new int[serverNames.Length];
            int clientIdx = 0;
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = clientNames.Contains(serverNames[i]) ? clientIdx++ : -1;
            }
            return result;
        }
    }
}
