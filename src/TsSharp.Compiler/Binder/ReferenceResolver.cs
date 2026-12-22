// Ported from TypeScript v7.1.2: tsc/internal/binder/referenceresolver.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.Binding;

public interface ReferenceResolver
{
    Node GetReferencedExportContainer(Node node, bool prefixLocals);
    Node GetReferencedImportDeclaration(Node node);
    Node GetReferencedValueDeclaration(Node node);
    Node[] GetReferencedValueDeclarations(Node node);
    string GetElementAccessExpressionName(ElementAccessExpression expression);
    Node GetReferencedMemberValueDeclaration(Node node);
}

/// <summary>Go: the type of <c>ReferenceResolverHooks.ResolveName</c>.</summary>
public delegate Symbol ResolveNameFunc(Node location, string name, SymbolFlags meaning, Message nameNotFoundMessage, bool isUse, bool excludeGlobals);

public struct ReferenceResolverHooks
{
    public ResolveNameFunc ResolveName;
    public Func<Node, Symbol> GetResolvedSymbol;
    public Func<Symbol, Symbol> GetMergedSymbol;
    public Func<Symbol, Symbol> GetParentOfSymbol;
    public Func<Node, Symbol> GetSymbolOfDeclaration;
    public Func<Symbol, SymbolFlags, Node> GetTypeOnlyAliasDeclaration;
    public Func<Symbol, Symbol> GetExportSymbolOfValueSymbolIfExported;
    public Func<ElementAccessExpression, (string name, bool ok)> GetElementAccessExpressionName;
}

internal sealed class referenceResolver : ReferenceResolver
{
    internal NameResolver resolver;
    internal CompilerOptions options;
    internal ReferenceResolverHooks hooks;

    internal Symbol getResolvedSymbol(Node node)
    {
        if (node != null)
        {
            if (hooks.GetResolvedSymbol != null)
            {
                return hooks.GetResolvedSymbol(node);
            }
        }
        return null;
    }

    internal Symbol getMergedSymbol(Symbol symbol)
    {
        if (symbol != null)
        {
            if (hooks.GetMergedSymbol != null)
            {
                return hooks.GetMergedSymbol(symbol);
            }
            return symbol;
        }
        return null;
    }

    internal Symbol getParentOfSymbol(Symbol symbol)
    {
        if (symbol != null)
        {
            if (hooks.GetParentOfSymbol != null)
            {
                return hooks.GetParentOfSymbol(symbol);
            }
            return symbol.Parent();
        }
        return null;
    }

    internal Symbol getSymbolOfDeclaration(Node declaration)
    {
        if (declaration != null)
        {
            if (hooks.GetSymbolOfDeclaration != null)
            {
                return hooks.GetSymbolOfDeclaration(declaration);
            }
            return declaration.Symbol();
        }
        return null;
    }

    internal Symbol getReferencedValueSymbol(Node reference, bool startInDeclarationContainer)
    {
        var resolvedSymbol = getResolvedSymbol(reference);
        if (resolvedSymbol != null)
        {
            return resolvedSymbol;
        }

        var location = reference;
        if (startInDeclarationContainer && reference.Parent != null && IsDeclaration(reference.Parent) && reference.Parent.Name() == reference)
        {
            location = GetDeclarationContainer(reference.Parent);
        }

        if (hooks.ResolveName != null)
        {
            return hooks.ResolveName(location, reference.Text(), SymbolFlags.ExportValue | SymbolFlags.Value | SymbolFlags.Alias, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/);
        }

        if (resolver == null)
        {
            resolver = new NameResolver
            {
                CompilerOptions = options,
            };
        }

        return resolver.Resolve(location, reference.Text(), SymbolFlags.ExportValue | SymbolFlags.Value | SymbolFlags.Alias, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/);
    }

    internal bool isTypeOnlyAliasDeclaration(Symbol symbol)
    {
        if (symbol != null)
        {
            if (hooks.GetTypeOnlyAliasDeclaration != null)
            {
                return hooks.GetTypeOnlyAliasDeclaration(symbol, SymbolFlags.Value) != null;
            }

            var node = getDeclarationOfAliasSymbol(symbol);
            while (node != null)
            {
                switch (node.Kind)
                {
                    case Kind.ImportEqualsDeclaration:
                    case Kind.ExportDeclaration:
                        return node.IsTypeOnly();
                    case Kind.ImportClause:
                    case Kind.ImportSpecifier:
                    case Kind.ExportSpecifier:
                        if (node.IsTypeOnly())
                        {
                            return true;
                        }
                        node = node.Parent;
                        continue;
                    case Kind.NamedImports:
                    case Kind.NamedExports:
                        node = node.Parent;
                        continue;
                }
                break;
            }
        }
        return false;
    }

    internal Node getDeclarationOfAliasSymbol(Symbol symbol) => CoreUtil.FindLast<Node>(symbol.Declarations(), IsAliasSymbolDeclaration);

    internal Symbol getExportSymbolOfValueSymbolIfExported(Symbol symbol)
    {
        if (symbol != null)
        {
            if (hooks.GetExportSymbolOfValueSymbolIfExported != null)
            {
                return hooks.GetExportSymbolOfValueSymbolIfExported(symbol);
            }
            if ((symbol.Flags() & SymbolFlags.ExportValue) != 0 && symbol.ExportSymbol() != null)
            {
                symbol = symbol.ExportSymbol();
            }
            return getMergedSymbol(symbol);
        }
        return null;
    }

