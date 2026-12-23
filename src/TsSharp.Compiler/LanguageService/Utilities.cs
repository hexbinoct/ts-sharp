// Ported from TypeScript v7.1.2: tsc/internal/ls/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.JsNum;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

/// <summary>An expression like `f &lt;`, and the number of type arguments before the position.</summary>
public sealed record PossibleTypeArgumentInfo
{
    internal Node called { get; init; }
    internal int nTypeArguments { get; init; }
}

public sealed partial class LanguageService
{
    internal (Range range, Fidelity fidelity) createLspRangeFromNode(Node node, SourceFile file) =>
        createLspRangeFromRange(LanguageServiceUtil.createRangeFromNode(node, file), file);

    internal (Range range, Fidelity fidelity) createLspRangeFromNodeForFeature(Node node, SourceFile file, Feature feature) =>
        converters.ToLSPRangeForFeature(file, LanguageServiceUtil.createRangeFromNode(node, file), feature);

    internal (Range range, Fidelity fidelity) createLspRangeFromBounds(int start, int end, SourceFile file) =>
        converters.ToLSPRange(file, new TextRange(start, end));

    internal (Range range, Fidelity fidelity) createLspRangeFromRange(TextRange textRange, Script script) =>
        converters.ToLSPRange(script, textRange);

    internal (Position position, Fidelity fidelity) createLspPosition(int position, SourceFile file) =>
        converters.ToLSPPosition(file, position);
}

public static partial class LanguageServiceUtil
{
    public static bool IsInString(SourceFile sourceFile, int position, Node previousToken)
    {
        if (previousToken != null && IsStringTextContainingNode(previousToken))
        {
            int start = GetStartOfNode(previousToken, sourceFile, false /*includeJSDoc*/);
            int end = previousToken.End();

            // To be "in" one of these literals, the position has to be:
            //   1. entirely within the token text.
            //   2. at the end position of an unterminated token.
            //   3. at the end of a regular expression (due to trailing flags like '/foo/g').
            if (start < position && position < end)
            {
                return true;
            }

            if (position == end)
            {
                return IsUnterminatedLiteral(previousToken);
            }
        }
        return false;
    }

    internal static bool isModuleSpecifierLike(Node node)
    {
        if (!IsStringLiteralLike(node))
        {
            return false;
        }

        if (IsRequireCall(node.Parent, false /*requireStringLiteralLikeArgument*/) || IsImportCall(node.Parent))
        {
            return node.Parent.Arguments()[0] == node;
        }

        return node.Parent.Kind is Kind.ExternalModuleReference or Kind.ImportDeclaration or Kind.JSImportDeclaration;
    }

    internal static Symbol getNonModuleSymbolOfMergedModuleSymbol(Symbol symbol)
    {
        if (symbol.Declarations() is not { Length: > 0 } declarations || (symbol.Flags() & (SymbolFlags.Module | SymbolFlags.Transient)) == 0)
        {
            return null;
        }

        return Array.Find(declarations, static d => !IsSourceFile(d) && !IsModuleDeclaration(d))?.Symbol();
    }

    internal static Symbol getLocalSymbolForExportSpecifier(Node referenceLocation, Symbol referenceSymbol, ExportSpecifier exportSpecifier, Checker ch) =>
        isExportSpecifierAlias(referenceLocation, exportSpecifier) && ch.GetExportSpecifierLocalTargetSymbol(exportSpecifier) is { } symbol
            ? symbol
            : referenceSymbol;

    private static bool isExportSpecifierAlias(Node referenceLocation, ExportSpecifier exportSpecifier)
    {
        Debug.Assert(exportSpecifier.PropertyName == referenceLocation || exportSpecifier.Name() == referenceLocation, "referenceLocation is not export specifier name or property name");
        var propertyName = exportSpecifier.PropertyName;
        if (propertyName != null)
        {
            // Given `export { foo as bar } [from "someModule"]`: It's an alias at `foo`, but at `bar` it's a new symbol.
            return propertyName == referenceLocation;
        }
        // `export { foo } from "foo"` is a re-export.
        // `export { foo };` is not a re-export, it creates an alias for the local variable `foo`.
        return exportSpecifier.Parent.Parent.ModuleSpecifier() == null;
    }

    internal static CommentRange? isInComment(SourceFile file, int position, Node tokenAtPosition) =>
        getRangeOfEnclosingComment(file, position, FindPrecedingToken(file, position), tokenAtPosition);

    internal static bool positionBelongsToNode(Node candidate, int position, SourceFile file) =>
        LsUtilities.PositionBelongsToNode(candidate, position, file);

    /// <summary>Get info for an expression like `f &lt;` that may be the start of type arguments.</summary>
    internal static PossibleTypeArgumentInfo getPossibleTypeArgumentsInfo(Node tokenIn, SourceFile sourceFile)
    {
        // This is a rare case, but one that saves on a _lot_ of work if true - if the source file has _no_ `<` character,
        // then there obviously can't be any type arguments - no expensive brace-matching backwards scanning required
        if (!sourceFile.Text().Contains('<'))
        {
            return null;
        }

        var token = tokenIn;
        // This function determines if the node could be a type argument position
        // When editing, it is common to have an incomplete type argument list (e.g. missing ">"),
        // so the tree can have any shape depending on the tokens before the current node.
        // Instead, scanning for an identifier followed by a "<" before current node
        // will typically give us better results than inspecting the tree.
        // Note that we also balance out the already provided type arguments, arrays, object literals while doing so.
        int remainingLessThanTokens = 0;
        int nTypeArguments = 0;
        while (token != null)
        {
            switch (token.Kind)
            {
                case Kind.LessThanToken:
                    // Found the beginning of the generic argument expression
                    token = FindPrecedingToken(sourceFile, token.Pos());
                    if (token != null && token.Kind == Kind.QuestionDotToken)
                    {
                        token = FindPrecedingToken(sourceFile, token.Pos());
                    }
                    if (token == null || !IsIdentifier(token))
                    {
                        return null;
                    }
                    if (remainingLessThanTokens == 0)
                    {
                        return IsDeclarationName(token) ? null : new PossibleTypeArgumentInfo { called = token, nTypeArguments = nTypeArguments };
                    }
                    remainingLessThanTokens--;
                    break;
                case Kind.GreaterThanGreaterThanGreaterThanToken:
                    remainingLessThanTokens += 3;
                    break;
                case Kind.GreaterThanGreaterThanToken:
                    remainingLessThanTokens += 2;
                    break;
                case Kind.GreaterThanToken:
                    remainingLessThanTokens++;
                    break;
                case Kind.CloseBraceToken:
                case Kind.CloseParenToken:
                case Kind.CloseBracketToken:
                    // This can be object type, skip until we find the matching open brace token
                    // Skip until the matching open brace token
                    var matchingTokenKind = token.Kind switch
                    {
                        Kind.CloseBraceToken => Kind.OpenBraceToken,
                        Kind.CloseParenToken => Kind.OpenParenToken,
                        _ => Kind.OpenBracketToken,
                    };
                    token = findPrecedingMatchingToken(token, matchingTokenKind, sourceFile);
                    if (token == null)
                    {
                        return null;
                    }
                    break;
                case Kind.CommaToken:
                    // Valid tokens in a type name. Skip.
                    nTypeArguments++;
                    break;
                case Kind.EqualsGreaterThanToken:
                case Kind.Identifier:
                case Kind.StringLiteral:
                case Kind.NumericLiteral:
                case Kind.BigIntLiteral:
                case Kind.TrueKeyword:
                case Kind.FalseKeyword:
                case Kind.TypeOfKeyword:
                case Kind.ExtendsKeyword:
                case Kind.KeyOfKeyword:
                case Kind.DotToken:
                case Kind.BarToken:
                case Kind.QuestionToken:
                case Kind.ColonToken:
                    // do nothing
                    break;
                default:
                    if (!IsTypeNode(token))
                    {
                        // Invalid token in type
                        return null;
                    }
                    break;
            }
            token = FindPrecedingToken(sourceFile, token.Pos());
        }
        return null;
    }

