// Ported from TypeScript v7.1.2: tsc/internal/ls/definition.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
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
using Type = TsSharp.Checking.Type;

namespace TsSharp.LanguageServices;

internal readonly record struct fileRange(SourceFile file, TextRange range);

public sealed partial class LanguageService
{
    public (DefinitionResponse, Exception) ProvideDefinition(Context ctx, DocumentUri documentURI, Position position) =>
        UserPreferences().PreferGoToSourceDefinition
            ? ProvideSourceDefinition(ctx, documentURI, position)
            : provideDefinitionWorker(ctx, documentURI, position);

    private (DefinitionResponse, Exception) provideDefinitionWorker(Context ctx, DocumentUri documentURI, Position position)
    {
        var caps = LsProtoUtil.GetClientCapabilities(ctx);
        bool clientSupportsLink = caps.TextDocument.Definition.LinkSupport;

        var (program, file) = getProgramAndFile(documentURI);
        var positions = converters.FromLSPPositionForSourceFile(file, position, Feature.Definition);
        var results = new List<DefinitionResponse>(positions.Length);
        foreach (var mapped in positions)
        {
            if (mapped.Fidelity.IsSingleSegment())
            {
                results.Add(provideDefinitionAtPosition(ctx, program, mapped.Script, mapped.Position, clientSupportsLink));
            }
        }
        return (combineDefinitionResponses(results, clientSupportsLink), null);
    }

    private DefinitionResponse provideDefinitionAtPosition(Context ctx, Program program, SourceFile file, int pos, bool clientSupportsLink)
    {
        var node = AstNavUtil.GetTouchingPropertyName(file, pos);
        var reference = getReferenceAtPosition(file, pos, program);

        if (node.Kind == Kind.SourceFile)
        {
            return default;
        }

        var (originSelectionRange, _) = createLspRangeFromNode(node, file);
        if (reference is { file: not null })
        {
            return createDefinitionLocations(originSelectionRange, clientSupportsLink, [], reference, Feature.Definition);
        }

        var (c, done) = program.GetTypeCheckerForFile(ctx, file);
        try
        {
            if (node.Kind == Kind.OverrideKeyword && getSymbolForOverriddenMember(c, node) is { } sym)
            {
                return createDefinitionLocations(originSelectionRange, clientSupportsLink, sym.Declarations(), null /*reference*/, Feature.Definition);
            }

            if (AstUtil.IsJumpStatementTarget(node) && getTargetLabel(node.Parent, node.Text()) is { } label)
            {
                return createDefinitionLocations(originSelectionRange, clientSupportsLink, [label], null /*reference*/, Feature.Definition);
            }

            if (node.Kind == Kind.CaseKeyword || node.Kind == Kind.DefaultKeyword && IsDefaultClause(node.Parent))
            {
                if (FindAncestor(node.Parent, IsSwitchStatement) is { } stmt)
                {
                    var stmtFile = GetSourceFileOfNode(stmt);
                    return createLocationFromFileAndRange(stmtFile, ScannerUtil.GetRangeOfTokenAtPosition(stmtFile, stmt.Pos()), Feature.Definition);
                }
            }

            if (node.Kind is Kind.ReturnKeyword or Kind.YieldKeyword or Kind.AwaitKeyword && FindAncestor(node, IsFunctionLikeDeclaration) is { } fn)
            {
                return createDefinitionLocations(originSelectionRange, clientSupportsLink, [fn], null /*reference*/, Feature.Definition);
            }

            var declarations = getDeclarationsFromLocation(c, node);
            var calledDeclaration = tryGetSignatureDeclaration(c, node);
            if (calledDeclaration != null && !(IsJsxOpeningLikeElement(node.Parent) && isJsxConstructorLike(calledDeclaration)))
            {
                var symbol = c.GetSymbolAtLocation(getDeclarationNameForKeyword(node));
                bool matches = false;
                if (symbol != null)
                {
                    foreach (var rootSymbol in c.GetRootSymbols(symbol) ?? [])
                    {
                        if (symbolMatchesSignature(rootSymbol, calledDeclaration))
                        {
                            matches = true;
                            break;
                        }
                    }
                }
                var result = new List<Node>();
                // Without a constructor, only the called declaration itself.
                if (!matches || IsConstructorDeclaration(calledDeclaration))
                {
                    foreach (var declaration in declarations)
                    {
                        if (declaration != calledDeclaration && (!matches || IsClassDeclaration(declaration) || IsClassExpression(declaration)))
                        {
                            result.Add(declaration);
                        }
                    }
                }
                result.Add(calledDeclaration);
                declarations = result.ToArray();
            }
            return createDefinitionLocations(originSelectionRange, clientSupportsLink, declarations, reference, Feature.Definition);
        }
        finally
        {
            done();
        }
    }

