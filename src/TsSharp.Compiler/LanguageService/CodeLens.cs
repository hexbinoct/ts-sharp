// Ported from TypeScript v7.1.2: tsc/internal/ls/codelens.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Localization;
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
    public (CodeLensesOrNull result, Exception err) ProvideCodeLenses(Context ctx, DocumentUri documentURI)
    {
        var (_, file) = getProgramAndFile(documentURI);

        var userPrefs = UserPreferences().CodeLensUserPreferences;
        if (!userPrefs.ReferencesCodeLensEnabled.IsTrue() && !userPrefs.ImplementationsCodeLensEnabled.IsTrue())
        {
            return (default, null);
        }

        var finder = new codeLensFinder(ctx, this, documentURI, userPrefs);
        finder.findIn(file);
        foreach (var projection in file.SupplementalSourceFiles() ?? [])
        {
            finder.findIn(projection);
        }
        return (finder.result.ToArray(), null);
    }

    private sealed class codeLensFinder(Context ctx, LanguageService ls, DocumentUri documentURI, CodeLensUserPreferences userPrefs)
    {
        private readonly Context ctx = ctx;
        private readonly CodeLensUserPreferences userPrefs = userPrefs;
        public readonly List<CodeLens> result = [];
        private readonly HashSet<(CodeLensKind, Range)> seen = [];
        private SourceFile projection;

        // Keeps track of the last symbol to avoid duplicating code lenses across overloads.
        private Symbol lastSymbol;

        public void findIn(SourceFile projection)
        {
            this.projection = projection;
            lastSymbol = null;
            new lensVisitor(this).Visit(projection);
        }

        private readonly struct lensVisitor(codeLensFinder finder) : INodeVisitor
        {
            public bool Visit(Node node)
            {
                if (finder.ctx.Err() != null)
                {
                    return true;
                }

                var currentSymbol = node.Symbol();
                if (finder.lastSymbol != currentSymbol)
                {
                    finder.lastSymbol = currentSymbol;

                    if (finder.userPrefs.ReferencesCodeLensEnabled.IsTrue() && isValidReferenceLensNode(node, finder.userPrefs))
                    {
                        finder.add(node, CodeLensKind.References);
                    }

                    if (finder.userPrefs.ImplementationsCodeLensEnabled.IsTrue() && isValidImplementationsCodeLensNode(node, finder.userPrefs))
                    {
                        finder.add(node, CodeLensKind.Implementations);
                    }
                }

                var savedLastSymbol = finder.lastSymbol;
                var self = this;
                node.ForEachChild(ref self);
                finder.lastSymbol = savedLastSymbol;
                return false;
            }
        }

        private void add(Node node, CodeLensKind kind)
        {
            if (ls.newCodeLensForNode(documentURI, projection, node, kind) is { } codeLens && seen.Add((kind, codeLens.Range)))
            {
                result.Add(codeLens);
            }
        }
    }

    /// <param name="showLocationsCommandName">The command of the client that shows the locations of a code lens, if it has one.</param>
    public (CodeLens result, Exception err) ResolveCodeLens(Context ctx, CodeLens codeLens, string showLocationsCommandName, CrossProjectOrchestrator orchestrator)
    {
        var uri = codeLens.Data.Uri;
        var textDoc = new TextDocumentIdentifier { Uri = uri };
        var (program, file) = getProgramAndFile(uri);
        file = sourceFileForSupplementalFileIndex(file, codeLens.Data.SupplementalFileIndex);
        if (file == null)
        {
            return (null, GoErrors.New("supplemental source file index not found: " + codeLens.Data.SupplementalFileIndex));
        }
        var locale = LocaleUtil.FromContext(ctx);
        Location[] locs = [];
        string lensTitle = "";
        if (codeLens.Data.Kind == CodeLensKind.References)
        {
            var (data, _) = provideSymbolsAndEntriesAtPosition(ctx, program, file, codeLens.Data.Position, false, false);
            var (referencesResp, err) = provideReferencesFromData(ctx, new ReferenceParams
            {
                TextDocument = textDoc,
                Position = codeLens.Range.Start,
                // Don't include the declaration in the references count.
                Context = new ReferenceContext { IncludeDeclaration = false },
            }, orchestrator, data);
            if (err != null)
            {
                return (null, err);
            }
            locs = referencesResp.Locations ?? [];
            lensTitle = locs.Length == 1 ? Diagnostics.X_1_reference.Localize(locale) : Diagnostics.X_0_references.Localize(locale, locs.Length);
        }
        else if (codeLens.Data.Kind == CodeLensKind.Implementations)
        {
            var (data, _) = provideSymbolsAndEntriesAtPosition(ctx, program, file, codeLens.Data.Position, false, true);
            var (implementations, err) = provideImplementationsFromData(
                ctx,
                new ImplementationParams { TextDocument = textDoc, Position = codeLens.Range.Start },
                // "Force" link support to be false so that we only get `Locations` back,
                // and don't include the "current" node in the results.
                new symbolEntryTransformOptions { requireLocationsResult = true, dropOriginNodes = true },
                orchestrator,
                data);
            if (err != null)
            {
                return (null, err);
            }
            locs = implementations.Locations ?? [];
            lensTitle = locs.Length == 1 ? Diagnostics.X_1_implementation.Localize(locale) : Diagnostics.X_0_implementations.Localize(locale, locs.Length);
        }

        var command = new Command { Title = lensTitle };
        if (locs.Length > 0 && showLocationsCommandName != null)
        {
            command.CommandName = showLocationsCommandName;
            command.Arguments = [uri, codeLens.Range.Start, locs];
        }

        codeLens.Command = command;
        return (codeLens, null);
    }

    private CodeLens newCodeLensForNode(DocumentUri fileUri, SourceFile file, Node node, CodeLensKind kind)
    {
        int pos = ScannerUtil.SkipTrivia(file.Text(), (node.Name() ?? node).Pos());
        var (lspRange, fidelity) = converters.ToLSPRangeForFeature(file, new TextRange(pos, node.End()), Feature.CodeLens);
        if (fidelity.IsNone())
        {
            return null;
        }

        return new CodeLens
        {
            Range = lspRange,
            Data = new CodeLensData
            {
                Kind = kind,
                Uri = fileUri,
                Position = pos,
                SupplementalFileIndex = supplementalFileIndex(file),
            },
        };
    }
}