    internal static bool isNameOfModuleDeclaration(Node node) =>
        node.Parent.Kind == Kind.ModuleDeclaration && node.Parent.Name() == node;

    internal static bool isExpressionOfExternalModuleImportEqualsDeclaration(Node node) =>
        IsExternalModuleImportEqualsDeclaration(node.Parent.Parent) && GetExternalModuleImportEqualsDeclarationExpression(node.Parent.Parent) == node;

    internal static bool isNamespaceReference(Node node) =>
        isQualifiedNameNamespaceReference(node) || isPropertyAccessNamespaceReference(node);

    private static bool isQualifiedNameNamespaceReference(Node node)
    {
        var root = node;
        bool isLastClause = true;
        if (root.Parent.Kind == Kind.QualifiedName)
        {
            while (root.Parent != null && root.Parent.Kind == Kind.QualifiedName)
            {
                root = root.Parent;
            }

            isLastClause = root.AsQualifiedName().Right == node;
        }

        return root.Parent.Kind == Kind.TypeReference && !isLastClause;
    }

    private static bool isPropertyAccessNamespaceReference(Node node)
    {
        var root = node;
        bool isLastClause = true;
        if (root.Parent.Kind == Kind.PropertyAccessExpression)
        {
            while (root.Parent != null && root.Parent.Kind == Kind.PropertyAccessExpression)
            {
                root = root.Parent;
            }

            isLastClause = root.Name() == node;
        }

        if (!isLastClause && root.Parent.Kind == Kind.ExpressionWithTypeArguments && root.Parent.Parent.Kind == Kind.HeritageClause)
        {
            var decl = root.Parent.Parent.Parent;
            var token = root.Parent.Parent.AsHeritageClause().Token;
            return decl.Kind == Kind.ClassDeclaration && token == Kind.ImplementsKeyword ||
                decl.Kind == Kind.InterfaceDeclaration && token == Kind.ExtendsKeyword;
        }

        return false;
    }

    internal static bool isThis(Node node) => node.Kind switch
    {
        // case ast.KindThisType: TODO: GH#9267
        Kind.ThisKeyword => true,
        // 'this' as a parameter
        Kind.Identifier => node.Text() == "this" && node.Parent.Kind == Kind.Parameter,
        _ => false,
    };

    internal static bool isTypeReference(Node node)
    {
        if (IsRightSideOfQualifiedNameOrPropertyAccess(node))
        {
            node = node.Parent;
        }

        switch (node.Kind)
        {
            case Kind.ThisKeyword:
                return !IsExpressionNode(node);
            case Kind.ThisType:
                return true;
        }

        return node.Parent.Kind switch
        {
            Kind.TypeReference => true,
            Kind.ImportType => !node.Parent.AsImportTypeNode().IsTypeOf,
            Kind.ExpressionWithTypeArguments => IsPartOfTypeNode(node.Parent),
            _ => false,
        };
    }

    internal static bool isInRightSideOfInternalImportEqualsDeclaration(Node node)
    {
        if (node.Parent == null)
        {
            return false;
        }
        while (node.Parent.Kind == Kind.QualifiedName)
        {
            node = node.Parent;
        }

        return IsInternalModuleImportEqualsDeclaration(node.Parent) && node.Parent.AsImportEqualsDeclaration().ModuleReference == node;
    }

    internal static TextRange createRangeFromNode(Node node, SourceFile file) =>
        new(ScannerUtil.GetTokenPosOfNode(node, file, false /*includeJSDoc*/), node.End());

    // Editors can pass in undefined or empty string - we want to infer the preference in those cases.
    internal static string quote(SourceFile file, UserPreferences preferences, string text) =>
        LsUtilities.QuoteString(text, LsUtilities.GetQuotePreference(file, preferences).GetQuoteChar());

    /// <summary>
    /// escapeJSONString escapes text for a string literal delimited by quoteChar
    /// using only escapes that both JSON and JavaScript accept, for JSON files
    /// such as tsconfig.json.
    /// </summary>
    internal static string escapeJSONString(string text, QuoteChar quoteChar)
    {
        string escaped = mapLoneSurrogates(text, static s =>
        {
            var (quoted, _) = CoreUtil.StringifyJson(s, "" /*prefix*/, "" /*indent*/);
            // JSON leaves line and paragraph separators raw, but they are invisible in
            // source and terminate string literals before ES2019.
            return StringUtil.StripQuotes(quoted)
                .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
                .Replace("\u2029", "\\u2029", StringComparison.Ordinal);
        });
        if (quoteChar == QuoteChar.SingleQuote)
        {
            escaped = escaped.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
        }
        return escaped;
    }

    /// <summary>
    /// mapLoneSurrogates applies f to the text between the lone surrogates in s and
    /// writes each lone surrogate as a \uXXXX escape, as JSON.stringify does, since
    /// neither JSON nor LSP can carry one as raw text.
    /// </summary>
    internal static string mapLoneSurrogates(string s, Func<string, string> f)
    {
        StringBuilder b = null;
        int start = 0;
        for (int i = 0; i < s.Length;)
        {
            var (ch, size) = StringUtil.DecodeJSStringRune(s, i);
            if (StringUtil.IsSurrogate(ch))
            {
                b ??= new StringBuilder();
                b.Append(f(s[start..i])).Append($"\\u{ch:x4}");
                start = i + size;
            }
            i += size;
        }
        return b == null ? f(s) : b.Append(f(s[start..])).ToString();
    }

    internal static bool isTypeKeyword(Kind kind) => kind is
        Kind.AnyKeyword or
        Kind.AssertsKeyword or
        Kind.BigIntKeyword or
        Kind.BooleanKeyword or
        Kind.FalseKeyword or
        Kind.InferKeyword or
        Kind.KeyOfKeyword or
        Kind.NeverKeyword or
        Kind.NullKeyword or
        Kind.NumberKeyword or
        Kind.ObjectKeyword or
        Kind.ReadonlyKeyword or
        Kind.StringKeyword or
        Kind.SymbolKeyword or
        Kind.TypeOfKeyword or
        Kind.TrueKeyword or
        Kind.VoidKeyword or
        Kind.UndefinedKeyword or
        Kind.UniqueKeyword or
        Kind.UnknownKeyword;