    public (TypeDefinitionResponse, Exception) ProvideTypeDefinition(Context ctx, DocumentUri documentURI, Position position)
    {
        var caps = LsProtoUtil.GetClientCapabilities(ctx);
        bool clientSupportsLink = caps.TextDocument.TypeDefinition.LinkSupport;

        var (program, file) = getProgramAndFile(documentURI);
        var positions = converters.FromLSPPositionForSourceFile(file, position, Feature.TypeDefinition);
        var results = new List<TypeDefinitionResponse>(positions.Length);
        foreach (var mapped in positions)
        {
            if (mapped.Fidelity.IsSingleSegment())
            {
                results.Add(provideTypeDefinitionAtPosition(ctx, program, mapped.Script, mapped.Position, clientSupportsLink));
            }
        }
        return (combineDefinitionResponses(results, clientSupportsLink), null);
    }

    private TypeDefinitionResponse provideTypeDefinitionAtPosition(Context ctx, Program program, SourceFile file, int pos, bool clientSupportsLink)
    {
        var node = AstNavUtil.GetTouchingPropertyName(file, pos);
        if (node.Kind == Kind.SourceFile)
        {
            return default;
        }
        var (originSelectionRange, _) = createLspRangeFromNode(node, file);

        var (c, done) = program.GetTypeCheckerForFile(ctx, file);
        try
        {
            node = getDeclarationNameForKeyword(node);

            if (c.GetSymbolAtLocation(node) is { } symbol)
            {
                var symbolType = getTypeOfSymbolAtLocation(c, symbol, node);
                var declarations = getDeclarationsFromType(symbolType);
                if (c.GetFirstTypeArgumentFromKnownType(symbolType) is { } typeArgument)
                {
                    declarations = [.. getDeclarationsFromType(typeArgument), .. declarations];
                }
                if (declarations.Length != 0)
                {
                    return createDefinitionLocations(originSelectionRange, clientSupportsLink, declarations, null /*reference*/, Feature.TypeDefinition);
                }
                if ((symbol.Flags() & SymbolFlags.Value) == 0 && (symbol.Flags() & SymbolFlags.Type) != 0)
                {
                    return createDefinitionLocations(originSelectionRange, clientSupportsLink, symbol.Declarations(), null /*reference*/, Feature.TypeDefinition);
                }
            }

            return default;
        }
        finally
        {
            done();
        }
    }