    public Node GetReferencedExportContainer(Node node, bool prefixLocals) /*SourceFile|ModuleDeclaration|EnumDeclaration*/
    {
        // When resolving the export for the name of a module or enum
        // declaration, we need to start resolution at the declaration's container.
        // Otherwise, we could incorrectly resolve the export as the
        // declaration if it contains an exported member with the same name.
        var startInDeclarationContainer = node.Parent != null && (node.Parent.Kind == Kind.ModuleDeclaration || node.Parent.Kind == Kind.EnumDeclaration) && node == node.Parent.Name();
        var symbol = getReferencedValueSymbol(node, startInDeclarationContainer);
        if (symbol != null)
        {
            if ((symbol.Flags() & SymbolFlags.ExportValue) != 0)
            {
                // If we reference an exported entity within the same module declaration, then whether
                // we prefix depends on the kind of entity. SymbolFlags.ExportHasLocal encompasses all the
                // kinds that we do NOT prefix.
                var exportSymbol = getMergedSymbol(symbol.ExportSymbol());
                if (!prefixLocals && (exportSymbol.Flags() & SymbolFlags.ExportHasLocal) != 0 && (exportSymbol.Flags() & SymbolFlags.Variable) == 0)
                {
                    return null;
                }
                symbol = exportSymbol;
            }
            var parentSymbol = getParentOfSymbol(symbol);
            if (parentSymbol != null)
            {
                if ((parentSymbol.Flags() & SymbolFlags.ValueModule) != 0 && parentSymbol.ValueDeclaration() != null && parentSymbol.ValueDeclaration().Kind == Kind.SourceFile)
                {
                    var symbolFile = parentSymbol.ValueDeclaration().AsSourceFile();
                    var referenceFile = GetSourceFileOfNode(node);
                    // If `node` accesses an export and that export isn't in the same file, then symbol is a namespace export, so return nil.
                    var symbolIsUmdExport = symbolFile != referenceFile;
                    if (symbolIsUmdExport)
                    {
                        return null;
                    }
                    return symbolFile.AsNode();
                }
                return FindAncestor(node.Parent, (r: this, parentSymbol), static (s, n) => (n.Kind == Kind.ModuleDeclaration || n.Kind == Kind.EnumDeclaration) && s.r.getSymbolOfDeclaration(n) == s.parentSymbol);
            }
        }

        return null;
    }

    public Node GetReferencedImportDeclaration(Node node)
    {
        var symbol = getReferencedValueSymbol(node, false /*startInDeclarationContainer*/);
        if (symbol != null)
        {
            // We should only get the declaration of an alias if there isn't a local value
            // declaration for the symbol
            if (IsNonLocalAlias(symbol, SymbolFlags.Value /*excludes*/) && !isTypeOnlyAliasDeclaration(symbol))
            {
                return getDeclarationOfAliasSymbol(symbol);
            }
        }

        return null;
    }

    public Node GetReferencedValueDeclaration(Node node)
    {
        var symbol = getReferencedValueSymbol(node, false /*startInDeclarationContainer*/);
        if (symbol != null)
        {
            return getExportSymbolOfValueSymbolIfExported(symbol).ValueDeclaration();
        }
        return null;
    }

    public Node[] GetReferencedValueDeclarations(Node node)
    {
        List<Node> declarations = null;
        var symbol = getReferencedValueSymbol(node, false /*startInDeclarationContainer*/);
        if (symbol != null)
        {
            symbol = getExportSymbolOfValueSymbolIfExported(symbol);
            var decls = symbol.Declarations();
            if (decls != null)
            {
                foreach (var declaration in decls)
                {
                    switch (declaration.Kind)
                    {
                        case Kind.VariableDeclaration:
                        case Kind.Parameter:
                        case Kind.BindingElement:
                        case Kind.PropertyDeclaration:
                        case Kind.PropertyAssignment:
                        case Kind.ShorthandPropertyAssignment:
                        case Kind.EnumMember:
                        case Kind.ObjectLiteralExpression:
                        case Kind.FunctionDeclaration:
                        case Kind.FunctionExpression:
                        case Kind.ArrowFunction:
                        case Kind.ClassDeclaration:
                        case Kind.ClassExpression:
                        case Kind.EnumDeclaration:
                        case Kind.MethodDeclaration:
                        case Kind.GetAccessor:
                        case Kind.SetAccessor:
                        case Kind.ModuleDeclaration:
                            (declarations ??= new List<Node>()).Add(declaration);
                            break;
                    }
                }
            }
        }
        return declarations?.ToArray();
    }

    public string GetElementAccessExpressionName(ElementAccessExpression expression)
    {
        if (expression != null)
        {
            if (hooks.GetElementAccessExpressionName != null)
            {
                var (name, ok) = hooks.GetElementAccessExpressionName(expression);
                if (ok)
                {
                    return name;
                }
            }
        }
        return "";
    }

    public Node GetReferencedMemberValueDeclaration(Node node)
    {
        // member references are `this.something` or `this[something]`, so should always simply have a resolved symbol
        var s = getResolvedSymbol(node);
        if (s == null && node.Symbol() != null)
        {
            // might be a declaration instead of a ref, get the merged declaration symbol
            s = getMergedSymbol(node.Symbol());
        }
        if (s == null)
        {
            return null;
        }
        return getExportSymbolOfValueSymbolIfExported(s).ValueDeclaration();
    }
}

public static partial class BinderUtil
{
    public static ReferenceResolver NewReferenceResolver(CompilerOptions options, ReferenceResolverHooks hooks) =>
        new referenceResolver
        {
            options = options,
            hooks = hooks,
        };
}