    internal static bool isSeparator(Node node, Node candidate) =>
        candidate != null && node.Parent != null &&
        (candidate.Kind == Kind.CommaToken || candidate.Kind == Kind.SemicolonToken && node.Parent.Kind == Kind.ObjectLiteralExpression);

    internal static bool isLiteralNameOfPropertyDeclarationOrIndexAccess(Node node)
    {
        // utilities
        switch (node.Parent.Kind)
        {
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.PropertyAssignment:
            case Kind.EnumMember:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.ModuleDeclaration:
                return GetNameOfDeclaration(node.Parent) == node;
            case Kind.ElementAccessExpression:
                return node.Parent.AsElementAccessExpression().ArgumentExpression == node;
            case Kind.ComputedPropertyName:
                return true;
            case Kind.LiteralType:
                return node.Parent.Parent.Kind == Kind.IndexedAccessType;
            default:
                return false;
        }
    }

    internal static bool isObjectBindingElementWithoutPropertyName(Node bindingElement) =>
        bindingElement.Kind == Kind.BindingElement &&
        bindingElement.Parent.Kind == Kind.ObjectBindingPattern &&
        bindingElement.Name().Kind == Kind.Identifier &&
        bindingElement.PropertyName() == null;

    internal static bool isRightSideOfPropertyAccess(Node node) =>
        node.Parent != null && node.Parent.Kind == Kind.PropertyAccessExpression && node.Parent.Name() == node;

    internal static bool isStaticSymbol(Symbol symbol) =>
        symbol.ValueDeclaration() != null && (symbol.ValueDeclaration().ModifierFlags() & ModifierFlags.Static) != 0;

    internal static bool isImplementation(Node node)
    {
        if ((node.Flags & NodeFlags.Ambient) != 0)
        {
            return !(node.Kind == Kind.InterfaceDeclaration || node.Kind == Kind.TypeAliasDeclaration);
        }
        if (IsVariableLike(node))
        {
            return HasInitializer(node);
        }
        if (IsFunctionLikeDeclaration(node))
        {
            return node.Body() != null;
        }
        return IsClassLike(node) || IsModuleOrEnumDeclaration(node);
    }

    internal static bool isImplementationExpression(Node node) => node.Kind switch
    {
        Kind.ParenthesizedExpression => isImplementationExpression(node.Expression()),
        Kind.ArrowFunction or Kind.FunctionExpression or Kind.ObjectLiteralExpression or Kind.ClassExpression or Kind.ArrayLiteralExpression => true,
        _ => false,
    };

    internal static bool isReadonlyTypeOperator(Node node) =>
        node.Kind == Kind.ReadonlyKeyword && node.Parent.Kind == Kind.TypeOperator && node.Parent.AsTypeOperatorNode().Operator == Kind.ReadonlyKeyword;

    internal static bool isJumpStatementTarget(Node node) =>
        node.Kind == Kind.Identifier && IsBreakOrContinueStatement(node.Parent) && node.Parent.Label() == node;

    internal static bool isLabelOfLabeledStatement(Node node) =>
        node.Kind == Kind.Identifier && node.Parent.Kind == Kind.LabeledStatement && node.Parent.Label() == node;

    internal static FileReference? findReferenceInPosition(List<FileReference> refs, int pos)
    {
        foreach (var reference in refs ?? [])
        {
            if (reference.TextRange.ContainsInclusive(pos))
            {
                return reference;
            }
        }
        return null;
    }

    internal static Node getContainingNodeIfInHeritageClause(Node node)
    {
        while (node.Kind is Kind.Identifier or Kind.QualifiedName or Kind.PropertyAccessExpression)
        {
            node = node.Parent;
        }
        if (node.Kind is Kind.ExpressionWithTypeArguments or Kind.TypeReference &&
            IsHeritageClause(node.Parent) &&
            (IsClassLike(node.Parent.Parent) || node.Parent.Parent.Kind == Kind.InterfaceDeclaration))
        {
            return node.Parent.Parent;
        }
        return null;
    }

    internal static Node getContainerNode(Node node)
    {
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
        {
            switch (parent.Kind)
            {
                case Kind.SourceFile:
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                case Kind.ClassDeclaration:
                case Kind.InterfaceDeclaration:
                case Kind.EnumDeclaration:
                case Kind.ModuleDeclaration:
                    return parent;
            }
        }
        return null;
    }

    // /**/<modifier> [|name|] ...
    // /**/<modifier> <class|interface|type|enum|module|namespace|function|get|set> [|name|] ...
    // /**/<class|interface|type|enum|module|namespace|function|get|set> [|name|] ...
    // /**/import [|name|] = ...
    //
    // NOTE: If the node is a modifier, we don't adjust its location if it is the `default` modifier as that is handled
    // specially by `getSymbolAtLocation`.
    private static bool isModifierOfDeclaration(Node node, bool forRename)
    {
        var parent = node.Parent;
        if (IsModifier(node) && (forRename || node.Kind != Kind.DefaultKeyword))
        {
            return CanHaveModifiers(parent) && Array.IndexOf(parent.ModifierNodes() ?? [], node) >= 0;
        }
        return node.Kind switch
        {
            Kind.ClassKeyword => IsClassDeclaration(parent) || IsClassExpression(node),
            Kind.FunctionKeyword => IsFunctionDeclaration(parent) || IsFunctionExpression(node),
            Kind.InterfaceKeyword => IsInterfaceDeclaration(parent),
            Kind.EnumKeyword => IsEnumDeclaration(parent),
            Kind.TypeKeyword => IsTypeAliasDeclaration(parent),
            Kind.NamespaceKeyword or Kind.ModuleKeyword => IsModuleDeclaration(parent),
            Kind.ImportKeyword => IsImportEqualsDeclaration(parent),
            Kind.GetKeyword => IsGetAccessorDeclaration(parent),
            Kind.SetKeyword => IsSetAccessorDeclaration(parent),
            _ => false,
        };
    }

    /// <summary>The name of the type, if the node is a type reference.</summary>
    private static Node nameOfTypeReference(Node type) => type != null && type.Kind == Kind.TypeReference ? type.AsTypeReferenceNode().TypeName : null;