    internal DefinitionResponse createDefinitionLocations(Range originSelectionRange, bool clientSupportsLink, Node[] declarations, refInfo reference, Feature feature)
    {
        var locations = new List<LocationLink>();
        var locationRanges = new HashSet<fileRange>();

        if (reference != null)
        {
            locations.Add(new LocationLink
            {
                OriginSelectionRange = originSelectionRange,
                TargetUri = LsConvUtil.FileNameToDocumentURI(reference.fileName),
                TargetRange = default,
                TargetSelectionRange = default,
            });
        }

        foreach (var decl in declarations ?? [])
        {
            var file = GetSourceFileOfNode(decl);
            if (decl.Kind == Kind.SourceFile && file.ContentMapper() != "")
            {
                if (locationRanges.Add(new fileRange(file, new TextRange(0, 0))))
                {
                    locations.Add(new LocationLink
                    {
                        OriginSelectionRange = originSelectionRange,
                        TargetUri = LsConvUtil.FileNameToDocumentURI(file.OriginalFileName()),
                    });
                }
                continue;
            }
            var name = GetNameOfDeclaration(decl) ?? decl;
            var nameRange = name.Kind == Kind.EmptyStatement
                ? new TextRange(name.Pos(), name.Pos())
                : createRangeFromNode(name, file);
            if (locationRanges.Add(new fileRange(file, nameRange)))
            {
                var contextNode = getContextNode(decl) ?? decl;
                var contextRange = toContextRange(nameRange, file, contextNode) ?? nameRange;
                if (!nameRange.ContainedBy(contextRange))
                {
                    contextRange = new TextRange(Math.Min(nameRange.Pos, contextRange.Pos), Math.Max(nameRange.End, contextRange.End));
                }
                var (targetSelectionLoc, selectionFidelity) = sourceFileRangeToLSPLocationForFeature(file, nameRange, feature);
                if (!selectionFidelity.IsSingleSegment())
                {
                    continue;
                }
                var (targetLoc, contextFidelity) = sourceFileRangeToLSPLocation(file, contextRange);
                if (contextFidelity.IsNone() || targetLoc.Uri != targetSelectionLoc.Uri || !lspRangeContains(targetLoc.Range, targetSelectionLoc.Range))
                {
                    targetLoc = targetSelectionLoc;
                }
                locations.Add(new LocationLink
                {
                    OriginSelectionRange = originSelectionRange,
                    TargetSelectionRange = targetSelectionLoc.Range,
                    TargetUri = targetLoc.Uri,
                    TargetRange = targetLoc.Range,
                });
            }
        }

        return clientSupportsLink ? locations.ToArray() : createLocationsFromLinks(locations);
    }

    private DefinitionResponse createLocationFromFileAndRange(SourceFile file, TextRange textRange, Feature feature)
    {
        var (mappedLocation, fidelity) = sourceFileRangeToLSPLocationForFeature(file, textRange, feature);
        return fidelity.IsNone() ? mappedLocation with { Range = default } : mappedLocation;
    }
}

public static partial class LanguageServiceUtil
{
    internal static DefinitionResponse combineDefinitionResponses(List<DefinitionResponse> results, bool links)
    {
        var locations = new List<Location>();
        var definitionLinks = new List<LocationLink>();
        var seen = new HashSet<Location>();
        void add(Location location, LocationLink link)
        {
            if (seen.Add(location))
            {
                locations.Add(location);
                definitionLinks.Add(link ?? new LocationLink { TargetUri = location.Uri, TargetRange = location.Range, TargetSelectionRange = location.Range });
            }
        }
        foreach (var result in results)
        {
            switch (result.Value)
            {
                case LocationLink[] resultLinks:
                    foreach (var link in resultLinks)
                    {
                        add(new Location { Uri = link.TargetUri, Range = link.TargetSelectionRange }, link);
                    }
                    break;
                case Location location:
                    add(location, null);
                    break;
                case Location[] resultLocations:
                    foreach (var location in resultLocations)
                    {
                        add(location, null);
                    }
                    break;
            }
        }
        return links ? definitionLinks.ToArray() : locations.ToArray();
    }

    internal static Node getDeclarationNameForKeyword(Node node)
    {
        if (node.Kind is >= Kind.FirstKeyword and <= Kind.LastKeyword)
        {
            if (IsVariableDeclarationList(node.Parent))
            {
                if (CoreUtil.FirstOrNil<Node>(node.Parent.AsVariableDeclarationList().Declarations.Nodes)?.Name() is { } name)
                {
                    return name;
                }
            }
            else if (node.Parent.DeclarationData() != null && node.Parent.Name() is { } name && node.Pos() < name.Pos())
            {
                return name;
            }
        }
        return node;
    }

    internal static bool lspRangeContains(Range outer, Range inner) =>
        LsProtoUtil.ComparePositions(outer.Start, inner.Start) <= 0 && LsProtoUtil.ComparePositions(inner.End, outer.End) <= 0;

    internal static DefinitionResponse createLocationsFromLinks(List<LocationLink> links)
    {
        var locations = new Location[links.Count];
        for (int i = 0; i < locations.Length; i++)
        {
            locations[i] = new Location { Uri = links[i].TargetUri, Range = links[i].TargetSelectionRange };
        }
        return locations;
    }