public static partial class LanguageServiceUtil
{
    internal static bool isValidImplementationsCodeLensNode(Node node, CodeLensUserPreferences userPrefs)
    {
        switch (node.Kind)
        {
            // Always show on interfaces
            case Kind.InterfaceDeclaration:
                // TODO: ast.KindTypeAliasDeclaration?
                return true;

            // If configured, show on interface methods
            case Kind.MethodSignature:
                return userPrefs.ImplementationsCodeLensShowOnInterfaceMethods.IsTrue() && node.Parent.Kind == Kind.InterfaceDeclaration;

            // If configured, show on all class methods - but not private ones.
            case Kind.MethodDeclaration when userPrefs.ImplementationsCodeLensShowOnAllClassMethods.IsTrue() && node.Parent.Kind == Kind.ClassDeclaration:
                return !HasModifier(node, ModifierFlags.Private) && node.Name().Kind != Kind.PrivateIdentifier;

            // Always show on abstract classes/properties/methods
            case Kind.MethodDeclaration:
            case Kind.ClassDeclaration:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.PropertyDeclaration:
                return HasModifier(node, ModifierFlags.Abstract);
        }

        return false;
    }

    internal static bool isValidReferenceLensNode(Node node, CodeLensUserPreferences userPrefs)
    {
        switch (node.Kind)
        {
            case Kind.FunctionDeclaration when userPrefs.ReferencesCodeLensShowOnAllFunctions.IsTrue():
                return true;

            case Kind.FunctionDeclaration:
            case Kind.VariableDeclaration:
                return (GetCombinedModifierFlags(node) & ModifierFlags.Export) != 0;

            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.EnumDeclaration:
            case Kind.EnumMember:
                return true;

            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
                // Don't show if child and parent have same start
                // For https://github.com/microsoft/vscode/issues/90396
                // !!!

                return node.Parent.Kind is Kind.ClassDeclaration or Kind.InterfaceDeclaration or Kind.TypeLiteral;
        }

        return false;
    }
}