    internal static Node getAdjustedLocation(Node node, bool forRename, SourceFile sourceFile)
    {
        // todo: check if this function needs to be changed for jsdoc updates

        var parent = node.Parent;
        if (isModifierOfDeclaration(node, forRename))
        {
            sourceFile ??= GetSourceFileOfNode(node);
            if (getAdjustedLocationForDeclaration(parent, forRename, sourceFile) is { } location)
            {
                return location;
            }
        }

        // /**/<var|let|const> [|name|] ...
        if (node.Kind is Kind.VarKeyword or Kind.ConstKeyword or Kind.LetKeyword &&
            IsVariableDeclarationList(parent) && parent.AsVariableDeclarationList().Declarations.Nodes is [var declaration])
        {
            if (IsIdentifier(declaration.Name()))
            {
                return declaration.Name();
            }
        }

        if (node.Kind == Kind.TypeKeyword)
        {
            // import /**/type [|name|] from ...;
            // import /**/type { [|name|] } from ...;
            // import /**/type { propertyName as [|name|] } from ...;
            // import /**/type ... from "[|module|]";
            if (IsImportClause(parent) && parent.IsTypeOnly())
            {
                if (getAdjustedLocationForImportDeclaration(parent.Parent.AsImportDeclaration(), forRename) is { } location)
                {
                    return location;
                }
            }
            // export /**/type { [|name|] } from ...;
            // export /**/type { propertyName as [|name|] } from ...;
            // export /**/type * from "[|module|]";
            // export /**/type * as ... from "[|module|]";
            if (IsExportDeclaration(parent) && parent.IsTypeOnly())
            {
                if (getAdjustedLocationForExportDeclaration(parent.AsExportDeclaration(), forRename) is { } location)
                {
                    return location;
                }
            }
        }

        // import { propertyName /**/as [|name|] } ...
        // import * /**/as [|name|] ...
        // export { propertyName /**/as [|name|] } ...
        // export * /**/as [|name|] ...
        if (node.Kind == Kind.AsKeyword)
        {
            if (parent.Kind is Kind.ImportSpecifier or Kind.ExportSpecifier && parent.PropertyName() != null ||
                parent.Kind is Kind.NamespaceImport or Kind.NamespaceExport)
            {
                return parent.Name();
            }
            if (parent.Kind == Kind.ExportDeclaration)
            {
                var exportClause = parent.AsExportDeclaration().ExportClause;
                if (exportClause != null && exportClause.Kind == Kind.NamespaceExport)
                {
                    return exportClause.Name();
                }
            }
        }

        // /**/import [|name|] from ...;
        // /**/import { [|name|] } from ...;
        // /**/import { propertyName as [|name|] } from ...;
        // /**/import ... from "[|module|]";
        // /**/import "[|module|]";
        if (node.Kind == Kind.ImportKeyword && parent.Kind == Kind.ImportDeclaration)
        {
            if (getAdjustedLocationForImportDeclaration(parent.AsImportDeclaration(), forRename) is { } location)
            {
                return location;
            }
        }

        if (node.Kind == Kind.ExportKeyword)
        {
            // /**/export { [|name|] } ...;
            // /**/export { propertyName as [|name|] } ...;
            // /**/export * from "[|module|]";
            // /**/export * as ... from "[|module|]";
            if (parent.Kind == Kind.ExportDeclaration)
            {
                if (getAdjustedLocationForExportDeclaration(parent.AsExportDeclaration(), forRename) is { } location)
                {
                    return location;
                }
            }
            // NOTE: We don't adjust the location of the `default` keyword as that is handled specially by `getSymbolAtLocation`.
            // /**/export default [|name|];
            // /**/export = [|name|];
            if (parent.Kind == Kind.ExportAssignment)
            {
                return SkipOuterExpressions(parent.Expression(), OuterExpressionKinds.OEKAll);
            }
        }
        // import name = /**/require("[|module|]");
        if (node.Kind == Kind.RequireKeyword && parent.Kind == Kind.ExternalModuleReference)
        {
            return parent.Expression();
        }
        // import ... /**/from "[|module|]";
        // export ... /**/from "[|module|]";
        if (node.Kind == Kind.FromKeyword)
        {
            if (parent.Kind is Kind.ImportDeclaration or Kind.ExportDeclaration && parent.ModuleSpecifier() != null)
            {
                return parent.ModuleSpecifier();
            }
        }
        // class ... /**/extends [|name|] ...
        // class ... /**/implements [|name|] ...
        // class ... /**/implements name1, name2 ...
        // interface ... /**/extends [|name|] ...
        // interface ... /**/extends name1, name2 ...
        if (node.Kind is Kind.ExtendsKeyword or Kind.ImplementsKeyword && parent.Kind == Kind.HeritageClause && parent.AsHeritageClause().Token == node.Kind)
        {
            // /**/extends [|name|]
            // /**/implements [|name|]
            if (parent.AsHeritageClause().Types.Nodes is [var type] && GetHeritageClauseElementName(type) is { } location)
            {
                return location;
            }

            // fall through `getAdjustedLocation`
            //    /**/extends name1, name2 ...
            //    /**/implements name1, name2 ...
        }
        if (node.Kind == Kind.ExtendsKeyword)
        {
            // ... <T /**/extends [|U|]> ...
            if (parent.Kind == Kind.TypeParameter)
            {
                if (nameOfTypeReference(parent.AsTypeParameterDeclaration().Constraint) is { } typeName)
                {
                    return typeName;
                }
            }
            // ... T /**/extends [|U|] ? ...
            if (parent.Kind == Kind.ConditionalType)
            {
                if (nameOfTypeReference(parent.AsConditionalTypeNode().ExtendsType) is { } typeName)
                {
                    return typeName;
                }
            }
        }
        // ... T extends /**/infer [|U|] ? ...
        if (node.Kind == Kind.InferKeyword && parent.Kind == Kind.InferType)
        {
            return parent.AsInferTypeNode().TypeParameter.Name();
        }
        // { [ [|K|] /**/in keyof T]: ... }
        if (node.Kind == Kind.InKeyword && parent.Kind == Kind.TypeParameter && parent.Parent.Kind == Kind.MappedType)
        {
            return parent.Name();
        }
        // /**/keyof [|T|]
        if (node.Kind == Kind.KeyOfKeyword && parent.Kind == Kind.TypeOperator && parent.AsTypeOperatorNode().Operator == Kind.KeyOfKeyword)
        {
            if (nameOfTypeReference(parent.Type()) is { } typeName)
            {
                return typeName;
            }
        }
        // /**/readonly [|name|][]
        if (node.Kind == Kind.ReadonlyKeyword && parent.Kind == Kind.TypeOperator && parent.AsTypeOperatorNode().Operator == Kind.ReadonlyKeyword)
        {
            var parentType = parent.Type();
            if (parentType != null && parentType.Kind == Kind.ArrayType && nameOfTypeReference(parentType.AsArrayTypeNode().ElementType) is { } typeName)
            {
                return typeName;
            }
        }

        if (!forRename)
        {
            // /**/new [|name|]
            // /**/void [|name|]
            // /**/void obj.[|name|]
            // /**/typeof [|name|]
            // /**/typeof obj.[|name|]
            // /**/await [|name|]
            // /**/await obj.[|name|]
            // /**/yield [|name|]
            // /**/yield obj.[|name|]
            // /**/delete obj.[|name|]
            if (node.Kind == Kind.NewKeyword && parent.Kind == Kind.NewExpression ||
                node.Kind == Kind.VoidKeyword && parent.Kind == Kind.VoidExpression ||
                node.Kind == Kind.TypeOfKeyword && parent.Kind == Kind.TypeOfExpression ||
                node.Kind == Kind.AwaitKeyword && parent.Kind == Kind.AwaitExpression ||
                node.Kind == Kind.YieldKeyword && parent.Kind == Kind.YieldExpression ||
                node.Kind == Kind.DeleteKeyword && parent.Kind == Kind.DeleteExpression)
            {
                if (parent.Expression() is { } expr)
                {
                    return SkipOuterExpressions(expr, OuterExpressionKinds.OEKAll);
                }
            }

            // left /**/in [|name|]
            // left /**/instanceof [|name|]
            if (node.Kind is Kind.InKeyword or Kind.InstanceOfKeyword && parent.Kind == Kind.BinaryExpression && parent.AsBinaryExpression().OperatorToken == node)
            {
                return SkipOuterExpressions(parent.AsBinaryExpression().Right, OuterExpressionKinds.OEKAll);
            }

            // left /**/as [|name|]
            if (node.Kind == Kind.AsKeyword && parent.Kind == Kind.AsExpression)
            {
                if (nameOfTypeReference(parent.Type()) is { } typeName)
                {
                    return typeName;
                }
            }

            // for (... /**/in [|name|])
            // for (... /**/of [|name|])
            if (node.Kind == Kind.InKeyword && parent.Kind == Kind.ForInStatement ||
                node.Kind == Kind.OfKeyword && parent.Kind == Kind.ForOfStatement)
            {
                return SkipOuterExpressions(parent.Expression(), OuterExpressionKinds.OEKAll);
            }
        }

        return node;
    }