    /// <summary>Go returns nil instead of an empty array.</summary>
    internal static Node[] getDeclarationsFromLocation(Checker c, Node node)
    {
        if (IsIdentifier(node) && IsShorthandPropertyAssignment(node.Parent))
        {
            // Because name in short-hand property assignment has two different meanings: property name and property value,
            // using go-to-definition at such position should go to the variable declaration of the property value rather than
            // go to the declaration of the property name (in this case stay at the same position). However, if go-to-definition
            // is performed at the location of property access, we would like to go to definition of the property in the short-hand
            // assignment. This case and others are handled by the following code.
            // and the contextual type's property declarations
            return [.. c.GetResolvedSymbol(node)?.Declarations() ?? [], .. getDeclarationsFromObjectLiteralElement(c, node)];
        }

        if (IsPropertyName(node) && IsBindingElement(node.Parent) && IsObjectBindingPattern(node.Parent.Parent))
        {
            // If the node is the name of a BindingElement within an ObjectBindingPattern instead of just returning the
            // declaration of the symbol (which is itself), we should try to get to the original type of the
            // ObjectBindingPattern and return the property declaration for the referenced property.
            // For example:
            //      import('./foo').then(({ bar }) => undefined); => should navigate to the declaration in file "./foo"
            //
            //      function bar<T>(onfulfilled: (value: T) => void) { }
            //      interface Test { prop1: number }
            //      bar<Test>(({ prop1 }) => {});  => should navigate to prop1 in Test
            var bindingEl = node.Parent.AsBindingElement();
            if (bindingEl.DotDotDotToken == null && node == (bindingEl.PropertyName ?? node.Parent.Name())
                && TryGetTextOfPropertyName(node) is (var name, true))
            {
                var t = c.GetTypeAtLocation(node.Parent.Parent);
                var result = new List<Node>();
                foreach (var unionType in t.IsUnion() ? t.Types() : [t])
                {
                    result.AddRange(c.GetPropertyOfType(unionType, name)?.Declarations() ?? []);
                }
                return result.ToArray();
            }
        }

        node = getDeclarationNameForKeyword(node);
        if (c.GetSymbolAtLocation(node) is { } symbol)
        {
            if ((symbol.Flags() & SymbolFlags.Class) != 0 && (symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Variable)) == 0 && node.Kind == Kind.ConstructorKeyword)
            {
                symbol = symbol.Members().Get(InternalSymbolNameConstructor) ?? symbol;
            }
            if ((symbol.Flags() & SymbolFlags.Alias) != 0 && c.ResolveAlias(symbol) is (var resolved, true))
            {
                symbol = resolved;
            }
            var objectLiteralElementDeclarations = getDeclarationsFromObjectLiteralElement(c, node);
            if (objectLiteralElementDeclarations.Length > 0)
            {
                return objectLiteralElementDeclarations;
            }
            if (symbol.Declarations() is { Length: > 0 } declarations)
            {
                return declarations;
            }
        }
        return c.GetIndexSignaturesAtLocation(node) ?? [];
    }

    /// <summary>
    /// getDeclarationsFromObjectLiteralElement returns declarations from the contextual type
    /// of an object literal element, if available.
    /// </summary>
    internal static Node[] getDeclarationsFromObjectLiteralElement(Checker c, Node node)
    {
        var element = getContainingObjectLiteralElement(node);
        if (element == null)
        {
            return [];
        }

        var contextualType = c.GetContextualType(element.Parent, ContextFlags.None);
        if (contextualType == null)
        {
            return [];
        }

        var properties = c.GetPropertySymbolsFromContextualType(element, contextualType, false /*unionSymbolOk*/) ?? [];
        foreach (var p in properties)
        {
            if (p.ValueDeclaration() is { } declaration && IsObjectLiteralExpression(declaration.Parent) && IsObjectLiteralElement(declaration) && declaration.Name() == node)
            {
                if (c.GetContextualType(element.Parent, ContextFlags.IgnoreNodeInferences) is { } withoutNodeInferencesType
                    && c.GetPropertySymbolsFromContextualType(element, withoutNodeInferencesType, false /*unionSymbolOk*/) is { Length: > 0 } withoutNodeInferencesProperties)
                {
                    properties = withoutNodeInferencesProperties;
                }
                break;
            }
        }

        var result = new List<Node>();
        foreach (var prop in properties)
        {
            result.AddRange(prop.Declarations() ?? []);
        }
        return result.ToArray();
    }

    /// <summary>Returns a CallLikeExpression where `node` is the target being invoked.</summary>
    internal static Node getAncestorCallLikeExpression(Node node)
    {
        var target = FindAncestor(node, static n => !AstUtil.IsRightSideOfPropertyAccess(n));
        var callLike = target.Parent;
        return callLike != null && IsCallLikeExpression(callLike) && GetInvokedExpression(callLike) == target ? callLike : null;
    }

    internal static Node tryGetSignatureDeclaration(Checker typeChecker, Node node)
    {
        var callLike = getAncestorCallLikeExpression(node);
        var signature = callLike != null ? typeChecker.GetResolvedSignature(callLike) : null;
        // Don't go to a function type, go to the value having that type.
        return signature?.Declaration() is { } declaration && IsFunctionLike(declaration) && !IsFunctionTypeNode(declaration)
            ? declaration
            : null;
    }

    internal static bool isJsxConstructorLike(Node node) =>
        IsConstructorDeclaration(node) || IsConstructorTypeNode(node) || IsCallSignatureDeclaration(node) || IsConstructSignatureDeclaration(node);

    internal static bool symbolMatchesSignature(Symbol symbol, Node calledDeclaration)
    {
        if (symbol == null || calledDeclaration == null)
        {
            return false;
        }
        var calledSymbol = calledDeclaration.Symbol();
        if (symbol == calledSymbol || calledSymbol != null && symbol == calledSymbol.Parent())
        {
            return true;
        }
        var parent = calledDeclaration.Parent;
        return parent != null && (IsAssignmentExpression(parent, false /*excludeCompoundAssignment*/) ||
            !IsCallLikeExpression(parent) && CanHaveSymbol(parent) && symbol == parent.Symbol());
    }

    internal static Symbol getSymbolForOverriddenMember(Checker typeChecker, Node node)
    {
        var classElement = FindAncestor(node, IsClassElement);
        if (classElement?.Name() == null)
        {
            return null;
        }
        var baseDeclaration = FindAncestor(classElement, IsClassLike);
        if (baseDeclaration == null)
        {
            return null;
        }
        var baseTypeNode = GetClassExtendsHeritageElement(baseDeclaration);
        if (baseTypeNode == null)
        {
            return null;
        }
        var expression = SkipParentheses(baseTypeNode.Expression());
        var @base = IsClassExpression(expression) ? expression.Symbol() : typeChecker.GetSymbolAtLocation(expression);
        if (@base == null)
        {
            return null;
        }
        string name = GetTextOfPropertyName(classElement.Name());
        return typeChecker.GetPropertyOfType(
            HasStaticModifier(classElement) ? typeChecker.GetTypeOfSymbol(@base) : typeChecker.GetDeclaredTypeOfSymbol(@base),
            name);
    }

    internal static Type getTypeOfSymbolAtLocation(Checker c, Symbol symbol, Node node)
    {
        var t = c.GetTypeOfSymbolAtLocation(symbol, node);
        // If the type is just a function's inferred type, go-to-type should go to the return type instead since
        // go-to-definition takes you to the function anyway.
        if (t.Symbol() == symbol || t.Symbol() != null && symbol.ValueDeclaration() is { } declaration && IsVariableDeclaration(declaration) && declaration.Initializer() == t.Symbol().ValueDeclaration())
        {
            if (c.GetCallSignatures(t) is [var sig])
            {
                return c.GetReturnTypeOfSignature(sig);
            }
        }
        return t;
    }

    internal static Node[] getDeclarationsFromType(Type type)
    {
        var result = new List<Node>();
        foreach (var t in type.Distributed() ?? [])
        {
            foreach (var decl in t.Symbol()?.Declarations() ?? [])
            {
                if (!result.Contains(decl))
                {
                    result.Add(decl);
                }
            }
        }
        return result.ToArray();
    }
}