    private static Node getAdjustedLocationForDeclaration(Node node, bool forRename, SourceFile sourceFile)
    {
        if (node.Name() != null)
        {
            return node.Name();
        }
        if (forRename)
        {
            return null;
        }
        return node.Kind switch
        {
            // for class and function declarations, use the `default` modifier
            // when the declaration is unnamed.
            Kind.ClassDeclaration or Kind.FunctionDeclaration => Array.Find(node.ModifierNodes() ?? [], static modifier => modifier.Kind == Kind.DefaultKeyword),
            // for class expressions, use the `class` keyword when the class is unnamed
            Kind.ClassExpression => FindChildOfKind(node, Kind.ClassKeyword, sourceFile),
            // for function expressions, use the `function` keyword when the function is unnamed
            Kind.FunctionExpression => FindChildOfKind(node, Kind.FunctionKeyword, sourceFile),
            Kind.Constructor => node,
            _ => null,
        };
    }

    private static Node getAdjustedLocationForImportDeclaration(ImportDeclaration node, bool forRename)
    {
        if (node.ImportClause != null)
        {
            var namedBindings = node.ImportClause.AsImportClause().NamedBindings;
            if (node.ImportClause.Name() is { } name)
            {
                // do not adjust if we have both a name and named bindings
                // /**/import [|name|] from ...;
                // import /**/type [|name|] from ...;
                return namedBindings != null ? null : name;
            }

            // /**/import { [|name|] } from ...;
            // /**/import { propertyName as [|name|] } from ...;
            // /**/import * as [|name|] from ...;
            // import /**/type { [|name|] } from ...;
            // import /**/type { propertyName as [|name|] } from ...;
            // import /**/type * as [|name|] from ...;
            switch (namedBindings?.Kind)
            {
                case Kind.NamedImports:
                    // do nothing if there is more than one binding
                    return namedBindings.Elements() is [var element] ? element.Name() : null;

                case Kind.NamespaceImport:
                    return namedBindings.Name();
            }
        }
        // /**/import "[|module|]";
        // /**/import ... from "[|module|]";
        // import /**/type ... from "[|module|]";
        return forRename ? null : node.ModuleSpecifier;
    }

    private static Node getAdjustedLocationForExportDeclaration(ExportDeclaration node, bool forRename)
    {
        // /**/export { [|name|] } ...
        // /**/export { propertyName as [|name|] } ...
        // /**/export * as [|name|] ...
        // export /**/type { [|name|] } from ...
        // export /**/type { propertyName as [|name|] } from ...
        // export /**/type * as [|name|] ...
        switch (node.ExportClause?.Kind)
        {
            case Kind.NamedExports:
                // do nothing if there is more than one binding
                return node.ExportClause.Elements() is [var element] ? element.Name() : null;
            case Kind.NamespaceExport:
                return node.ExportClause.Name();
        }
        // /**/export * from "[|module|]";
        // export /**/type * from "[|module|]";
        return forRename ? null : node.ModuleSpecifier;
    }

    internal static bool symbolFlagsHaveMeaning(SymbolFlags flags, SemanticMeaning meaning)
    {
        if (meaning == SemanticMeaning.All)
        {
            return true;
        }
        if ((meaning & SemanticMeaning.Value) != 0)
        {
            return (flags & SymbolFlags.Value) != 0;
        }
        if ((meaning & SemanticMeaning.Type) != 0)
        {
            return (flags & SymbolFlags.Type) != 0;
        }
        if ((meaning & SemanticMeaning.Namespace) != 0)
        {
            return (flags & SymbolFlags.Namespace) != 0;
        }
        return false;
    }

    internal static SemanticMeaning getMeaningFromLocation(Node node)
    {
        // todo: check if this function needs to be changed for jsdoc updates
        node = getAdjustedLocation(GetReparsedNodeForNode(node), false /*forRename*/, null);
        var parent = node.Parent;
        if (IsSourceFile(node))
        {
            return SemanticMeaning.Value;
        }
        if (parent.Kind is Kind.ExportAssignment or Kind.ExportSpecifier or Kind.ExternalModuleReference or Kind.ImportSpecifier or Kind.ImportClause ||
            parent.Kind == Kind.ImportEqualsDeclaration && node == parent.Name())
        {
            return SemanticMeaning.All;
        }
        if (isInRightSideOfInternalImportEqualsDeclaration(node))
        {
            //     import a = |b|; // Namespace
            //     import a = |b.c|; // Value, type, namespace
            //     import a = |b.c|.d; // Namespace
            var name = node;
            if (node.Kind != Kind.QualifiedName)
            {
                name = node.Parent.Kind == Kind.QualifiedName && node.Parent.AsQualifiedName().Right == node ? node.Parent : null;
            }
            return name != null && name.Parent.Kind == Kind.ImportEqualsDeclaration ? SemanticMeaning.All : SemanticMeaning.Namespace;
        }
        if (IsDeclarationName(node))
        {
            return getMeaningFromDeclaration(parent);
        }
        if (IsEntityName(node) && IsJSDocNameReferenceContext(node))
        {
            return SemanticMeaning.All;
        }
        if (isTypeReference(node))
        {
            return SemanticMeaning.Type;
        }
        if (isNamespaceReference(node))
        {
            return SemanticMeaning.Namespace;
        }
        if (IsTypeParameterDeclaration(parent))
        {
            return SemanticMeaning.Type;
        }
        if (IsLiteralTypeNode(parent))
        {
            // This might be T["name"], which is actually referencing a property and not a type. So allow both meanings.
            return SemanticMeaning.Type | SemanticMeaning.Value;
        }
        return SemanticMeaning.Value;
    }

    internal static SemanticMeaning getMeaningFromDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.CatchClause:
            case Kind.JsxAttribute:
                return SemanticMeaning.Value;

            case Kind.TypeParameter:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.TypeLiteral:
                return SemanticMeaning.Type;

            case Kind.EnumMember:
            case Kind.ClassDeclaration:
                return SemanticMeaning.Value | SemanticMeaning.Type;

            case Kind.ModuleDeclaration:
                return IsAmbientModule(node) || GetModuleInstanceState(node) == ModuleInstanceState.Instantiated
                    ? SemanticMeaning.Namespace | SemanticMeaning.Value
                    : SemanticMeaning.Namespace;

            // An external module can be a Value
            case Kind.SourceFile:
                return SemanticMeaning.Namespace | SemanticMeaning.Value;

            // EnumDeclaration, NamedImports, ImportSpecifier, ImportEqualsDeclaration, ImportDeclaration, JSImportDeclaration, ExportAssignment, ExportDeclaration
            default:
                return SemanticMeaning.All;
        }
    }

    internal static SemanticMeaning getIntersectingMeaningFromDeclarations(Node node, Symbol symbol, SemanticMeaning defaultMeaning)
    {
        if (node == null)
        {
            return defaultMeaning;
        }

        var meaning = getMeaningFromLocation(node);
        var declarations = symbol.Declarations() ?? [];

        // !!! TODO check if the port is correct and the for loop is needed
        SemanticMeaning lastIterationMeaning;
        do
        {
            // The result is order-sensitive, for instance if initialMeaning == Namespace, and declarations = [class, instantiated module]
            // we need to consider both as the initialMeaning intersects with the module in the namespace space, and the module
            // intersects with the class in the value space.
            // To achieve that we will keep iterating until the result stabilizes.

            // Remember the last meaning
            lastIterationMeaning = meaning;

            foreach (var declaration in declarations)
            {
                var declarationMeaning = getMeaningFromDeclaration(declaration);

                if ((declarationMeaning & meaning) != 0)
                {
                    meaning |= declarationMeaning;
                }
            }
        }
        while (meaning != lastIterationMeaning);

        return meaning;
    }

    /// <summary>Returns the nodes in the `extends` and `implements` clauses of a class or interface.</summary>
    internal static Node[] getAllSuperTypeNodes(Node node)
    {
        if (IsInterfaceDeclaration(node))
        {
            return GetHeritageElements(node, Kind.ExtendsKeyword) ?? [];
        }
        if (IsClassLike(node))
        {
            var implemented = GetImplementsHeritageClauseElements(node) ?? [];
            return GetClassExtendsHeritageElement(node) is { } extended ? [extended, .. implemented] : implemented;
        }
        return [];
    }

    internal static List<Symbol> getParentSymbolsOfPropertyAccess(Node location, Symbol symbol, Checker ch)
    {
        var result = new List<Symbol>();
        if (!isRightSideOfPropertyAccess(location))
        {
            return result;
        }
        var lhsType = ch.GetTypeAtLocation(location.Parent.Expression());
        if (lhsType == null)
        {
            return result;
        }
        Type[] possibleSymbols = [];
        if ((lhsType.Flags() & TypeFlags.UnionOrIntersection) != 0)
        {
            possibleSymbols = lhsType.Types();
        }
        else if (lhsType.Symbol() != symbol.Parent())
        {
            possibleSymbols = [lhsType];
        }
        foreach (var t in possibleSymbols)
        {
            if (t.Symbol() is { } typeSymbol && (typeSymbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) != 0)
            {
                result.Add(typeSymbol);
            }
        }
        return result;
    }

    /// <summary>
    /// Find symbol of the given property-name and add the symbol to the given result array
    /// </summary>
    /// <param name="symbol">a symbol to start searching for the given propertyName</param>
    /// <param name="propertyName">a name of property to search for</param>
    /// <param name="checker">the checker</param>
    /// <param name="cb">what is called for each symbol; the first result that is not null ends the search</param>
    internal static Symbol getPropertySymbolsFromBaseTypes(Symbol symbol, string propertyName, Checker checker, Func<Symbol, Symbol> cb)
    {
        var seen = new HashSet<Symbol>();
        return recur(symbol);

        Symbol recur(Symbol symbol)
        {
            // Use `addToSeen` to ensure we don't infinitely recurse in this situation:
            //      interface C extends C {
            //          /*findRef*/propName: string;
            //      }
            if ((symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) == 0 || !seen.Add(symbol))
            {
                return null;
            }
            foreach (var declaration in symbol.Declarations() ?? [])
            {
                foreach (var typeReference in getAllSuperTypeNodes(declaration))
                {
                    var propertyType = checker.GetTypeAtLocation(typeReference);
                    if (propertyType != null && propertyType.Symbol() != null)
                    {
                        // Visit the typeReference as well to see if it directly or indirectly uses that property
                        if (checker.GetPropertyOfType(propertyType, propertyName) is { } propertySymbol)
                        {
                            foreach (var rootSymbol in checker.GetRootSymbols(propertySymbol))
                            {
                                if (cb(rootSymbol) is { } result)
                                {
                                    return result;
                                }
                            }
                        }
                        if (recur(propertyType.Symbol()) is { } inherited)
                        {
                            return inherited;
                        }
                    }
                }
            }
            return null;
        }
    }

    internal static Symbol getPropertySymbolFromBindingElement(Checker checker, Node bindingElement) =>
        checker.GetTypeAtLocation(bindingElement.Parent) is { } typeOfPattern
            ? checker.GetPropertyOfType(typeOfPattern, bindingElement.Name().Text())
            : null;

    internal static Symbol getPropertySymbolOfObjectBindingPatternWithoutPropertyName(Symbol symbol, Checker checker)
    {
        var bindingElement = GetDeclarationOfKind(symbol, Kind.BindingElement);
        return bindingElement != null && isObjectBindingElementWithoutPropertyName(bindingElement)
            ? getPropertySymbolFromBindingElement(checker, bindingElement)
            : null;
    }

    internal static Node getTargetLabel(Node referenceNode, string labelName)
    {
        // todo: rewrite as `ast.FindAncestor`
        while (referenceNode != null)
        {
            if (referenceNode.Kind == Kind.LabeledStatement && referenceNode.Label().Text() == labelName)
            {
                return referenceNode.Label();
            }
            referenceNode = referenceNode.Parent;
        }
        return null;
    }

    internal static Type skipConstraint(Type t, Checker typeChecker) =>
        t.IsTypeParameter() ? typeChecker.GetBaseConstraintOfType(t) ?? t : t;

    /// <summary>The values that the clauses of a switch statement have already. Values are strings, <see cref="Number"/>s and <see cref="PseudoBigInt"/>s.</summary>
    internal sealed class caseClauseTracker
    {
        private readonly HashSet<string> existingStrings = [];
        private readonly HashSet<Number> existingNumbers = [];
        private readonly HashSet<PseudoBigInt> existingBigInts = [];

        /// <summary>Go: <c>newCaseClauseTracker</c>.</summary>
        public caseClauseTracker(Checker typeChecker, Node[] clauses)
        {
            foreach (var clause in clauses)
            {
                if (IsDefaultClause(clause))
                {
                    continue;
                }
                var expression = SkipParentheses(clause.Expression());
                if (IsLiteralExpression(expression))
                {
                    switch (expression.Kind)
                    {
                        case Kind.NoSubstitutionTemplateLiteral:
                        case Kind.StringLiteral:
                            existingStrings.Add(expression.Text());
                            break;
                        case Kind.NumericLiteral:
                            existingNumbers.Add(JsNumUtil.FromString(expression.Text()));
                            break;
                        case Kind.BigIntLiteral:
                            existingBigInts.Add(JsNumUtil.ParseValidBigInt(expression.Text()));
                            break;
                    }
                }
                else
                {
                    var valueDeclaration = typeChecker.GetSymbolAtLocation(clause.Expression())?.ValueDeclaration();
                    if (valueDeclaration != null && IsEnumMember(valueDeclaration))
                    {
                        if (typeChecker.GetConstantValue(valueDeclaration) is { } enumValue)
                        {
                            addValue(enumValue);
                        }
                    }
                }
            }
        }

        public void addValue(object value)
        {
            switch (value)
            {
                case string v:
                    existingStrings.Add(v);
                    break;
                case Number v:
                    existingNumbers.Add(v);
                    break;
                default:
                    throw new InvalidOperationException($"Unsupported type: {value?.GetType()}");
            }
        }

        public bool hasValue(object value) => value switch
        {
            string v => existingStrings.Contains(v),
            Number v => !v.IsNaN() && existingNumbers.Contains(v), // In a Go map NaN is not equal to itself.
            PseudoBigInt v => existingBigInts.Contains(v),
            _ => throw new InvalidOperationException($"Unsupported type: {value?.GetType()}"),
        };
    }

    public static bool RangeContainsRange(TextRange r1, TextRange r2) => startEndContainsRange(r1.Pos, r1.End, r2);

    private static bool startEndContainsRange(int start, int end, TextRange textRange) => start <= textRange.Pos && end >= textRange.End;

    internal static Signature[] getPossibleGenericSignatures(Node called, int typeArgumentCount, Checker c)
    {
        var typeAtLocation = c.GetTypeAtLocation(called);
        if (IsOptionalChain(called.Parent))
        {
            typeAtLocation = removeOptionality(typeAtLocation, IsOptionalChainRoot(called.Parent), true /*isOptionalChain*/, c);
        }
        var signatures = c.GetSignaturesOfType(typeAtLocation, IsNewExpression(called.Parent) ? SignatureKind.Construct : SignatureKind.Call);
        return Array.FindAll(signatures ?? [], s => s.TypeParameters() is { } typeParameters && typeParameters.Length >= typeArgumentCount);
    }

    private static Type removeOptionality(Type t, bool isOptionalExpression, bool isOptionalChain, Checker c)
    {
        if (isOptionalExpression)
        {
            return c.GetNonNullableType(t);
        }
        return isOptionalChain ? c.GetNonOptionalType(t) : t;
    }

    internal static bool isNoSubstitutionTemplateLiteral(Node node) => node.Kind == Kind.NoSubstitutionTemplateLiteral;

    internal static bool isTaggedTemplateExpression(Node node) => node.Kind == Kind.TaggedTemplateExpression;

    internal static bool isInsideTemplateLiteral(Node node, int position, SourceFile sourceFile) =>
        IsTemplateLiteralKind(node.Kind) &&
        (ScannerUtil.GetTokenPosOfNode(node, sourceFile, false) < position && position < node.End() ||
            IsUnterminatedLiteral(node) && position == node.End());

    // Pseudo-literals
    internal static bool isTemplateHead(Node node) => node.Kind == Kind.TemplateHead;

    internal static bool isTemplateTail(Node node) => node.Kind == Kind.TemplateTail;

    internal static Node findPrecedingMatchingToken(Node token, Kind matchingTokenKind, SourceFile sourceFile)
    {
        string closeTokenText = ScannerUtil.TokenToString(token.Kind);
        string matchingTokenText = ScannerUtil.TokenToString(matchingTokenKind);
        // Text-scan based fast path - can be bamboozled by comments and other trivia, but often provides
        // a good, fast approximation without too much extra work in the cases where it fails.
        var precedingText = sourceFile.Text().AsSpan(0, token.Pos());
        int bestGuessIndex = precedingText.LastIndexOf(matchingTokenText);
        if (bestGuessIndex == -1)
        {
            return null; // if the token text doesn't appear in the file, there can't be a match - super fast bail
        }
        // we can only use the textual result directly if we didn't have to count any close tokens within the range
        if (!precedingText[bestGuessIndex..].Contains(closeTokenText, StringComparison.Ordinal))
        {
            var nodeAtGuess = FindPrecedingToken(sourceFile, bestGuessIndex + 1);
            if (nodeAtGuess != null && nodeAtGuess.Kind == matchingTokenKind)
            {
                return nodeAtGuess;
            }
        }
        var tokenKind = token.Kind;
        int remainingMatchingTokens = 0;
        while (true)
        {
            var preceding = FindPrecedingToken(sourceFile, token.Pos());
            if (preceding == null)
            {
                return null;
            }
            token = preceding;
            if (token.Kind == matchingTokenKind)
            {
                if (remainingMatchingTokens == 0)
                {
                    return token;
                }
                remainingMatchingTokens--;
            }
            else if (token.Kind == tokenKind)
            {
                remainingMatchingTokens++;
            }
        }
    }

    internal static NodeList findContainingList(Node node, SourceFile file)
    {
        // The node might be a list element (nonsynthetic) or a comma (synthetic). Either way, it will
        // be parented by the container of the SyntaxList, not the SyntaxList itself.
        NodeList list = null;
        VisitEachChildAndJSDoc(
            node.Parent,
            file,
            static (n, _) => n,
            (nodes, _) =>
            {
                if (nodes != null && RangeContainsRange(nodes.Loc, node.Loc))
                {
                    list = nodes;
                }
                return nodes;
            });
        return list;
    }

    internal static CommentRangeEnumerable getLeadingCommentRangesOfNode(Node node, SourceFile file) =>
        node.Kind == Kind.JsxText
            ? ScannerUtil.GetLeadingCommentRanges(null, "", 0)
            : ScannerUtil.GetLeadingCommentRanges(null, file.Text(), node.Pos());

    /// <summary>Equivalent to Strada's `node.getChildren()` for non-JSDoc nodes.</summary>
    internal static List<Node> getChildrenFromNonJSDocNode(Node node, SourceFile sourceFile)
    {
        var collector = new childCollector(node, sourceFile);
        node.ForEachChild(ref collector);

        // If the node has no children, don't scan for tokens.
        // This prevents creating tokens for leaf nodes' own text.
        if (collector.Children.Count > 0)
        {
            collector.AddTokensUntil(node.End());
        }
        return collector.Children;
    }

    private struct childCollector(Node node, SourceFile sourceFile) : INodeVisitor
    {
        public readonly List<Node> Children = [];
        private int pos = node.Pos();

        public bool Visit(Node child)
        {
            AddTokensUntil(child.Pos());
            Children.Add(child);
            pos = child.End();
            return false;
        }

        public void AddTokensUntil(int end)
        {
            if (pos >= end)
            {
                return;
            }
            var scanner = ScannerUtil.GetScannerForSourceFile(sourceFile, pos);
            while (pos < end)
            {
                int tokenEnd = scanner.TokenEnd();
                Children.Add(sourceFile.GetOrCreateToken(scanner.Token(), scanner.TokenFullStart(), tokenEnd, node, scanner.TokenFlags()));
                pos = tokenEnd;
                scanner.Scan();
            }
        }
    }

    /// <summary>Returns the containing object literal property declaration given a possible name node, e.g. "a" in x = { "a": 1 }</summary>
    internal static Node getContainingObjectLiteralElement(Node node)
    {
        var element = getContainingObjectLiteralElementWorker(node);
        return element != null && (IsObjectLiteralExpression(element.Parent) || IsJsxAttributes(element.Parent)) ? element : null;
    }

    private static Node getContainingObjectLiteralElementWorker(Node node)
    {
        switch (node.Kind)
        {
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
                if (node.Parent.Kind == Kind.ComputedPropertyName)
                {
                    return isObjectLiteralOrJsxElement(node.Parent.Parent) ? node.Parent.Parent : null;
                }
                goto case Kind.Identifier;
            case Kind.Identifier:
            case Kind.JsxNamespacedName:
                return isObjectLiteralOrJsxElement(node.Parent) &&
                    node.Parent.Parent.Kind is Kind.ObjectLiteralExpression or Kind.JsxAttributes &&
                    node.Parent.Name() == node
                        ? node.Parent
                        : null;
            default:
                return null;
        }
    }

    private static bool isObjectLiteralOrJsxElement(Node node) =>
        IsObjectLiteralElement(node) || IsJsxAttribute(node) || IsJsxSpreadAttribute(node);

    /// <summary>Return a function that returns true if the given node has not been seen</summary>
    internal static Func<Node, bool> nodeSeenTracker() => new HashSet<Node>().Add;

    /// <summary>FindAllReferences.toContextSpan</summary>
    internal static TextRange? toContextRange(TextRange? textRange, SourceFile contextFile, Node context)
    {
        if (context == null)
        {
            return textRange;
        }
        // !!! isContextWithStartAndEndNode
        var contextRange = getRangeOfNode(context, contextFile, null /*endNode*/);
        return contextRange != textRange.Value ? contextRange : null;
    }

    internal static refInfo getReferenceAtPosition(SourceFile sourceFile, int position, Program program)
    {
        if (findReferenceInPosition(sourceFile.ReferencedFiles, position) is { } referencePath)
        {
            return ofFile(referencePath, program.GetSourceFileFromReference(sourceFile, referencePath));
        }

        if (findReferenceInPosition(sourceFile.TypeReferenceDirectives, position) is { } typeReferenceDirective)
        {
            var reference = program.GetResolvedTypeReferenceDirectiveFromTypeReferenceDirective(typeReferenceDirective, sourceFile);
            return reference != null ? ofFile(typeReferenceDirective, program.GetSourceFile(reference.ResolvedFileName)) : null;
        }

        if (findReferenceInPosition(sourceFile.LibReferenceDirectives, position) is { } libReferenceDirective)
        {
            return ofFile(libReferenceDirective, program.GetLibFileFromReference(libReferenceDirective));
        }

        if (sourceFile.Imports() is not { Length: > 0 } && sourceFile.ModuleAugmentations is not { Count: > 0 })
        {
            return null;
        }

        var node = GetTouchingToken(sourceFile, position);
        if (!isModuleSpecifierLike(node) || !TsPathUtil.IsExternalModuleNameRelative(node.Text()))
        {
            return null;
        }

        if (program.GetResolvedModuleFromModuleSpecifier(sourceFile, node) is { } resolution)
        {
            var verifiedFileName = resolution.ResolvedFileName;
            bool verified = verifiedFileName.AsString() != "";
            var fileName = verified ? verifiedFileName : sourceFile.FileName().Directory().ResolveFile(node.Text());
            return new refInfo
            {
                file = program.GetSourceFile(fileName),
                fileName = fileName,
                reference = null,
                unverified = verified,
            };
        }

        return null;

        static refInfo ofFile(FileReference reference, SourceFile file) =>
            file != null ? new refInfo { reference = reference, fileName = file.FileName(), file = file, unverified = false } : null;
    }

    internal static Type getContextualTypeFromParent(Node node, Checker typeChecker, ContextFlags contextFlags)
    {
        var parent = WalkUpParenthesizedExpressions(node.Parent);
        switch (parent.Kind)
        {
            case Kind.NewExpression:
                return typeChecker.GetContextualType(parent, contextFlags);
            case Kind.BinaryExpression:
                var binaryExpression = parent.AsBinaryExpression();
                return isEqualityOperatorKind(binaryExpression.OperatorToken.Kind)
                    ? typeChecker.GetTypeAtLocation(node == binaryExpression.Right ? binaryExpression.Left : binaryExpression.Right)
                    : typeChecker.GetContextualType(node, contextFlags);
            case Kind.CaseClause:
                return getSwitchedType(parent, typeChecker);
            default:
                return typeChecker.GetContextualType(node, contextFlags);
        }
    }

    internal static Type getContextualTypeFromParentOrAncestorTypeNode(Node node, Checker typeChecker)
    {
        if ((node.Flags & NodeFlags.JSDoc) != 0 && (node.Flags & NodeFlags.JavaScriptFile) == 0)
        {
            return null;
        }

        var contextualType = getContextualTypeFromParent(node, typeChecker, ContextFlags.None);
        if (contextualType != null)
        {
            return contextualType;
        }

        return getAncestorTypeNode(node) is { } ancestorTypeNode ? typeChecker.GetTypeAtLocation(ancestorTypeNode) : null;
    }

    private static Node getAncestorTypeNode(Node node)
    {
        Node lastTypeNode = null;
        for (; node != null; node = node.Parent)
        {
            if (isTypeNode(node))
            {
                lastTypeNode = node;
            }
            if (!IsQualifiedName(node.Parent) && !isTypeNode(node.Parent) && !IsTypeElement(node.Parent))
            {
                break;
            }
        }
        return lastTypeNode;

        // A heritage clause element such as Base<T> is an ExpressionWithTypeArguments,
        // and its type arguments are written in a type position.
        static bool isTypeNode(Node n) => IsTypeNode(n) || IsExpressionWithTypeArguments(n);
    }

    internal static bool isSourceFileWithGlobalExports(Node node) =>
        node != null && IsSourceFile(node) && node.AsSourceFile().GlobalExports != null;
}
