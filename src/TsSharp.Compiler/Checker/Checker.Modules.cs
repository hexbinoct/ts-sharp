// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 14983-17448: import/export specifier targets,
// synthetic defaults, external module resolution, ambient and pattern ambient modules, ES module symbols, alias targets,
// entity name resolution, late binding of members and exports, export * resolution, alias resolution, symbol flags,
// types of symbols, variable-like declarations, initializers, binding pattern padding, func/class/enum/module types)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Module;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Symbol getTargetOfImportSpecifier(Node node)
    {
        var name = node.PropertyNameOrName();
        if (AstUtil.IsImportSpecifier(node) && AstUtil.ModuleExportNameIsDefault(name))
        {
            var specifier = getModuleSpecifierForImportOrExport(node);
            if (specifier != null)
            {
                var moduleSymbol = resolveExternalModuleName(node, specifier, false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node.Parent.Parent.Parent)));
                if (moduleSymbol != null)
                {
                    return getTargetOfModuleDefault(moduleSymbol, node, true /*dontResolveAlias*/);
                }
            }
        }
        var root = node.Parent.Parent.Parent; // ImportDeclaration
        if (AstUtil.IsBindingElement(node))
        {
            root = AstUtil.GetRootDeclaration(node);
        }
        var resolved = getExternalModuleMember(root, node, true /*dontResolveAlias*/);
        markSymbolOfAliasDeclarationIfTypeOnly(node, null);
        return resolved;
    }

    internal Symbol getExternalModuleMember(Node node, Node specifier, bool dontResolveAlias)
    {
        // node is ImportDeclaration | ExportDeclaration | VariableDeclaration
        // specifier is ImportSpecifier | ExportSpecifier | BindingElement | PropertyAccessExpression
        var moduleSpecifier = getExternalModuleRequireArgument(node);
        if (moduleSpecifier == null)
        {
            moduleSpecifier = AstUtil.GetExternalModuleName(node);
        }
        Node attributes = null;
        if (AstUtil.HasImportAttributes(node))
        {
            attributes = AstUtil.GetImportAttributes(node);
        }
        var importAttributesType = getTypeFromImportAttributes(attributes);
        var moduleSymbol = resolveExternalModuleName(node, moduleSpecifier, false /*ignoreErrors*/, importAttributesType);
        Node name;
        if (!AstUtil.IsPropertyAccessExpression(specifier))
        {
            name = specifier.PropertyNameOrName();
        }
        else
        {
            name = specifier.Name();
        }
        if (!AstUtil.IsIdentifier(name) && !AstUtil.IsStringLiteral(name))
        {
            return null;
        }
        var nameText = name.Text();
        var targetSymbol = resolveESModuleSymbol(moduleSymbol, specifier, moduleSpecifier, false /*dontRecursivelyResolve*/);
        if (targetSymbol != null)
        {
            // Note: The empty string is a valid module export name:
            //
            //   import { "" as foo } from "./foo";
            //   export { foo as "" };
            //
            if (nameText != "" || name.Kind == Kind.StringLiteral)
            {
                if (isShorthandAmbientModuleSymbol(moduleSymbol))
                {
                    return moduleSymbol;
                }
                Symbol symbolFromVariable;
                // First check if module was specified with "export=". If so, get the member from the resolved type
                if (moduleSymbol != null && moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportEquals) != null)
                {
                    symbolFromVariable = getPropertyOfTypeEx(getTypeOfSymbol(targetSymbol), nameText, true /*skipObjectFunctionPropertyAugment*/, false /*includeTypeOnlyMembers*/);
                }
                else
                {
                    symbolFromVariable = getPropertyOfVariable(targetSymbol, nameText);
                }
                // if symbolFromVariable is export - get its final target
                symbolFromVariable = resolveSymbolEx(symbolFromVariable, dontResolveAlias);
                var exportContainer = targetSymbol;
                if (moduleSymbol != null && moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportEquals) != null)
                {
                    // For `export =` modules, supplemental type/namespace exports live on the original module symbol.
                    exportContainer = moduleSymbol;
                }
                var symbolFromModule = getExportOfModule(exportContainer, nameText, specifier, dontResolveAlias);
                if (symbolFromModule == null && nameText == AstUtil.InternalSymbolNameDefault)
                {
                    var file = CoreUtil.Find(moduleSymbol.Declarations(), AstUtil.IsSourceFile);
                    if (isOnlyImportableAsDefault(moduleSpecifier, moduleSymbol, importAttributesType) || canHaveSyntheticDefault(file, moduleSymbol, dontResolveAlias, moduleSpecifier))
                    {
                        symbolFromModule = resolveExternalModuleSymbol(moduleSymbol, dontResolveAlias);
                        if (symbolFromModule == null)
                        {
                            symbolFromModule = resolveSymbolEx(moduleSymbol, dontResolveAlias);
                        }
                    }
                }
                var symbol = symbolFromVariable;
                if (symbolFromModule != null)
                {
                    symbol = symbolFromModule;
                    if (symbolFromVariable != null)
                    {
                        symbol = combineValueAndTypeSymbols(symbolFromVariable, symbolFromModule);
                    }
                }
                if (AstUtil.IsImportOrExportSpecifier(specifier) && isOnlyImportableAsDefault(moduleSpecifier, moduleSymbol, importAttributesType) && nameText != AstUtil.InternalSymbolNameDefault)
                {
                    error(name, Diagnostics.Named_imports_from_a_JSON_file_into_an_ECMAScript_module_are_not_allowed_when_module_is_set_to_0, moduleKind.String());
                }
                else if (symbol == null)
                {
                    errorNoModuleMemberSymbol(moduleSymbol, targetSymbol, node, name);
                }
                return symbol;
            }
        }
        return null;
    }

    internal Symbol getPropertyOfVariable(Symbol symbol, string name)
    {
        if ((symbol.Flags() & SymbolFlags.Variable) != 0)
        {
            var typeAnnotation = symbol.ValueDeclaration().Type();
            if (typeAnnotation != null)
            {
                return resolveSymbol(getPropertyOfType(getTypeFromTypeNode(typeAnnotation), name));
            }
        }
        return null;
    }

    // This function creates a synthetic symbol that combines the value side of one symbol with the
    // type/namespace side of another symbol. Consider this example:
    //
    //	declare module graphics {
    //	    interface Point {
    //	        x: number;
    //	        y: number;
    //	    }
    //	}
    //	declare var graphics: {
    //	    Point: new (x: number, y: number) => graphics.Point;
    //	}
    //	declare module "graphics" {
    //	    export = graphics;
    //	}
    //
    // An 'import { Point } from "graphics"' needs to create a symbol that combines the value side 'Point'
    // property with the type/namespace side interface 'Point'.
    internal Symbol combineValueAndTypeSymbols(Symbol valueSymbol, Symbol typeSymbol)
    {
        if (valueSymbol == unknownSymbol && typeSymbol == unknownSymbol)
        {
            return unknownSymbol;
        }
        if ((typeSymbol.Flags() & SymbolFlags.Value) != 0)
        {
            return typeSymbol;
        }
        if ((valueSymbol.Flags() & (SymbolFlags.Type | SymbolFlags.Namespace)) != 0)
        {
            return valueSymbol;
        }
        var result = newSymbol(valueSymbol.Flags() | typeSymbol.Flags(), valueSymbol.Name());
        Debug.Assert(len(valueSymbol.Declarations()) > 0 || len(typeSymbol.Declarations()) > 0);
        result.SetDeclarations(combineValueAndTypeSymbols_compact(valueSymbol.Declarations(), typeSymbol.Declarations()));
        result.SetParent(valueSymbol.Parent());
        if (result.Parent() == null)
        {
            result.SetParent(typeSymbol.Parent());
        }
        result.SetValueDeclaration(valueSymbol.ValueDeclaration());
        result.SetMembers(typeSymbol.Members().Clone(), symbolExtraArena);
        result.SetExports(valueSymbol.Exports().Clone(), symbolExtraArena);
        return result;
    }

    // Go: slices.Compact(slices.Concat(a, b)) (drops consecutive duplicates).
    private static Node[] combineValueAndTypeSymbols_compact(Node[] a, Node[] b)
    {
        var all = new List<Node>(len(a) + len(b));
        foreach (var n in a ?? [])
        {
            if (all.Count == 0 || all[all.Count - 1] != n)
            {
                all.Add(n);
            }
        }
        foreach (var n in b ?? [])
        {
            if (all.Count == 0 || all[all.Count - 1] != n)
            {
                all.Add(n);
            }
        }
        return all.ToArray();
    }

    internal Symbol getExportOfModule(Symbol symbol, string nameText, Node specifier, bool dontResolveAlias)
    {
        if ((symbol.Flags() & SymbolFlags.Module) != 0)
        {
            var exportSymbol = getExportsOfSymbol(symbol).Get(nameText);
            var resolved = resolveSymbolEx(exportSymbol, dontResolveAlias);
            Node exportStarDeclaration = null;
            moduleSymbolLinks.Get(symbol).typeOnlyExportStarMap?.TryGetValue(nameText, out exportStarDeclaration);
            markSymbolOfAliasDeclarationIfTypeOnly(specifier, exportStarDeclaration);
            return resolved;
        }
        return null;
    }

    internal bool isOnlyImportableAsDefault(Node usage, Symbol resolvedModule, Type importAttributesType)
    {
        // In Node.js, JSON modules don't get named exports
        if (ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext)
        {
            var usageMode = getEmitSyntaxForModuleSpecifierExpression(usage);
            if (usageMode == ModuleKind.ESNext)
            {
                if (resolvedModule == null)
                {
                    resolvedModule = resolveExternalModuleName(usage, usage, true /*ignoreErrors*/, importAttributesType);
                }
                SourceFile targetFile = null;
                if (resolvedModule != null)
                {
                    targetFile = AstUtil.GetSourceFileOfModule(resolvedModule);
                }
                return targetFile != null && (AstUtil.IsJsonSourceFile(targetFile) || targetFile.FileName().DeclarationFileExtension() == ".d.json.ts");
            }
        }
        return false;
    }

    internal bool canHaveSyntheticDefault(Node file, Symbol moduleSymbol, bool dontResolveAlias, Node usage)
    {
        ModuleKind usageMode = default;
        if (file != null)
        {
            usageMode = getEmitSyntaxForModuleSpecifierExpression(usage);
        }
        if (file != null && usageMode != ModuleKind.None)
        {
            var targetMode = program.GetImpliedNodeFormatForEmit(file.AsSourceFile());
            if (usageMode == ModuleKind.ESNext && targetMode == ModuleKind.CommonJS && ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext)
            {
                // In Node.js, CommonJS modules always have a synthetic default when imported into ESM
                return true;
            }
            if (usageMode == ModuleKind.ESNext && targetMode == ModuleKind.ESNext)
            {
                // No matter what the `module` setting is, if we're confident that both files
                // are ESM, there cannot be a synthetic default.
                return false;
            }
            // For other files (not node16/nodenext with impliedNodeFormat), check if we can determine
            // the module format from project references
            if (targetMode == ModuleKind.None && file.AsSourceFile().IsDeclarationFile)
            {
                // Try to get the project reference - try both source file mapping and output file mapping
                // since declaration files can be mapped either way depending on how they're resolved
                if (program.GetRedirectForResolution(file.AsSourceFile()) != null || program.GetProjectReferenceFromOutputDts(file.AsSourceFile().PathKey()) != null)
                {
                    // This is a declaration file from a project reference, so we can determine
                    // its module format from the referenced project's options
                    var targetModuleKind = program.GetEmitModuleFormatOfFile(file.AsSourceFile());
                    if (usageMode == ModuleKind.ESNext && ModuleKind.ES2015 <= targetModuleKind && targetModuleKind <= ModuleKind.ESNext)
                    {
                        return false;
                    }
                }
            }
        }
        // Declaration files (and ambient modules)
        if (file == null || file.AsSourceFile().IsDeclarationFile)
        {
            // Definitely cannot have a synthetic default if they have a syntactic default member specified
            var defaultExportSymbol = resolveExportByName(moduleSymbol, AstUtil.InternalSymbolNameDefault, null /*sourceNode*/, true /*dontResolveAlias*/); // Dont resolve alias because we want the immediately exported symbol's declaration
            if (defaultExportSymbol != null && CoreUtil.Some(defaultExportSymbol.Declarations(), isSyntacticDefault))
            {
                return false;
            }
            // It _might_ still be incorrect to assume there is no __esModule marker on the import at runtime, even if there is no `default` member
            // So we check a bit more,
            if (resolveExportByName(moduleSymbol, "__esModule", null /*sourceNode*/, dontResolveAlias) != null)
            {
                // If there is an `__esModule` specified in the declaration (meaning someone explicitly added it or wrote it in their code),
                // it definitely is a module and does not have a synthetic default
                return false;
            }
            // There are _many_ declaration files not written with esmodules in mind that still get compiled into a format with __esModule set
            // Meaning there may be no default at runtime - however to be on the permissive side, we allow access to a synthetic default member
            // as there is no marker to indicate if the accompanying JS has `__esModule` or not, or is even native esm
            return true;
        }
        // TypeScript files never have a synthetic default (as they are always emitted with an __esModule marker) _unless_ they contain an export= statement
        if (!AstUtil.IsInJSFile(file))
        {
            return hasExportAssignmentSymbol(moduleSymbol);
        }

        // JS files have a synthetic default if they do not contain ES2015+ module syntax (export = is not valid in js) _and_ do not have an __esModule marker
        return (file.AsSourceFile().ExternalModuleIndicator == null || file.AsSourceFile().ExternalModuleIndicator == file) && resolveExportByName(moduleSymbol, "__esModule", null /*sourceNode*/, dontResolveAlias) == null;
    }

    internal ModuleKind getEmitSyntaxForModuleSpecifierExpression(Node usage)
    {
        if (AstUtil.IsStringLiteralLike(usage))
        {
            return program.GetEmitSyntaxForUsageLocation(AstUtil.GetSourceFileOfNode(usage), usage);
        }
        return ModuleKind.None;
    }

    internal void errorNoModuleMemberSymbol(Symbol moduleSymbol, Symbol targetSymbol, Node node, Node name)
    {
        if (compilerOptions.NoCheck.IsTrue())
        {
            return;
        }
        var moduleName = getFullyQualifiedName(moduleSymbol, node);
        var declarationName = ScannerUtil.DeclarationNameToString(name);
        Symbol suggestion = null;
        if (AstUtil.IsIdentifier(name))
        {
            suggestion = getSuggestedSymbolForNonexistentModule(name, targetSymbol);
        }
        if (suggestion != null)
        {
            var suggestionName = symbolToString(suggestion);
            var diagnostic = error(name, Diagnostics.X_0_has_no_exported_member_named_1_Did_you_mean_2, moduleName, declarationName, suggestionName);
            if (suggestion.ValueDeclaration() != null)
            {
                diagnostic.AddRelatedInfo(createDiagnosticForNode(suggestion.ValueDeclaration(), Diagnostics.X_0_is_declared_here, suggestionName));
            }
        }
        else
        {
            if (moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameDefault) != null)
            {
                error(name, Diagnostics.Module_0_has_no_exported_member_1_Did_you_mean_to_use_import_1_from_0_instead, moduleName, declarationName);
            }
            else
            {
                reportNonExportedMember(name, declarationName, moduleSymbol, moduleName);
            }
        }
    }

    internal void reportNonExportedMember(Node name, string declarationName, Symbol moduleSymbol, string moduleName)
    {
        Symbol localSymbol = null;
        var locals = moduleSymbol.ValueDeclaration().Locals();
        if (locals != null)
        {
            localSymbol = locals.Get(name.Text());
        }
        var exports = moduleSymbol.Exports();
        if (localSymbol != null)
        {
            var exportedEqualsSymbol = exports.Get(AstUtil.InternalSymbolNameExportEquals);
            if (exportedEqualsSymbol != null)
            {
                if (getSymbolIfSameReference(exportedEqualsSymbol, localSymbol) != null)
                {
                    reportInvalidImportEqualsExportMember(name, declarationName, moduleName);
                }
                else
                {
                    error(name, Diagnostics.Module_0_has_no_exported_member_1, moduleName, declarationName);
                }
            }
            else
            {
                Symbol exportedSymbol = null;
                foreach (var (_, symbol) in exports.All())
                {
                    if (getSymbolIfSameReference(symbol, localSymbol) != null)
                    {
                        exportedSymbol = symbol;
                        break;
                    }
                }
                Diagnostic diagnostic;
                if (exportedSymbol != null)
                {
                    diagnostic = error(name, Diagnostics.Module_0_declares_1_locally_but_it_is_exported_as_2, moduleName, declarationName, symbolToString(exportedSymbol));
                }
                else
                {
                    diagnostic = error(name, Diagnostics.Module_0_declares_1_locally_but_it_is_not_exported, moduleName, declarationName);
                }
                var decls = localSymbol.Declarations() ?? [];
                for (var i = 0; i < decls.Length; i++)
                {
                    diagnostic.AddRelatedInfo(createDiagnosticForNode(decls[i], CoreUtil.IfElse(i == 0, Diagnostics.X_0_is_declared_here, Diagnostics.X_and_here), declarationName));
                }
            }
        }
        else
        {
            error(name, Diagnostics.Module_0_has_no_exported_member_1, moduleName, declarationName);
        }
    }

    internal void reportInvalidImportEqualsExportMember(Node name, string declarationName, string moduleName)
    {
        if (moduleKind >= ModuleKind.ES2015)
        {
            error(name, Diagnostics.X_0_can_only_be_imported_by_using_a_default_import, declarationName);
        }
        else if (AstUtil.IsInJSFile(name))
        {
            error(name, Diagnostics.X_0_can_only_be_imported_by_using_a_require_call_or_by_using_a_default_import, declarationName);
        }
        else
        {
            error(name, Diagnostics.X_0_can_only_be_imported_by_using_import_1_require_2_or_a_default_import, declarationName, declarationName, moduleName);
        }
    }

    internal Symbol getTargetOfExportSpecifier(Node node, SymbolFlags meaning, bool dontResolveAlias)
    {
        var name = node.PropertyNameOrName();
        if (AstUtil.ModuleExportNameIsDefault(name))
        {
            var specifier = getModuleSpecifierForImportOrExport(node);
            if (specifier != null)
            {
                var moduleSymbol = resolveExternalModuleName(node, specifier, false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node.Parent.Parent)));
                if (moduleSymbol != null)
                {
                    return getTargetOfModuleDefault(moduleSymbol, node, dontResolveAlias);
                }
            }
        }
        var exportDeclaration = node.Parent.Parent;
        Symbol resolved;
        if (exportDeclaration.ModuleSpecifier() != null)
        {
            resolved = getExternalModuleMember(exportDeclaration, node, dontResolveAlias);
        }
        else if (AstUtil.IsStringLiteral(name))
        {
            resolved = null;
        }
        else
        {
            resolved = resolveEntityName(name, meaning, false /*ignoreErrors*/, dontResolveAlias, null /*location*/);
        }
        markSymbolOfAliasDeclarationIfTypeOnly(node, null);
        return resolved;
    }

    internal Symbol getTargetOfExportAssignment(Node node)
    {
        // An `export =` / `export default` inside a namespace/module block is a grammar error;
        // checkExportAssignment reports it and returns without resolving the expression. Mirror that
        // bail-out here (using the same container computation) so that alias resolution triggered by
        // the emit resolver does not resolve — and report "Cannot find name" diagnostics on — the
        // expression, which would produce diagnostics inconsistent with checking.
        if (isContainedByNamespace(node))
        {
            return null;
        }
        var resolved = getTargetOfAliasLikeExpression(node.Expression());
        markSymbolOfAliasDeclarationIfTypeOnly(node, null);
        return resolved;
    }

    internal Symbol getTargetOfBinaryExpression(Node node)
    {
        var resolved = getTargetOfAliasLikeExpression(node.AsBinaryExpression().Right);
        markSymbolOfAliasDeclarationIfTypeOnly(node, null);
        return resolved;
    }

    internal Symbol getTargetOfAliasLikeExpression(Node expression)
    {
        if (AstUtil.IsClassExpression(expression))
        {
            return checkExpressionCached(expression).symbol;
        }
        if (!AstUtil.IsEntityName(expression) && !AstUtil.IsEntityNameExpression(expression))
        {
            return null;
        }
        var aliasLike = resolveEntityName(expression, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace, true /*ignoreErrors*/, true /*dontResolveAlias*/, null /*location*/);
        if (aliasLike != null)
        {
            return aliasLike;
        }
        checkExpressionCached(expression);
        return getResolvedSymbolOrNil(expression);
    }

    internal Symbol getTargetOfNamespaceExportDeclaration(Node node)
    {
        if (AstUtil.CanHaveSymbol(node.Parent))
        {
            var resolved = resolveExternalModuleSymbol(node.Parent.Symbol(), true /*dontResolveAlias*/);
            markSymbolOfAliasDeclarationIfTypeOnly(node, null);
            return resolved;
        }
        return null;
    }

    internal Symbol getTargetOfAccessExpression(Node node)
    {
        if (AstUtil.IsBinaryExpression(node.Parent))
        {
            var expr = node.Parent.AsBinaryExpression();
            if (expr.Left == node && expr.OperatorToken.Kind == Kind.EqualsToken)
            {
                return getTargetOfAliasLikeExpression(expr.Right);
            }
        }
        return null;
    }

    internal Node getModuleSpecifierForImportOrExport(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportClause:
                return getModuleSpecifierFromNode(node.Parent);
            case Kind.ImportEqualsDeclaration:
                if (AstUtil.IsExternalModuleReference(node.AsImportEqualsDeclaration().ModuleReference))
                {
                    return node.AsImportEqualsDeclaration().ModuleReference.Expression();
                }
                else
                {
                    return null;
                }
            case Kind.NamespaceImport:
                return getModuleSpecifierFromNode(node.Parent.Parent);
            case Kind.ImportSpecifier:
                return getModuleSpecifierFromNode(node.Parent.Parent.Parent);
            case Kind.NamespaceExport:
                return getModuleSpecifierFromNode(node.Parent);
            case Kind.ExportSpecifier:
                return getModuleSpecifierFromNode(node.Parent.Parent);
        }
        throw new InvalidOperationException("Unhandled case in getModuleSpecifierForImportOrExport");
    }

    /**
     * Marks a symbol as type-only if its declaration is syntactically type-only.
     * If it is not itself marked type-only, but resolves to a type-only alias
     * somewhere in its resolution chain, save a reference to the type-only alias declaration
     * so the alias _not_ marked type-only can be identified as _transitively_ type-only.
     *
     * This function is called on each alias declaration that could be type-only or resolve to
     * another type-only alias during `resolveAlias`, so that later, when an alias is used in a
     * JS-emitting expression, we can quickly determine if that symbol is effectively type-only
     * and issue an error if so.
     *
     * @param aliasDeclaration The alias declaration not marked as type-only
     * @param immediateTarget The symbol to which the alias declaration immediately resolves
     * @param finalTarget The symbol to which the alias declaration ultimately resolves
     * @param overwriteEmpty Checks `resolvesToSymbol` for type-only declarations even if `aliasDeclaration`
     * has already been marked as not resolving to a type-only symbol. Used when recursively resolving qualified
     * names of import aliases, e.g. `import C = a.b.C`. If namespace `a` is not found to be type-only, the
     * import declaration will initially be marked as not resolving to a type-only symbol. But, namespace `b`
     * must still be checked for a type-only marker, overwriting the previous negative result if found.
     */
    internal bool markSymbolOfAliasDeclarationIfTypeOnly(Node aliasDeclaration, Node exportStarDeclaration)
    {
        if (aliasDeclaration == null || !AstUtil.IsDeclarationNode(aliasDeclaration))
        {
            return false;
        }
        // If the declaration itself is type-only, mark it and return. No need to check what it resolves to.
        var sourceSymbol = getSymbolOfDeclaration(aliasDeclaration);
        ref var links = ref aliasSymbolLinks.Get(sourceSymbol);
        if (links.typeOnlyDeclaration == null && AstUtil.IsTypeOnlyImportOrExportDeclaration(aliasDeclaration))
        {
            links.typeOnlyDeclaration = aliasDeclaration;
            return true;
        }
        if (links.typeOnlyDeclaration == null && exportStarDeclaration != null)
        {
            links.typeOnlyDeclaration = exportStarDeclaration;
            return true;
        }
        return links.typeOnlyDeclaration != null;
    }

    internal Symbol resolveExternalModuleName(Node location, Node moduleReferenceExpression, bool ignoreErrors, Type importAttributesType)
    {
        var errorMessage = getCannotResolveModuleNameErrorForSpecificModule(moduleReferenceExpression);
        if (errorMessage == null)
        {
            errorMessage = Diagnostics.Cannot_find_module_0_or_its_corresponding_type_declarations;
        }
        ignoreErrors = ignoreErrors || compilerOptions.NoCheck.IsTrue();
        return resolveExternalModuleNameWorker(location, moduleReferenceExpression, CoreUtil.IfElse(ignoreErrors, null, errorMessage), ignoreErrors, false /*isForAugmentation*/, importAttributesType);
    }

    internal Message getCannotResolveModuleNameErrorForSpecificModule(Node moduleName)
    {
        if (AstUtil.IsStringLiteral(moduleName))
        {
            if (CoreUtil.NodeCoreModules().Contains(moduleName.Text()))
            {
                if (compilerOptions.UsesWildcardTypes())
                {
                    return Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_node_Try_npm_i_save_dev_types_Slashnode;
                }
                return Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_node_Try_npm_i_save_dev_types_Slashnode_and_then_add_node_to_the_types_field_in_your_tsconfig;
            }
        }
        return null;
    }

    internal Symbol resolveExternalModuleNameWorker(Node location, Node moduleReferenceExpression, Message moduleNotFoundError, bool ignoreErrors, bool isForAugmentation, Type importAttributesType)
    {
        if (AstUtil.IsStringLiteralLike(moduleReferenceExpression))
        {
            if (AstUtil.IsSourcePhaseImport(moduleReferenceExpression.Parent))
            {
                return null;
            }
            return resolveExternalModule(location, moduleReferenceExpression.Text(), moduleNotFoundError, CoreUtil.IfElse(!ignoreErrors, moduleReferenceExpression, null), isForAugmentation, importAttributesType);
        }
        return null;
    }

    internal SourceFile getExternalModuleFileFromDeclaration(Node declaration)
    {
        Node specifier = null;
        if (declaration.Kind == Kind.ModuleDeclaration)
        {
            if (AstUtil.IsStringLiteral(declaration.Name()))
            {
                specifier = declaration.Name();
            }
        }
        else
        {
            specifier = AstUtil.GetExternalModuleName(declaration);
        }
        Type importAttributesType = null;
        if (AstUtil.HasImportAttributes(declaration))
        {
            importAttributesType = getTypeFromImportAttributes(AstUtil.GetImportAttributes(declaration));
        }
        // This is only used by emit and type printing, after checking has already reported any
        // resolution errors for this specifier. Resolve with ignoreErrors so that these queries
        // don't add new diagnostics (e.g. an implicit-any-module suggestion) as a side effect.
        var moduleSymbol = resolveExternalModuleNameWorker(specifier, specifier, null /*moduleNotFoundError*/, true /*ignoreErrors*/, false /*isForAugmentation*/, importAttributesType);
        if (moduleSymbol == null)
        {
            return null;
        }
        var decl = AstUtil.GetDeclarationOfKind(moduleSymbol, Kind.SourceFile);
        if (decl == null)
        {
            return null;
        }
        return decl.AsSourceFile();
    }

    internal Symbol resolveExternalModule(Node location, string moduleReference, Message moduleNotFoundError, Node errorNode, bool isForAugmentation, Type importAttributesType)
    {
        if (errorNode != null && moduleReference.StartsWith("@types/", StringComparison.Ordinal))
        {
            var withoutAtTypePrefix = moduleReference.Substring("@types/".Length);
            error(errorNode, Diagnostics.Cannot_import_type_declaration_files_Consider_importing_0_instead_of_1, withoutAtTypePrefix, moduleReference);
        }
        if (importAttributesType == null)
        {
            importAttributesType = emptyObjectType;
        }

        var ambientModule = tryFindAmbientModule(moduleReference, true /*withAugmentations*/);
        if (ambientModule != null)
        {
            return tryResolvePatternAmbientModule(ambientModule, moduleReference, importAttributesType);
        }

        var importingSourceFile = AstUtil.GetSourceFileOfNode(location);
        Node contextSpecifier = null;
        ModuleKind mode;

        if (AstUtil.IsStringLiteralLike(location) || location.Parent != null && AstUtil.IsModuleDeclaration(location.Parent) && location.Parent.AsModuleDeclaration().Name() == location)
        {
            contextSpecifier = location;
        }
        else if (AstUtil.IsModuleDeclaration(location))
        {
            contextSpecifier = location.AsModuleDeclaration().Name();
        }
        else if (AstUtil.IsLiteralImportTypeNode(location))
        {
            contextSpecifier = location.AsImportTypeNode().Argument.AsLiteralTypeNode().Literal;
        }
        else if (AstUtil.IsVariableDeclarationInitializedToBareOrAccessedRequire(location))
        {
            contextSpecifier = AstUtil.GetModuleSpecifierOfBareOrAccessedRequire(location);
        }
        else
        {
            var ancestor = AstUtil.FindAncestor(location, AstUtil.IsImportCall);
            if (ancestor != null)
            {
                contextSpecifier = ancestor.Arguments()[0];
            }

            if (ancestor == null)
            {
                ancestor = AstUtil.FindAncestor(location, AstUtil.IsImportDeclarationOrJSImportDeclaration);
                if (ancestor != null)
                {
                    contextSpecifier = ancestor.ModuleSpecifier();
                }
            }
            if (ancestor == null)
            {
                ancestor = AstUtil.FindAncestor(location, AstUtil.IsExportDeclaration);
                if (ancestor != null)
                {
                    contextSpecifier = ancestor.ModuleSpecifier();
                }
            }
            if (ancestor == null)
            {
                ancestor = AstUtil.FindAncestor(location, AstUtil.IsImportEqualsDeclaration);
                if (ancestor != null)
                {
                    var moduleRefrence = ancestor.AsImportEqualsDeclaration().ModuleReference;
                    if (moduleRefrence.Kind == Kind.ExternalModuleReference)
                    {
                        contextSpecifier = moduleRefrence.Expression();
                    }
                }
            }
        }

        if (contextSpecifier != null && AstUtil.IsStringLiteralLike(contextSpecifier))
        {
            mode = program.GetModeForUsageLocation(importingSourceFile, contextSpecifier);
        }
        else
        {
            mode = program.GetDefaultResolutionModeForFile(importingSourceFile);
        }

        var resolvedModule = program.GetResolvedModule(importingSourceFile, moduleReference, mode);

        Message resolutionDiagnostic = null;
        if (errorNode != null && resolvedModule.IsResolved())
        {
            resolutionDiagnostic = ModuleUtil.GetResolutionDiagnostic(compilerOptions, resolvedModule, importingSourceFile);
        }

        SourceFile sourceFile = null;
        if (resolvedModule.IsResolved() && (resolutionDiagnostic == null || resolutionDiagnostic == Diagnostics.Module_0_was_resolved_to_1_but_jsx_is_not_set))
        {
            sourceFile = program.GetSourceFileForResolvedModule(resolvedModule);
        }

        if (sourceFile != null)
        {
            // If there's a resolutionDiagnostic we need to report it even if a sourceFile is found.
            if (resolutionDiagnostic != null)
            {
                error(errorNode, resolutionDiagnostic, moduleReference, resolvedModule.ResolvedFileName.AsString());
            }

            if (errorNode != null && !resolvedModule.IsCustomResolution)
            {
                var allRewrites = program.ContentMapperExtensionRewrites();
                var caseSensitivity = program.CaseSensitivity();
                var specifier = TsPathUtil.ToModuleSpecifier(moduleReference);
                var rewrites = allRewrites is null or [] ? null : ContentMapperUtil.RewritesForImport(allRewrites, importingSourceFile.FileName(), specifier, program.ContentMapperExtensionForFileName, caseSensitivity).ToArray();
                var (_, mappedSpecifier) = specifier.RewriteExtension(rewrites, caseSensitivity);
                var resolvedRewrites = allRewrites is null or [] ? null : ContentMapperUtil.FilterExtensionRewrites(allRewrites, program.ContentMapperExtensionForFileName(sourceFile.FileName()), caseSensitivity).ToArray();
                var mappedSource = false;
                if (sourceFile.ContentMapper() != "")
                {
                    (_, mappedSource) = sourceFile.FileName().RewriteExtension(resolvedRewrites, caseSensitivity);
                }
                var checkDeclarationRewrite = compilerOptions.GetEmitDeclarations() && (mappedSpecifier || mappedSource) &&
                    TsPathUtil.PathIsRelative(moduleReference) && !importingSourceFile.IsDeclarationFile;
                if (resolvedModule.ResolvedUsingTsExtension && TsPathUtil.IsDeclarationFileName(moduleReference))
                {
                    if (AstUtil.FindAncestor(location, AstUtil.IsEmittableImport) != null)
                    {
                        var tsExtension = TsPathUtil.TryExtractTSExtension(moduleReference);
                        if (tsExtension == "")
                        {
                            throw new InvalidOperationException("should be able to extract TS extension from string that passes IsDeclarationFileName");
                        }
                        error(
                            errorNode,
                            Diagnostics.A_declaration_file_cannot_be_imported_without_import_type_Did_you_mean_to_import_an_implementation_file_0_instead,
                            getSuggestedImportSource(moduleReference, tsExtension, mode));
                    }
                }
                else if (resolvedModule.ResolvedUsingTsExtension && !compilerOptions.AllowImportingTsExtensionsFrom(importingSourceFile.FileName()))
                {
                    if (AstUtil.FindAncestor(location, AstUtil.IsEmittableImport) != null)
                    {
                        var tsExtension = TsPathUtil.TryExtractTSExtension(moduleReference);
                        if (tsExtension == "")
                        {
                            // Fallback: do a best-effort extraction using strings.Contains.
                            // This handles cases where a wildcard pattern matches a TS extension that's
                            // not at the end of the module specifier, e.g., "#/foo.ts.omg" through "#/*.omg": "./src/*"
                            foreach (var ext in TsPathUtil.SupportedTSExtensionsFlat)
                            {
                                if (moduleReference.Contains(ext, StringComparison.Ordinal))
                                {
                                    tsExtension = ext;
                                    break;
                                }
                            }
                        }
                        if (tsExtension == "")
                        {
                            throw new InvalidOperationException("should be able to extract TS extension from string when resolvedUsingTsExtension is true");
                        }
                        error(
                            errorNode,
                            Diagnostics.An_import_path_can_only_end_with_a_0_extension_when_allowImportingTsExtensions_is_enabled,
                            tsExtension);
                    }
                }
                else if (compilerOptions.RewriteRelativeImportExtensions.IsTrue() &&
                    ((location.Flags & NodeFlags.Ambient) == 0 || checkDeclarationRewrite) &&
                    !TsPathUtil.IsDeclarationFileName(moduleReference) &&
                    (!AstUtil.IsLiteralImportTypeNode(location) && !AstUtil.IsPartOfTypeOnlyImportOrExportDeclaration(location) ||
                        checkDeclarationRewrite))
                {
                    var shouldRewrite = specifier.ShouldRewriteExtension(rewrites, caseSensitivity);
                    var (predictedSpecifier, _) = specifier.RewriteExtension(rewrites, caseSensitivity);
                    var (resolvedSpecifier, resolvedSpecifierRewritten) = specifier.RewriteExtension(resolvedRewrites, caseSensitivity);
                    var resolvedUsingRewritableExtension = resolvedModule.ResolvedUsingTsExtension ||
                        resolvedModule.ResolvedUsingExtraExtensions && sourceFile.ContentMapper() != "" && mappedSource;
                    if (specifier.IsRelative() && sourceFile.ContentMapper() != "" &&
                        (caseSensitivity.Canonicalize(predictedSpecifier.AsString()) != caseSensitivity.Canonicalize(resolvedSpecifier.AsString()) ||
                            mappedSource && !resolvedSpecifierRewritten && resolvedModule.ResolvedUsingExtraExtensions))
                    {
                        var hasRootDirs = len(compilerOptions.RootDirs) > 0;
                        var hasModuleSuffixes = len(compilerOptions.ModuleSuffixes) > 0;
                        if ((hasRootDirs || hasModuleSuffixes) && mappedSpecifier != mappedSource)
                        {
                            Message message;
                            if (hasRootDirs && hasModuleSuffixes)
                            {
                                message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_not_to_match_the_content_mapper_s_include_but_does_after_resolution_with_rootDirs_and_moduleSuffixes;
                                if (mappedSpecifier)
                                {
                                    message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_to_match_the_content_mapper_s_include_but_does_not_after_resolution_with_rootDirs_and_moduleSuffixes;
                                }
                            }
                            else if (hasRootDirs)
                            {
                                message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_not_to_match_the_content_mapper_s_include_but_does_after_resolution_with_rootDirs;
                                if (mappedSpecifier)
                                {
                                    message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_to_match_the_content_mapper_s_include_but_does_not_after_resolution_with_rootDirs;
                                }
                            }
                            else
                            {
                                message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_not_to_match_the_content_mapper_s_include_but_does_after_resolution_with_moduleSuffixes;
                                if (mappedSpecifier)
                                {
                                    message = Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_appears_to_match_the_content_mapper_s_include_but_does_not_after_resolution_with_moduleSuffixes;
                                }
                            }
                            error(errorNode, message);
                        }
                        else
                        {
                            error(
                                errorNode,
                                Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_the_content_mapper_s_outputExtensions_mapping_depends_on_module_resolution);
                        }
                    }
                    else if (!resolvedUsingRewritableExtension && shouldRewrite)
                    {
                        var relativeToSourceFile = resolvedModule.ResolvedFileName.AsString();
                        var (relativePath, ok) = program.CaseSensitivity().RelativePathFromFile(
                            importingSourceFile.FileName(),
                            resolvedModule.ResolvedFileName);
                        if (ok)
                        {
                            relativeToSourceFile = relativePath.AsModuleSpecifier().AsString();
                        }

                        error(
                            errorNode,
                            Diagnostics.This_relative_import_path_is_unsafe_to_rewrite_because_it_looks_like_a_file_name_but_actually_resolves_to_0,
                            relativeToSourceFile);
                    }
                    else if (resolvedUsingRewritableExtension && !shouldRewrite && (mappedSource || program.SourceFileMayBeEmitted(sourceFile, false)))
                    {
                        var extension = TsPathUtil.GetAnyExtensionFromPath(moduleReference, null, TsPathUtil.CaseSensitive);
                        if (mappedSource)
                        {
                            var (rewrite, _) = sourceFile.FileName().GetExtensionRewrite(resolvedRewrites, caseSensitivity);
                            extension = rewrite.Source;
                        }
                        error(
                            errorNode,
                            Diagnostics.This_import_uses_a_0_extension_to_resolve_to_an_input_TypeScript_file_but_will_not_be_rewritten_during_emit_because_it_is_not_a_relative_path,
                            extension);
                    }
                    else if (resolvedUsingRewritableExtension && shouldRewrite)
                    {
                        var redirect = program.GetRedirectForResolution(sourceFile);
                        if (redirect != null)
                        {
                            var ownRootDir = program.CommonSourceDirectory();
                            var otherRootDir = redirect.CommonSourceDirectory();

                            var caseSensitivity2 = program.CaseSensitivity();

                            var (rootDirPath, rootsCompatible) = caseSensitivity2.RelativePathFromDirectory(
                                ownRootDir,
                                TsPathUtil.RootedFilePathFromPath(otherRootDir.AsPath()));

                            // Get outDir paths, defaulting to root directories if not specified
                            var ownOutDir = ownRootDir;
                            if (!compilerOptions.OutDir.IsEmpty)
                            {
                                ownOutDir = compilerOptions.OutDir;
                            }
                            var otherOutDir = otherRootDir;
                            if (!redirect.CompilerOptions().OutDir.IsEmpty)
                            {
                                otherOutDir = redirect.CompilerOptions().OutDir;
                            }
                            var (outDirPath, outDirsCompatible) = caseSensitivity2.RelativePathFromDirectory(
                                ownOutDir,
                                TsPathUtil.RootedFilePathFromPath(otherOutDir.AsPath()));

                            if (!rootsCompatible || !outDirsCompatible || rootDirPath != outDirPath)
                            {
                                error(
                                    errorNode,
                                    Diagnostics.This_import_path_is_unsafe_to_rewrite_because_it_resolves_to_another_project_and_the_relative_path_between_the_projects_output_files_is_not_the_same_as_the_relative_path_between_its_input_files);
                            }
                        }
                    }
                }
            }

            if (sourceFile.Symbol != null)
            {
                if (errorNode != null)
                {
                    if (resolvedModule.IsExternalLibraryImport && !resolutionExtensionIsTSOrJson(resolvedModule.Extension))
                    {
                        errorOnImplicitAnyModule(false /*isError*/, errorNode, mode, resolvedModule, moduleReference);
                    }
                    if (moduleKind == ModuleKind.Node16 || moduleKind == ModuleKind.Node18)
                    {
                        var isSyncImport = program.GetDefaultResolutionModeForFile(importingSourceFile) == ModuleKind.CommonJS && AstUtil.FindAncestor(location, AstUtil.IsImportCall) == null ||
                            AstUtil.FindAncestor(location, AstUtil.IsImportEqualsDeclaration) != null;
                        var overrideHost = AstUtil.FindAncestor(location, AstUtil.IsResolutionModeOverrideHost);
                        if (isSyncImport && program.GetDefaultResolutionModeForFile(sourceFile) == ModuleKind.ESNext && !AstUtil.HasResolutionModeOverride(overrideHost))
                        {
                            if (AstUtil.FindAncestorKind(location, Kind.ImportEqualsDeclaration) != null)
                            {
                                // ImportEquals in an ESM file resolving to another ESM file
                                error(errorNode, Diagnostics.Module_0_cannot_be_imported_using_this_construct_The_specifier_only_resolves_to_an_ES_module_which_cannot_be_imported_with_require_Use_an_ECMAScript_import_instead, moduleReference);
                            }
                            else
                            {
                                // CJS file resolving to an ESM file
                                Diagnostic diagnosticDetails = null;
                                var ext = importingSourceFile.FileName().Extension();
                                if (ext == TsPathUtil.ExtensionTs || ext == TsPathUtil.ExtensionJs || ext == TsPathUtil.ExtensionTsx || ext == TsPathUtil.ExtensionJsx)
                                {
                                    diagnosticDetails = createModeMismatchDetails(importingSourceFile, errorNode);
                                }

                                Message message;
                                if (overrideHost != null && overrideHost.Kind == Kind.ImportDeclaration && overrideHost.ImportClause() != null && overrideHost.ImportClause().IsTypeOnly())
                                {
                                    message = Diagnostics.Type_only_import_of_an_ECMAScript_module_from_a_CommonJS_module_must_have_a_resolution_mode_attribute;
                                }
                                else if (overrideHost != null && overrideHost.Kind == Kind.ImportType)
                                {
                                    message = Diagnostics.Type_import_of_an_ECMAScript_module_from_a_CommonJS_module_must_have_a_resolution_mode_attribute;
                                }
                                else
                                {
                                    message = Diagnostics.The_current_file_is_a_CommonJS_module_whose_imports_will_produce_require_calls_however_the_referenced_file_is_an_ECMAScript_module_and_cannot_be_imported_with_require_Consider_writing_a_dynamic_import_0_call_instead;
                                }

                                addDiagnostic(NewDiagnosticChainForNode(diagnosticDetails, errorNode, message, moduleReference));
                            }
                        }
                    }
                }
                return tryResolvePatternAmbientModule(getMergedSymbol(sourceFile.Symbol), moduleReference, importAttributesType);
            }
            if (!isEmptyObjectType(importAttributesType))
            {
                var patternAmbientModule1 = tryResolvePatternAmbientModule(null /*resolvedSymbol*/, moduleReference, importAttributesType);
                if (patternAmbientModule1 != null)
                {
                    return patternAmbientModule1;
                }
            }
            if (errorNode != null && moduleNotFoundError != null && !isSideEffectImport(errorNode))
            {
                error(errorNode, Diagnostics.File_0_is_not_a_module, resolvedModule.ResolvedFileName.AsString());
            }
            return null;
        }

        var patternAmbientModule = tryResolvePatternAmbientModule(null /*resolvedSymbol*/, moduleReference, importAttributesType);
        if (patternAmbientModule != null)
        {
            return patternAmbientModule;
        }

        if (errorNode == null)
        {
            return null;
        }

        // Content-mapped sources have non-TS extensions but are typed through their mapper, so an
        // unbuilt project reference output takes precedence over the untyped-module error.
        if (moduleNotFoundError != null && resolvedModule.IsResolved() && resolvedModule.ResolvedUsingExtraExtensions && reportUnbuiltProjectReferenceOutput(errorNode, resolvedModule))
        {
            return null;
        }

        if (resolvedModule.IsResolved() && !resolutionExtensionIsTSOrJson(resolvedModule.Extension) && resolutionDiagnostic == null || resolutionDiagnostic == Diagnostics.Could_not_find_a_declaration_file_for_module_0_1_implicitly_has_an_any_type)
        {
            if (isForAugmentation)
            {
                error(
                    errorNode,
                    Diagnostics.Invalid_module_name_in_augmentation_Module_0_resolves_to_an_untyped_module_at_1_which_cannot_be_augmented,
                    moduleReference,
                    resolvedModule.ResolvedFileName.AsString());
            }
            else
            {
                errorOnImplicitAnyModule(noImplicitAny && moduleNotFoundError != null, errorNode, mode, resolvedModule, moduleReference);
            }
            return null;
        }

        if (moduleNotFoundError != null)
        {
            // See if this was possibly a projectReference redirect
            if (resolvedModule.IsResolved() && reportUnbuiltProjectReferenceOutput(errorNode, resolvedModule))
            {
                return null;
            }

            if (resolutionDiagnostic != null)
            {
                error(errorNode, resolutionDiagnostic, moduleReference, resolvedModule.ResolvedFileName.AsString());
            }
            else if (resolvedModule != null && !resolvedModule.UnclaimedContentMapperFile.IsEmpty)
            {
                error(errorNode, Diagnostics.File_0_has_a_registered_content_mapper_extension_but_does_not_match_any_content_mapper_s_include, resolvedModule.UnclaimedContentMapperFile.AsString());
            }
            else
            {
                var isExtensionlessRelativePathImport = TsPathUtil.PathIsRelative(moduleReference) && !TsPathUtil.HasExtension(moduleReference);
                var resolutionIsNode16OrNext = moduleResolutionKind == ModuleResolutionKind.Node16 || moduleResolutionKind == ModuleResolutionKind.NodeNext;
                if (!compilerOptions.GetResolveJsonModule() && TsPathUtil.FileExtensionIs(moduleReference, TsPathUtil.ExtensionJson))
                {
                    error(errorNode, Diagnostics.Cannot_find_module_0_Consider_using_resolveJsonModule_to_import_module_with_json_extension, moduleReference);
                }
                else if (mode == ModuleKind.ESNext && resolutionIsNode16OrNext && isExtensionlessRelativePathImport)
                {
                    var suggestedExt = "";
                    if (!TsPathUtil.HasTrailingDirectorySeparator(moduleReference))
                    {
                        var absoluteRef = importingSourceFile.FileName().Directory().ResolveFile(moduleReference);
                        suggestedExt = getSuggestedImportExtension(absoluteRef);
                    }
                    if (suggestedExt != "")
                    {
                        error(errorNode, Diagnostics.Relative_import_paths_need_explicit_file_extensions_in_ECMAScript_imports_when_moduleResolution_is_node16_or_nodenext_Did_you_mean_0, moduleReference + suggestedExt);
                    }
                    else
                    {
                        error(errorNode, Diagnostics.Relative_import_paths_need_explicit_file_extensions_in_ECMAScript_imports_when_moduleResolution_is_node16_or_nodenext_Consider_adding_an_extension_to_the_import_path);
                    }
                }
                else if (resolvedModule != null && !resolvedModule.AlternateResult.IsEmpty)
                {
                    var errorInfo = createModuleNotFoundChain(resolvedModule, errorNode, moduleReference, mode, moduleReference);
                    addDiagnostic(NewDiagnosticChainForNode(errorInfo, errorNode, moduleNotFoundError, moduleReference));
                }
                else
                {
                    error(errorNode, moduleNotFoundError, moduleReference);
                }
            }
        }

        return null;
    }

    // Resolves the module reference to a pattern ambient module, if one exists.
    // If a resolved symbol from regular module resolution exists and we have an empty import attributes type,
    // we prefer the resolved symbol.
    internal Symbol tryResolvePatternAmbientModule(Symbol resolvedSymbol, string moduleReference, Type importAttributesType)
    {
        if (isEmptyObjectType(importAttributesType) && resolvedSymbol != null)
        {
            return resolvedSymbol;
        }
        if (len(patternAmbientModules) != 0)
        {
            var candidates = new List<PatternAmbientModule>();
            foreach (var v in patternAmbientModules)
            {
                var moduleAttributesType = getTypeOfModuleImportAttributes(v.Symbol);
                if (v.Pattern.Matches(moduleReference) && isTypeAssignableTo(importAttributesType, moduleAttributesType))
                {
                    candidates.Add(v);
                }
            }

            if (candidates.Count > 0)
            {
                var augmentation = patternAmbientModuleAugmentations.Get(moduleReference);
                var augmentationTarget = patternAmbientModuleAugmentationTargets.Get(moduleReference);

                if (candidates.Count == 1)
                {
                    var mergedCandidate1 = getMergedSymbol(candidates[0].Symbol);
                    if (augmentation != null && augmentationTarget == mergedCandidate1)
                    {
                        return getMergedSymbol(augmentation);
                    }
                    return mergedCandidate1;
                }

                var bestTypeCandidates = new List<PatternAmbientModule>();
                for (var i = 0; i < candidates.Count; i++)
                {
                    var candidate = candidates[i];
                    var candidateType = getTypeOfModuleImportAttributes(candidate.Symbol);
                    var dominated = false;
                    for (var j = 0; j < candidates.Count; j++)
                    {
                        var otherType = getTypeOfModuleImportAttributes(candidates[j].Symbol);
                        if (i != j && isTypeStrictSubtypeOf(otherType, candidateType) && !isTypeIdenticalTo(otherType, candidateType))
                        {
                            dominated = true; // Go: continue outer
                            break;
                        }
                    }
                    if (dominated)
                    {
                        continue;
                    }
                    bestTypeCandidates.Add(candidate);
                }
                if (bestTypeCandidates.Count == 1)
                {
                    var mergedCandidate2 = getMergedSymbol(bestTypeCandidates[0].Symbol);
                    if (augmentation != null && augmentationTarget == mergedCandidate2)
                    {
                        return getMergedSymbol(augmentation);
                    }
                    return mergedCandidate2;
                }
                var pattern = CoreUtil.FindBestPatternMatch(bestTypeCandidates.ToArray(), v => v.Pattern, moduleReference);
                var mergedCandidate = getMergedSymbol(pattern.Symbol);
                if (augmentation != null && augmentationTarget == mergedCandidate)
                {
                    return getMergedSymbol(augmentation);
                }
                return mergedCandidate;
            }
        }
        return resolvedSymbol;
    }

    internal bool reportUnbuiltProjectReferenceOutput(Node errorNode, ResolvedModule resolvedModule)
    {
        var redirect = program.GetProjectReferenceFromSource(resolvedModule.ResolvedPath);
        if (redirect == null || redirect.OutputDts.IsEmpty)
        {
            return false;
        }
        error(
            errorNode,
            Diagnostics.Output_file_0_has_not_been_built_from_source_file_1,
            redirect.OutputDts.AsString(),
            resolvedModule.ResolvedFileName.AsString());
        return true;
    }

    internal string getSuggestedImportSource(string moduleReference, string tsExtension, ModuleKind mode)
    {
        var importSourceWithoutExtension = TsPathUtil.RemoveExtension(moduleReference, tsExtension);

        // Direct users to import source with .js extension if outputting an ES module.
        // @see https://github.com/microsoft/TypeScript/issues/42151
        if (moduleKind.IsNonNodeESM() || mode == ModuleKind.ESNext)
        {
            var preferTs = TsPathUtil.IsDeclarationFileName(moduleReference) && compilerOptions.GetAllowImportingTsExtensions();
            string ext;
            if (tsExtension == TsPathUtil.ExtensionMts || tsExtension == TsPathUtil.ExtensionDmts)
            {
                ext = CoreUtil.IfElse(preferTs, ".mts", ".mjs");
            }
            else if (tsExtension == TsPathUtil.ExtensionCts || tsExtension == TsPathUtil.ExtensionDcts)
            {
                ext = CoreUtil.IfElse(preferTs, ".cts", ".cjs");
            }
            else
            {
                ext = CoreUtil.IfElse(preferTs, ".ts", ".js");
            }

            return importSourceWithoutExtension + ext;
        }

        return importSourceWithoutExtension;
    }

    internal string getSuggestedImportExtension(RootedFilePath extensionlessImportPath)
    {
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".mts")))
        {
            return ".mjs";
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".ts")))
        {
            return ".js";
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".cts")))
        {
            return ".cjs";
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".mjs")))
        {
            return ".mjs";
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".js")))
        {
            return ".js";
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".cjs")))
        {
            return ".cjs";
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".tsx")))
        {
            return CoreUtil.IfElse(compilerOptions.Jsx == JsxEmit.Preserve, ".jsx", ".js");
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".jsx")))
        {
            return ".jsx";
        }
        if (program.FileExists(extensionlessImportPath.AppendSuffix(".json")))
        {
            return ".json";
        }
        return "";
    }

    internal void errorOnImplicitAnyModule(bool isError, Node errorNode, ModuleKind mode, ResolvedModule resolvedModule, string moduleReference)
    {
        if (isSideEffectImport(errorNode))
        {
            return;
        }

        Diagnostic errorInfo = null;
        if (!TsPathUtil.IsExternalModuleNameRelative(moduleReference) && !string.IsNullOrEmpty(resolvedModule.PackageId.Name))
        {
            errorInfo = createModuleNotFoundChain(resolvedModule, errorNode, moduleReference, mode, resolvedModule.PackageId.Name);
        }
        addErrorOrSuggestion(
            isError,
            NewDiagnosticChainForNode(
                errorInfo,
                errorNode,
                Diagnostics.Could_not_find_a_declaration_file_for_module_0_1_implicitly_has_an_any_type,
                moduleReference,
                resolvedModule.ResolvedFileName.AsString()));
    }

    internal Diagnostic createModuleNotFoundChain(ResolvedModule resolvedModule, Node errorNode, string moduleReference, ModuleKind mode, string packageName)
    {
        // Store the original packageName for repopulateInfo before any modifications
        var storedPackageName = packageName;
        if (storedPackageName == moduleReference)
        {
            storedPackageName = "";
        }

        var details = CreateModuleNotFoundChain(program, AstUtil.GetSourceFileOfNode(errorNode), moduleReference, mode, packageName);
        var result = NewDiagnosticForNode(errorNode, details.Message, details.Args);
        result.SetRepopulateInfo(new RepopulateDiagnosticInfo
        {
            Kind = RepopulateDiagnosticKind.RepopulateModuleNotFound,
            ModuleReference = moduleReference,
            Mode = mode,
            PackageName = storedPackageName,
        });
        return result;
    }

    internal Diagnostic createModeMismatchDetails(SourceFile sourceFile, Node errorNode)
    {
        var details = CreateModeMismatchDetails(program, sourceFile);
        var result = NewDiagnosticForNode(errorNode, details.Message, details.Args);
        result.SetRepopulateInfo(new RepopulateDiagnosticInfo
        {
            Kind = RepopulateDiagnosticKind.RepopulateModeMismatch,
        });
        return result;
    }

    internal Symbol tryFindAmbientModule(string moduleName, bool withAugmentations)
    {
        if (TsPathUtil.IsExternalModuleNameRelative(moduleName))
        {
            return null;
        }
        var symbol = getSymbol(globals, "\"" + moduleName + "\"", SymbolFlags.ValueModule);
        // merged symbol is module declaration symbol combined with all augmentations
        if (withAugmentations)
        {
            return getMergedSymbol(symbol);
        }
        return symbol;
    }

    public Symbol[] GetAmbientModules()
    {
        // Go: c.ambientModulesOnce.Do(...)
        if (System.Threading.Volatile.Read(ref ambientModulesOnce) == 0)
        {
            lock (GetAmbientModules_lock)
            {
                if (ambientModulesOnce == 0)
                {
                    List<Symbol> found = null;
                    var seen = new HashSet<Symbol>();
                    foreach (var (sym, global) in globals.All())
                    {
                        if (AstUtil.IsAmbientModuleSymbolName(sym))
                        {
                            (found ??= new()).Add(global);
                            seen.Add(global);
                        }
                    }
                    foreach (var module in patternAmbientModules ?? [])
                    {
                        var symbol = getMergedSymbol(module.Symbol);
                        if (!seen.Contains(symbol))
                        {
                            (found ??= new()).Add(symbol);
                            seen.Add(symbol);
                        }
                    }
                    ambientModules = found?.ToArray();
                    System.Threading.Volatile.Write(ref ambientModulesOnce, 1);
                }
            }
        }
        return ambientModules;
    }

    internal Symbol resolveExternalModuleSymbol(Symbol moduleSymbol, bool dontResolveAlias)
    {
        if (moduleSymbol != null)
        {
            var exportEquals = resolveSymbolEx(moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportEquals), dontResolveAlias);
            if (exportEquals != null)
            {
                return getMergedSymbol(exportEquals);
            }
        }
        return moduleSymbol;
    }

    // Resolves the given external module symbol, possibly removing call and construct signatures or creating a
    // wrapper module with a synthetic default.
    internal Symbol resolveESModuleSymbol(Symbol moduleSymbol, Node node, Node moduleSpecifier, bool dontRecursivelyResolve)
    {
        var symbol = resolveExternalModuleSymbol(moduleSymbol, true /*dontResolveAlias*/);
        if (dontRecursivelyResolve)
        {
            return symbol;
        }
        if (AstUtil.IsNonLocalAlias(symbol, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace))
        {
            // When the module has an export= with a pure alias, we transitively resolve and propagate any typeOnlyDeclaration
            symbol = getMergedSymbol(resolveIndirectionAlias(getSymbolOfDeclaration(node), symbol));
        }
        if (symbol != null)
        {
            var referenceParent = moduleSpecifier.Parent;
            Node namespaceImport = null;
            if (AstUtil.IsImportDeclaration(referenceParent))
            {
                namespaceImport = AstUtil.GetNamespaceDeclarationNode(referenceParent);
            }
            if (namespaceImport != null || AstUtil.IsImportCall(referenceParent))
            {
                Node reference;
                if (AstUtil.IsImportCall(referenceParent))
                {
                    reference = referenceParent.Arguments()[0];
                }
                else
                {
                    reference = referenceParent.ModuleSpecifier();
                }
                var typ = getTypeOfSymbol(symbol);
                var defaultOnlyType = getTypeWithSyntheticDefaultOnly(typ, symbol, moduleSymbol, reference, getImportAttributesTypeForModuleSpecifier(reference));
                if (defaultOnlyType != null)
                {
                    return cloneTypeAsModuleType(symbol, defaultOnlyType, referenceParent);
                }

                var targetFile = CoreUtil.Find(moduleSymbol.Declarations(), AstUtil.IsSourceFile);
                var usageMode = getEmitSyntaxForModuleSpecifierExpression(reference);
                Symbol exportModuleDotExportsSymbol = null;
                if (namespaceImport != null && targetFile != null &&
                    ModuleKind.Node20 <= moduleKind && moduleKind <= ModuleKind.NodeNext &&
                    usageMode == ModuleKind.CommonJS &&
                    program.GetImpliedNodeFormatForEmit(targetFile.AsSourceFile()) == ModuleKind.ESNext)
                {
                    exportModuleDotExportsSymbol = getExportOfModule(symbol, AstUtil.InternalSymbolNameModuleExports, namespaceImport, true /*dontResolveAlias*/);
                }
                if (exportModuleDotExportsSymbol != null)
                {
                    if (hasSignatures(typ))
                    {
                        return cloneTypeAsModuleType(exportModuleDotExportsSymbol, typ, referenceParent);
                    }
                    return exportModuleDotExportsSymbol;
                }

                var isEsmCjsRef = targetFile != null && isESMFormatImportImportingCommonjsFormatFile(usageMode, program.GetImpliedNodeFormatForEmit(targetFile.AsSourceFile()));
                if (hasSignatures(typ) || getPropertyOfTypeEx(typ, AstUtil.InternalSymbolNameDefault, true /*skipObjectFunctionPropertyAugment*/, false /*includeTypeOnlyMembers*/) != null || isEsmCjsRef)
                {
                    Type moduleType;
                    if ((typ.Flags() & TypeFlags.StructuredType) != 0)
                    {
                        moduleType = getTypeWithSyntheticDefaultImportType(typ, symbol, moduleSymbol, reference);
                    }
                    else
                    {
                        moduleType = createDefaultPropertyWrapperForModule(symbol, symbol.Parent(), null);
                    }
                    return cloneTypeAsModuleType(symbol, moduleType, referenceParent);
                }
            }
        }
        return symbol;
    }

    internal bool hasSignatures(Type t)
    {
        return len(getSignaturesOfStructuredType(t, SignatureKind.Call)) > 0 || len(getSignaturesOfStructuredType(t, SignatureKind.Construct)) > 0;
    }

    internal Type getTypeWithSyntheticDefaultOnly(Type t, Symbol symbol, Symbol originalSymbol, Node moduleSpecifier, Type importAttributesType)
    {
        var hasDefaultOnly = isOnlyImportableAsDefault(moduleSpecifier, null, importAttributesType);
        if (hasDefaultOnly && t != null && !isErrorType(t))
        {
            var key = new CachedTypeKey { kind = CachedTypeKind.DefaultOnlyType, typeId = t.id };
            if (cachedTypes.TryGetValue(key, out var cached) && cached != null)
            {
                return cached;
            }
            var result = createDefaultPropertyWrapperForModule(symbol, originalSymbol, null);
            cachedTypes[key] = result;
            return result;
        }
        return null;
    }

    internal Type getTypeWithSyntheticDefaultImportType(Type t, Symbol symbol, Symbol originalSymbol, Node moduleSpecifier)
    {
        if (t != null && !isErrorType(t))
        {
            var key = new CachedTypeKey { kind = CachedTypeKind.SyntheticType, typeId = t.id };
            if (cachedTypes.TryGetValue(key, out var cached) && cached != null)
            {
                return cached;
            }
            var file = CoreUtil.Find(originalSymbol.Declarations(), AstUtil.IsSourceFile);
            var hasSyntheticDefault = canHaveSyntheticDefault(file, originalSymbol, false /*dontResolveAlias*/, moduleSpecifier);
            Type syntheticType;
            if (hasSyntheticDefault)
            {
                var anonymousSymbol = newSymbol(SymbolFlags.TypeLiteral, AstUtil.InternalSymbolNameType);
                anonymousSymbol.SetDeclarations(originalSymbol.Declarations());
                var defaultContainingObject = createDefaultPropertyWrapperForModule(symbol, originalSymbol, anonymousSymbol);
                valueSymbolLinks.Get(anonymousSymbol).resolvedType = defaultContainingObject;
                if (isValidSpreadType(t))
                {
                    syntheticType = getSpreadType(t, defaultContainingObject, anonymousSymbol, 0 /*objectFlags*/, false /*readonly*/);
                }
                else
                {
                    syntheticType = defaultContainingObject;
                }
            }
            else
            {
                syntheticType = t;
            }
            cachedTypes[key] = syntheticType;
            return syntheticType;
        }
        return t;
    }

    internal bool isCommonJSRequire(Node node)
    {
        if (!AstUtil.IsRequireCall(node, true /*requireStringLiteralLikeArgument*/))
        {
            return false;
        }
        if (!AstUtil.IsIdentifier(node.Expression()))
        {
            throw new InvalidOperationException("Expected identifier for require call");
        }
        // Make sure require is not a local function
        var resolvedRequire = resolveName(node.Expression(), node.Expression().Text(), SymbolFlags.Value, null /*nameNotFoundMessage*/, true /*isUse*/, false /*excludeGlobals*/);
        if (resolvedRequire == requireSymbol)
        {
            return true;
        }
        // project includes symbol named 'require' - make sure that it is ambient and local non-alias
        if (resolvedRequire == null || (resolvedRequire.Flags() & SymbolFlags.Alias) != 0)
        {
            return false;
        }

        Kind targetDeclarationKind;
        if ((resolvedRequire.Flags() & SymbolFlags.Function) != 0)
        {
            targetDeclarationKind = Kind.FunctionDeclaration;
        }
        else if ((resolvedRequire.Flags() & SymbolFlags.Variable) != 0)
        {
            targetDeclarationKind = Kind.VariableDeclaration;
        }
        else
        {
            targetDeclarationKind = Kind.Unknown;
        }
        if (targetDeclarationKind != Kind.Unknown)
        {
            var decl = AstUtil.GetDeclarationOfKind(resolvedRequire, targetDeclarationKind);
            // function/variable declaration should be ambient
            return decl != null && (decl.Flags & NodeFlags.Ambient) != 0;
        }
        return false;
    }

    internal Type createDefaultPropertyWrapperForModule(Symbol symbol, Symbol originalSymbol, Symbol anonymousSymbol)
    {
        var memberTable = AstUtil.NewSymbolTable();
        var defaultSymbol = newSymbol(SymbolFlags.Alias, AstUtil.InternalSymbolNameDefault);
        defaultSymbol.SetParent(originalSymbol);
        valueSymbolLinks.Get(defaultSymbol).setNameType(this, getStringLiteralType("default"));
        aliasSymbolLinks.Get(defaultSymbol).aliasTarget = resolveSymbol(symbol);
        memberTable.Set(AstUtil.InternalSymbolNameDefault, defaultSymbol);
        if (anonymousSymbol == null && originalSymbol != null)
        {
            anonymousSymbol = newSymbol(SymbolFlags.ObjectLiteral, AstUtil.InternalSymbolNameObject);
            anonymousSymbol.SetDeclarations(originalSymbol.Declarations());
        }
        return newAnonymousType(anonymousSymbol, memberTable, null, null, null);
    }

    internal Symbol cloneTypeAsModuleType(Symbol symbol, Type moduleType, Node referenceParent)
    {
        var result = newSymbol(symbol.Flags(), symbol.Name());
        result.SetDeclarations((Node[])symbol.Declarations()?.Clone());
        result.SetValueDeclaration(symbol.ValueDeclaration());
        result.SetMembers(symbol.Members().Clone(), symbolExtraArena);
        result.SetExports(symbol.Exports().Clone(), symbolExtraArena);
        result.SetParent(symbol.Parent());
        ref var links = ref exportTypeLinks.Get(result);
        links.target = symbol;
        links.originatingImport = referenceParent;
        var resolvedModuleType = resolveStructuredTypeMembers(moduleType);
        valueSymbolLinks.Get(result).resolvedType = newAnonymousType(result, resolvedModuleType.getMembers(), null, null, resolvedModuleType.getIndexInfos());
        return result;
    }

    internal Symbol getTargetOfAliasDeclaration(Node node, bool dontRecursivelyResolve)
    {
        if (node == null)
        {
            return null;
        }
        switch (node.Kind)
        {
            case Kind.ImportEqualsDeclaration:
            case Kind.VariableDeclaration:
                return getTargetOfImportEqualsDeclaration(node);
            case Kind.ImportClause:
                return getTargetOfImportClause(node);
            case Kind.NamespaceImport:
                return getTargetOfNamespaceImport(node, dontRecursivelyResolve);
            case Kind.NamespaceExport:
                return getTargetOfNamespaceExport(node, dontRecursivelyResolve);
            case Kind.ImportSpecifier:
            case Kind.BindingElement:
                return getTargetOfImportSpecifier(node);
            case Kind.ExportSpecifier:
                return getTargetOfExportSpecifier(node, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace, true /*dontRecursivelyResolve*/);
            case Kind.ExportAssignment:
                return getTargetOfExportAssignment(node);
            case Kind.BinaryExpression:
                return getTargetOfBinaryExpression(node);
            case Kind.NamespaceExportDeclaration:
                return getTargetOfNamespaceExportDeclaration(node);
            case Kind.ShorthandPropertyAssignment:
                return resolveEntityName(node.AsShorthandPropertyAssignment().Name(), SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace, true /*ignoreErrors*/, true /*dontRecursivelyResolve*/, null /*location*/);
            case Kind.PropertyAssignment:
                return getTargetOfAliasLikeExpression(node.Initializer());
            case Kind.ElementAccessExpression:
            case Kind.PropertyAccessExpression:
                return getTargetOfAccessExpression(node);
        }
        throw new InvalidOperationException("Unhandled case in getTargetOfAliasDeclaration: " + node.Kind.String());
    }

    /**
     * Resolves a qualified name and any involved aliases.
     */
    internal Symbol resolveEntityName(Node name, SymbolFlags meaning, bool ignoreErrors, bool dontResolveAlias, Node location)
    {
        if (AstUtil.NodeIsMissing(name))
        {
            return null;
        }
        Symbol symbol;
        switch (name.Kind)
        {
            case Kind.Identifier:
            {
                Message message = null;
                if (!ignoreErrors)
                {
                    if (meaning == SymbolFlags.Namespace || AstUtil.NodeIsSynthesized(name))
                    {
                        message = Diagnostics.Cannot_find_namespace_0;
                    }
                    else
                    {
                        message = getCannotFindNameDiagnosticForName(AstUtil.GetFirstIdentifier(name));
                    }
                }
                var resolveLocation = location;
                if (resolveLocation == null)
                {
                    resolveLocation = name;
                }
                if (meaning == SymbolFlags.Namespace)
                {
                    symbol = getMergedSymbol(resolveName(resolveLocation, name.Text(), meaning, null, true /*isUse*/, false /*excludeGlobals*/));
                    if (symbol == null)
                    {
                        var alias = getMergedSymbol(resolveName(resolveLocation, name.Text(), SymbolFlags.Alias, null, true /*isUse*/, false /*excludeGlobals*/));
                        if (alias != null && alias.Name() == AstUtil.InternalSymbolNameExportEquals)
                        {
                            // resolve typedefs exported from commonjs, stored on the module symbol
                            symbol = alias.Parent();
                        }
                    }
                    if (symbol == null && message != null)
                    {
                        resolveName(resolveLocation, name.Text(), meaning, message, true /*isUse*/, false /*excludeGlobals*/);
                    }
                }
                else
                {
                    symbol = getMergedSymbol(resolveName(resolveLocation, name.Text(), meaning, message, true /*isUse*/, false /*excludeGlobals*/));
                }
                break;
            }
            case Kind.QualifiedName:
            {
                var qualified = name.AsQualifiedName();
                symbol = resolveQualifiedName(name, qualified.Left, qualified.Right, meaning, ignoreErrors, location);
                break;
            }
            case Kind.PropertyAccessExpression:
            {
                var access = name.AsPropertyAccessExpression();
                symbol = resolveQualifiedName(name, access.Expression, access.Name(), meaning, ignoreErrors, location);
                break;
            }
            default:
                throw new InvalidOperationException("Unknown entity name kind");
        }
        if (symbol != null && symbol != unknownSymbol)
        {
            if (!AstUtil.NodeIsSynthesized(name) && AstUtil.IsEntityName(name) &&
                ((symbol.Flags() & SymbolFlags.Alias) != 0 || name.Parent != null && name.Parent.Kind == Kind.ExportAssignment))
            {
                markSymbolOfAliasDeclarationIfTypeOnly(getAliasDeclarationFromName(name), null);
            }
            // We know a symbol with the given meaning exists along the alias chain, so resolve until we find it.
            while ((symbol.Flags() & meaning) == 0 && !dontResolveAlias && (symbol.Flags() & SymbolFlags.Alias) != 0)
            {
                symbol = resolveAlias(symbol);
            }
        }
        return symbol;
    }

    internal Symbol resolveQualifiedName(Node name, Node left, Node right, SymbolFlags meaning, bool ignoreErrors, Node location)
    {
        var @namespace = resolveEntityName(left, SymbolFlags.Namespace, ignoreErrors, false /*dontResolveAlias*/, location);
        if (@namespace == null || AstUtil.NodeIsMissing(right))
        {
            return null;
        }
        if (@namespace == unknownSymbol)
        {
            return @namespace;
        }
        if (@namespace.ValueDeclaration() != null &&
            AstUtil.IsInJSFile(@namespace.ValueDeclaration()) &&
            compilerOptions.GetModuleResolutionKind() != ModuleResolutionKind.Bundler &&
            AstUtil.IsVariableDeclaration(@namespace.ValueDeclaration()) &&
            @namespace.ValueDeclaration().Initializer() != null &&
            isCommonJSRequire(@namespace.ValueDeclaration().Initializer()))
        {
            var moduleName = @namespace.ValueDeclaration().Initializer().Arguments()[0];
            var moduleSym = resolveExternalModuleName(moduleName, moduleName, false /*ignoreErrors*/, null);
            if (moduleSym != null)
            {
                var resolvedModuleSymbol = resolveExternalModuleSymbol(moduleSym, false /*dontResolveAlias*/);
                if (resolvedModuleSymbol != null)
                {
                    @namespace = resolvedModuleSymbol;
                }
            }
        }
        var text = right.Text();
        var symbol = getMergedSymbol(getSymbol(getExportsOfSymbol(@namespace), text, meaning));
        if (symbol == null && (@namespace.Flags() & SymbolFlags.Alias) != 0)
        {
            // `namespace` can be resolved further if there was a symbol merge with a re-export
            symbol = getMergedSymbol(getSymbol(getExportsOfSymbol(resolveAlias(@namespace)), text, meaning));
        }
        if (symbol == null)
        {
            if (!ignoreErrors)
            {
                var namespaceName = getFullyQualifiedName(@namespace, null /*containingLocation*/);
                var declarationName = ScannerUtil.DeclarationNameToString(right);
                var suggestionForNonexistentModule = getSuggestedSymbolForNonexistentModule(right, @namespace);
                if (suggestionForNonexistentModule != null)
                {
                    error(right, Diagnostics.X_0_has_no_exported_member_named_1_Did_you_mean_2, namespaceName, declarationName, symbolToString(suggestionForNonexistentModule));
                    return null;
                }
                Node containingQualifiedName = null;
                if (AstUtil.IsQualifiedName(name))
                {
                    containingQualifiedName = getContainingQualifiedNameNode(name);
                }
                var canSuggestTypeof = globalObjectType != null && (meaning & SymbolFlags.Type) != 0 && containingQualifiedName != null && !AstUtil.IsTypeOfExpression(containingQualifiedName.Parent) && tryGetQualifiedNameAsValue(containingQualifiedName) != null;
                if (canSuggestTypeof)
                {
                    error(containingQualifiedName, Diagnostics.X_0_refers_to_a_value_but_is_being_used_as_a_type_here_Did_you_mean_typeof_0, entityNameToString(containingQualifiedName));
                    return null;
                }
                if ((meaning & SymbolFlags.Namespace) != 0)
                {
                    if (AstUtil.IsQualifiedName(name.Parent))
                    {
                        var exportedTypeSymbol = getMergedSymbol(getSymbol(getExportsOfSymbol(@namespace), text, SymbolFlags.Type));
                        if (exportedTypeSymbol != null)
                        {
                            var qualified = name.Parent.AsQualifiedName();
                            error(qualified.Right, Diagnostics.Cannot_access_0_1_because_0_is_a_type_but_not_a_namespace_Did_you_mean_to_retrieve_the_type_of_the_property_1_in_0_with_0_1, symbolToString(exportedTypeSymbol), qualified.Right.Text());
                            return null;
                        }
                    }
                }
                error(right, Diagnostics.Namespace_0_has_no_exported_member_1, namespaceName, declarationName);
            }
        }
        return symbol;
    }

    internal Symbol tryGetQualifiedNameAsValue(Node node)
    {
        var id = AstUtil.GetFirstIdentifier(node);
        var symbol = resolveName(id, id.Text(), SymbolFlags.Value, null /*nameNotFoundMessage*/, true /*isUse*/, false /*excludeGlobals*/);
        if (symbol == null)
        {
            return null;
        }
        var n = id;
        while (AstUtil.IsQualifiedName(n.Parent))
        {
            var t = getTypeOfSymbol(symbol);
            symbol = getPropertyOfType(t, n.Parent.AsQualifiedName().Right.Text());
            if (symbol == null)
            {
                return null;
            }
            n = n.Parent;
        }
        return symbol;
    }

    internal Symbol getSuggestedSymbolForNonexistentModule(Node name, Symbol targetModule)
    {
        return getSpellingSuggestionForName(name.Text(), getExportsOfModule(targetModule).Values(), SymbolFlags.ModuleMember);
    }

    internal string getFullyQualifiedName(Symbol symbol, Node containingLocation)
    {
        if (symbol.Parent() != null)
        {
            return getFullyQualifiedName(symbol.Parent(), containingLocation) + "." + symbolToString(symbol);
        }
        return symbolToStringEx(symbol, containingLocation, SymbolFlags.All, SymbolFormatFlags.DoNotIncludeSymbolChain | SymbolFormatFlags.AllowAnyNodeKind);
    }

    internal SymbolTable getExportsOfSymbol(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.LateBindingContainer) != 0)
        {
            return getResolvedMembersOrExportsOfSymbol(symbol, MembersOrExportsResolutionKind.ResolvedExports);
        }
        if ((symbol.Flags() & SymbolFlags.Module) != 0)
        {
            return getExportsOfModule(symbol);
        }
        return symbol.Exports();
    }

    internal SymbolTable getResolvedMembersOrExportsOfSymbol(Symbol symbol, MembersOrExportsResolutionKind resolutionKind)
    {
        ref var links = ref membersAndExportsLinks.Get(symbol);
        if (links[resolutionKind] == null)
        {
            var isStatic = resolutionKind == MembersOrExportsResolutionKind.ResolvedExports;
            var earlySymbols = symbol.Exports();
            if (!isStatic)
            {
                earlySymbols = symbol.Members();
            }
            else if ((symbol.Flags() & SymbolFlags.Module) != 0)
            {
                (earlySymbols, _) = getExportsOfModuleWorker(symbol);
            }
            links[resolutionKind] = earlySymbols;
            // fill in any as-yet-unresolved late-bound members.
            SymbolTable lateSymbols = null;
            foreach (var decl in symbol.Declarations() ?? [])
            {
                foreach (var member in getMembersOfDeclaration(decl) ?? [])
                {
                    if (isStatic == AstUtil.HasStaticModifier(member))
                    {
                        if (hasLateBindableName(member))
                        {
                            if (lateSymbols == null)
                            {
                                lateSymbols = AstUtil.NewSymbolTable();
                            }
                            lateBindMember(symbol, earlySymbols, lateSymbols, member);
                        }
                        else if (hasLateBindableIndexSignature(member))
                        {
                            if (lateSymbols == null)
                            {
                                lateSymbols = AstUtil.NewSymbolTable();
                            }
                            lateBindIndexSignature(symbol, earlySymbols, lateSymbols, member /* as LateBoundDeclaration | LateBoundBinaryExpressionDeclaration */);
                        }
                    }
                }
            }
            if (isStatic)
            {
                var assignmentSymbol = symbol.Exports().Get(AstUtil.InternalSymbolNameAssignmentDeclaration);
                if (assignmentSymbol != null)
                {
                    foreach (var member in assignmentSymbol.Declarations() ?? [])
                    {
                        if (hasLateBindableName(member))
                        {
                            if (lateSymbols == null)
                            {
                                lateSymbols = AstUtil.NewSymbolTable();
                            }
                            lateBindMember(symbol, earlySymbols, lateSymbols, member);
                        }
                    }
                }
            }
            links[resolutionKind] = combineSymbolTables(earlySymbols, lateSymbols);
        }
        return links[resolutionKind];
    }

    // Performs late-binding of a dynamic member. This performs the same function for
    // late-bound members that `declareSymbol` in binder.ts performs for early-bound
    // members.
    //
    // If a symbol is a dynamic name from a computed property, we perform an additional "late"
    // binding phase to attempt to resolve the name for the symbol from the type of the computed
    // property's expression. If the type of the expression is a string-literal, numeric-literal,
    // or unique symbol type, we can use that type as the name of the symbol.
    //
    // For example, given:
    //
    //	const x = Symbol();
    //
    //	interface I {
    //	  [x]: number;
    //	}
    //
    // The binder gives the property `[x]: number` a special symbol with the name "__computed".
    // In the late-binding phase we can type-check the expression `x` and see that it has a
    // unique symbol type which we can then use as the name of the member. This allows users
    // to define custom symbols that can be used in the members of an object type.
    //
    // @param parent The containing symbol for the member.
    // @param earlySymbols The early-bound symbols of the parent.
    // @param lateSymbols The late-bound symbols of the parent.
    // @param decl The member to bind.
    internal Symbol lateBindMember(Symbol parent, SymbolTable earlySymbols, SymbolTable lateSymbols, Node decl)
    {
        Debug.Assert(decl.Symbol() != null, "The member is expected to have a symbol.");
        ref var links = ref symbolNodeLinks.Get(decl);
        if (links.resolvedSymbol == null)
        {
            // In the event we attempt to resolve the late-bound name of this member recursively,
            // fall back to the early-bound name of this member.
            links.resolvedSymbol = decl.Symbol();
            Node declName;
            if (AstUtil.IsBinaryExpression(decl))
            {
                declName = decl.AsBinaryExpression().Left;
            }
            else
            {
                declName = decl.Name();
            }
            Type t;
            if (AstUtil.IsElementAccessExpression(declName))
            {
                t = checkExpressionCached(declName.AsElementAccessExpression().ArgumentExpression);
            }
            else
            {
                t = checkComputedPropertyName(declName);
            }
            if (isTypeUsableAsPropertyName(t))
            {
                var memberName = getPropertyNameFromType(t);
                var symbolFlags = decl.Symbol().Flags();
                // Get or add a late-bound symbol for the member. This allows us to merge late-bound accessor declarations.
                var lateSymbol = lateSymbols.Get(memberName);
                if (lateSymbol == null)
                {
                    lateSymbol = newSymbolEx(SymbolFlags.None, memberName, CheckFlags.Late);
                    lateSymbols.Set(memberName, lateSymbol);
                }
                // Report an error if there's a symbol declaration with the same name and conflicting flags.
                var earlySymbol = earlySymbols.Get(memberName);
                if ((lateSymbol.Flags() & getExcludedSymbolFlags(symbolFlags)) != 0)
                {
                    // If we have an existing early-bound member, combine its declarations so that we can
                    // report an error at each declaration.
                    Node[] declarations;
                    if (earlySymbol != null)
                    {
                        declarations = CoreUtil.Concatenate(earlySymbol.Declarations(), lateSymbol.Declarations());
                    }
                    else
                    {
                        declarations = lateSymbol.Declarations();
                    }
                    var name = memberName;
                    if ((t.flags & TypeFlags.UniqueESSymbol) != 0)
                    {
                        name = ScannerUtil.DeclarationNameToString(declName);
                    }
                    foreach (var d in declarations ?? [])
                    {
                        error(AstUtil.GetNameOfDeclaration(d) ?? d, Diagnostics.Duplicate_identifier_0, name);
                    }
                    error(declName ?? decl, Diagnostics.Duplicate_identifier_0, name);
                    if ((lateSymbol.Flags() & SymbolFlags.Accessor) != 0 && (lateSymbol.Flags() & SymbolFlags.Accessor) != (symbolFlags & SymbolFlags.Accessor))
                    {
                        lateSymbol.SetFlags(lateSymbol.Flags() | SymbolFlags.Accessor);
                    }
                    lateSymbol = newSymbolEx(SymbolFlags.None, memberName, CheckFlags.Late);
                }
                valueSymbolLinks.Get(lateSymbol).setNameType(this, t);
                addDeclarationToLateBoundSymbol(lateSymbol, decl, symbolFlags);
                if (lateSymbol.Parent() == null)
                {
                    lateSymbol.SetParent(parent);
                }
                links.resolvedSymbol = lateSymbol;
            }
        }
        return links.resolvedSymbol;
    }

    internal void lateBindIndexSignature(Symbol parent, SymbolTable earlySymbols, SymbolTable lateSymbols, Node decl)
    {
        // First, late bind the index symbol itself, if needed
        var indexSymbol = lateSymbols.Get(AstUtil.InternalSymbolNameIndex);
        if (indexSymbol == null)
        {
            var early = earlySymbols.Get(AstUtil.InternalSymbolNameIndex);
            if (early == null)
            {
                indexSymbol = newSymbolEx(SymbolFlags.None, AstUtil.InternalSymbolNameIndex, CheckFlags.Late);
            }
            else
            {
                indexSymbol = cloneSymbol(early);
                indexSymbol.SetCheckFlags(indexSymbol.CheckFlags() | CheckFlags.Late);
            }
            lateSymbols.Set(AstUtil.InternalSymbolNameIndex, indexSymbol);
        }
        // Then just add the computed name as a late bound declaration
        // (note: unlike `addDeclarationToLateBoundSymbol` we do not set up a `.lateSymbol` on `decl`'s links,
        // since that would point at an index symbol and not a single property symbol, like most consumers would expect)
        if (len(indexSymbol.Declarations()) == 0 || (decl.Symbol().Flags() & SymbolFlags.ReplaceableByMethod) == 0)
        {
            indexSymbol.SetDeclarations(CoreUtil.Concatenate(indexSymbol.Declarations(), [decl]));
        }
    }

    // Adds a declaration to a late-bound dynamic member. This performs the same function for
    // late-bound members that `addDeclarationToSymbol` in binder.ts performs for early-bound
    // members.
    internal void addDeclarationToLateBoundSymbol(Symbol symbol, Node member, SymbolFlags symbolFlags)
    {
        Debug.Assert((symbol.CheckFlags() & CheckFlags.Late) != 0, "Expected a late-bound symbol.");
        lateBoundLinks.Get(member.Symbol()).lateSymbol = symbol;
        if (len(symbol.Declarations()) == 0 || (member.Symbol().Flags() & SymbolFlags.ReplaceableByMethod) == 0)
        {
            symbol.SetFlags(symbol.Flags() | symbolFlags);
            symbol.SetDeclarations(CoreUtil.Concatenate(symbol.Declarations(), [member]));
        }
        else if ((symbol.Flags() & SymbolFlags.ReplaceableByMethod) != 0 && (member.Symbol().Flags() & SymbolFlags.Method) != 0)
        {
            // Remove all replacable-by-method members, along with their flags.
            symbol.SetDeclarations(CoreUtil.Concatenate(CoreUtil.Filter(symbol.Declarations(), isNotReplacableByMethod), [member]));
            var oldFlags = symbol.Flags();
            symbol.SetFlags(SymbolFlags.Transient);
            foreach (var d in symbol.Declarations() ?? [])
            {
                symbol.SetFlags(symbol.Flags() | d.Symbol().Flags());
            }
            if ((oldFlags & SymbolFlags.Accessor) != 0)
            {
                symbol.SetFlags(symbol.Flags() | SymbolFlags.Accessor);
            }
        }
        if ((symbolFlags & SymbolFlags.Value) != 0)
        {
            BinderUtil.SetValueDeclaration(symbol, member);
        }
    }

    /**
     * Gets a SymbolTable containing both the early- and late-bound members of a symbol.
     *
     * For a description of late-binding, see `lateBindMember`.
     */
    internal SymbolTable getMembersOfSymbol(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.LateBindingContainer) != 0)
        {
            return getResolvedMembersOrExportsOfSymbol(symbol, MembersOrExportsResolutionKind.ResolvedMembers);
        }
        return symbol.Members();
    }

    internal SymbolTable getExportsOfModule(Symbol moduleSymbol)
    {
        ref var links = ref moduleSymbolLinks.Get(moduleSymbol);
        if (links.resolvedExports == null)
        {
            var (exports, typeOnlyExportStarMap) = getExportsOfModuleWorker(moduleSymbol);
            links.resolvedExports = exports;
            links.typeOnlyExportStarMap = typeOnlyExportStarMap;
        }
        return links.resolvedExports;
    }

    internal (SymbolTable exports, Dictionary<string, Node> typeOnlyExportStarMap) getExportsOfModuleWorker(Symbol moduleSymbol)
    {
        Dictionary<string, Node> typeOnlyExportStarMap = null;
        var visitedSymbols = new List<Symbol>();
        // Go collects the names themselves; they are only needed when there is a typeOnlyExportStarMap, so keep the tables.
        var nonTypeOnlyTables = new List<SymbolTable>();
        // The ES6 spec permits export * declarations in a module to circularly reference the module itself. For example,
        // module 'a' can 'export * from "b"' and 'b' can 'export * from "a"' without error.

        SymbolTable visit(Symbol symbol, Node exportStar, bool isTypeOnly)
        {
            if (!isTypeOnly && symbol != null)
            {
                // Add non-type-only names before checking if we've visited this module,
                // because we might have visited it via an 'export type *', and visiting
                // again with 'export *' will override the type-onlyness of its exports.
                nonTypeOnlyTables.Add(symbol.Exports());
            }
            if (symbol == null || symbol.Exports() == null || visitedSymbols.Contains(symbol))
            {
                return null;
            }
            visitedSymbols.Add(symbol);
            // All export * declarations are collected in an __export symbol by the binder
            var exportStars = symbol.Exports().Get(AstUtil.InternalSymbolNameExportStar);
            // PERF: Go always clones. The table of a module that another one exports is only read.
            var symbols = exportStars == null && exportStar != null ? symbol.Exports() : symbol.Exports().Clone();
            if (exportStars != null)
            {
                // PERF: Go first merges the exported modules into a table of their own, and then that one into symbols. Here
                // they go into symbols directly. What the module exports itself comes first, and hides exports of the same name.
                var collisions = new ExportCollisions(symbols.Len());
                foreach (var node in exportStars.Declarations() ?? [])
                {
                    var resolvedModule = resolveExternalModuleName(node, node.ModuleSpecifier(), false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node)));
                    var exportedSymbols = visit(resolvedModule, node, isTypeOnly || node.IsTypeOnly());
                    extendExportSymbols(symbols, exportedSymbols, collisions, node);
                }
                // Go ranges over a map here; the diagnostics it adds are sorted by the diagnostics collection.
                foreach (var (position, exportsWithDuplicate) in collisions.exportsWithDuplicate ?? [])
                {
                    // It's not an error if the file with multiple `export *`s with duplicate names exports a member with that name itself
                    var id = symbols.KeyAt(position);
                    if (id == AstUtil.InternalSymbolNameExportEquals || position < collisions.ownExports)
                    {
                        continue;
                    }
                    var specifierText = ScannerUtil.GetTextOfNode(collisions.exporters[position - collisions.ownExports].ModuleSpecifier());
                    foreach (var node in exportsWithDuplicate)
                    {
                        addDiagnostic(createDiagnosticForNode(node, Diagnostics.Module_0_has_already_exported_a_member_named_1_Consider_explicitly_re_exporting_to_resolve_the_ambiguity, specifierText, id));
                    }
                }
            }
            if (exportStar != null && exportStar.IsTypeOnly())
            {
                if (typeOnlyExportStarMap == null)
                {
                    typeOnlyExportStarMap = new Dictionary<string, Node>();
                }
                foreach (var (name, _) in symbols.All())
                {
                    typeOnlyExportStarMap[name] = exportStar;
                }
            }
            return symbols;
        }
        Symbol originalModule = null;
        if (moduleSymbol != null)
        {
            if (resolveSymbolEx(moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportEquals), false /*dontResolveAlias*/) != null)
            {
                originalModule = moduleSymbol;
            }
        }
        // A module defined by an 'export=' consists of one export that needs to be resolved
        moduleSymbol = resolveExternalModuleSymbol(moduleSymbol, false /*dontResolveAlias*/);
        var exports = visit(moduleSymbol, null, false);
        if (exports == null)
        {
            exports = AstUtil.NewSymbolTable();
        }
        // A CommonJS module defined by an 'export=' might also export typedefs, stored on the original module
        if (originalModule != null && originalModule.Exports().Len() > 1)
        {
            foreach (var (_, symbol) in originalModule.Exports().All())
            {
                if (symbol.Name() == AstUtil.InternalSymbolNameExportEquals || symbol.Name() == AstUtil.InternalSymbolNameExportStar)
                {
                    continue;
                }
                var flags = getSymbolFlags(symbol);
                if ((flags & (SymbolFlags.Type | SymbolFlags.Namespace)) != 0 &&
                    (flags & SymbolFlags.Value) == 0 &&
                    exports.Get(symbol.Name()) == null)
                {
                    exports.Set(symbol.Name(), symbol);
                }
            }
        }
        if (typeOnlyExportStarMap != null)
        {
            foreach (var table in nonTypeOnlyTables)
            {
                foreach (var (name, _) in table.All())
                {
                    typeOnlyExportStarMap.Remove(name);
                }
            }
        }
        return (exports, typeOnlyExportStarMap);
    }

    /**
     * Extends one symbol table with another while collecting information on name collisions for error message generation into the `collisions` argument
     */
    internal void extendExportSymbols(SymbolTable target, SymbolTable source, ExportCollisions collisions, Node exportNode)
    {
        foreach (var (id, sourceSymbol) in source.All())
        {
            if (id == AstUtil.InternalSymbolNameDefault)
            {
                continue;
            }
            if (target.TryAdd(id, sourceSymbol, out var position))
            {
                collisions.exporters.Add(exportNode);
                continue;
            }
            var existing = target.SymbolAt(position);
            if (position < collisions.ownExports && !(collisions.hidden ??= []).TryGetValue(position, out existing))
            {
                collisions.hidden.Add(position, sourceSymbol);
                continue;
            }
            // (Also for a name that will not be reported, because resolving an alias can report something.)
            if (resolveSymbol(existing) != resolveSymbol(sourceSymbol))
            {
                collisions.exportsWithDuplicate ??= [];
                if (!collisions.exportsWithDuplicate.TryGetValue(position, out var nodes))
                {
                    collisions.exportsWithDuplicate.Add(position, nodes = []);
                }
                nodes.Add(exportNode);
            }
        }
    }

    public (Symbol, bool) ResolveAlias(Symbol symbol)
    {
        if (symbol == null)
        {
            return (null, false);
        }
        var resolved = resolveAlias(symbol);
        return (resolved, resolved != unknownSymbol);
    }

    // Resolve an alias symbol to the first target symbol in the resolution chain that includes some other
    // meaning. Pure aliases are eagerly resolved and any type-only markers are back-propagated to the original
    // symbol. The function panics if the argument is not a symbol with an alias meaning.
    internal Symbol resolveAlias(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.Alias) == 0)
        {
            throw new InvalidOperationException("Should only get alias here");
        }
        ref var links = ref aliasSymbolLinks.Get(symbol);
        if (links.aliasTarget == null)
        {
            if (!pushTypeResolution(symbol, TypeSystemPropertyName.AliasTarget))
            {
                return unknownSymbol;
            }
            var node = getDeclarationOfAliasSymbol(symbol);
            if (node == null)
            {
                throw new InvalidOperationException("Unexpected nil in resolveAlias for symbol: " + symbolToString(symbol));
            }
            var target = getTargetOfAliasDeclaration(node, false /*dontRecursivelyResolve*/);
            if (AstUtil.IsNonLocalAlias(target, SymbolFlags.Value | SymbolFlags.Type | SymbolFlags.Namespace))
            {
                // When the target is a pure alias, we transitively resolve and propagate any typeOnlyDeclaration
                target = resolveIndirectionAlias(symbol, target);
            }
            links.aliasTarget = target ?? unknownSymbol;
            if (!popTypeResolution())
            {
                error(node, Diagnostics.Circular_definition_of_import_alias_0, symbolToString(symbol));
                links.aliasTarget = unknownSymbol;
            }
        }
        return links.aliasTarget;
    }

    internal Symbol resolveIndirectionAlias(Symbol source, Symbol target)
    {
        var result = getMergedSymbol(resolveAlias(target));
        ref var targetLinks = ref aliasSymbolLinks.Get(target);
        if (targetLinks.typeOnlyDeclaration != null)
        {
            ref var sourceLinks = ref aliasSymbolLinks.Get(source);
            if (sourceLinks.typeOnlyDeclaration == null)
            {
                sourceLinks.typeOnlyDeclaration = targetLinks.typeOnlyDeclaration;
            }
        }
        return result;
    }

    internal Symbol tryResolveAlias(Symbol symbol)
    {
        ref var links = ref aliasSymbolLinks.Get(symbol);
        if (links.aliasTarget != null || findResolutionCycleStartIndex(symbol, TypeSystemPropertyName.AliasTarget) < 0)
        {
            return resolveAlias(symbol);
        }
        return null;
    }

    internal Symbol resolveAliasWithDeprecationCheck(Symbol symbol, Node location)
    {
        if ((symbol.Flags() & SymbolFlags.Alias) == 0 || isDeprecatedSymbol(symbol) || getDeclarationOfAliasSymbol(symbol) == null)
        {
            return symbol;
        }
        var targetSymbol = resolveAlias(symbol);
        if (targetSymbol == unknownSymbol)
        {
            return targetSymbol;
        }
        while ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            var target = getImmediateAliasedSymbol(symbol);
            if (target != null)
            {
                if (target == targetSymbol)
                {
                    break;
                }
                if (len(target.Declarations()) != 0)
                {
                    if (isDeprecatedSymbol(target))
                    {
                        addDeprecatedSuggestion(location, target.Declarations(), target.Name());
                        break;
                    }
                    else
                    {
                        if (symbol == targetSymbol)
                        {
                            break;
                        }
                        symbol = target;
                    }
                }
            }
            else
            {
                break;
            }
        }
        return targetSymbol;
    }

    /**
     * Gets combined flags of a `symbol` and all alias targets it resolves to. `resolveAlias`
     * is typically recursive over chains of aliases, but stops mid-chain if an alias is merged
     * with another exported symbol, e.g.
     * ```ts
     * // a.ts
     * export const a = 0;
     * // b.ts
     * export { a } from "./a";
     * export type a = number;
     * // c.ts
     * import { a } from "./b";
     * ```
     * Calling `resolveAlias` on the `a` in c.ts would stop at the merged symbol exported
     * from b.ts, even though there is still more alias to resolve. Consequently, if we were
     * trying to determine if the `a` in c.ts has a value meaning, looking at the flags on
     * the local symbol and on the symbol returned by `resolveAlias` is not enough.
     * @returns SymbolFlags.All if `symbol` is an alias that ultimately resolves to `unknown`;
     * combined flags of all alias targets otherwise.
     */
    internal SymbolFlags getSymbolFlags(Symbol symbol)
    {
        return getSymbolFlagsEx(symbol, false /*excludeTypeOnlyMeanings*/, false /*excludeLocalMeanings*/);
    }

    internal SymbolFlags getSymbolFlagsEx(Symbol symbol, bool excludeTypeOnlyMeanings, bool excludeLocalMeanings)
    {
        HashSet<Symbol> seenSymbols = null;
        SymbolFlags flags = 0;
        if (!excludeLocalMeanings)
        {
            flags = symbol.Flags();
        }
        while ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            if (excludeTypeOnlyMeanings && getTypeOnlyAliasDeclaration(symbol) != null)
            {
                break;
            }
            var target = getExportSymbolOfValueSymbolIfExported(resolveAlias(symbol));
            if (target == unknownSymbol)
            {
                return SymbolFlags.All;
            }
            if ((target.Flags() & SymbolFlags.Alias) != 0)
            {
                // Optimization - try to avoid creating or adding to `seenSymbols` if possible
                if (target == symbol || seenSymbols != null && seenSymbols.Contains(target))
                {
                    break;
                }
                if (seenSymbols == null || seenSymbols.Count == 0)
                {
                    (seenSymbols ??= new()).Add(symbol);
                }
                seenSymbols.Add(target);
            }
            flags |= target.Flags();
            symbol = target;
        }
        return flags;
    }

    internal Node getDeclarationOfAliasSymbol(Symbol symbol)
    {
        return CoreUtil.FindLast(symbol.Declarations(), AstUtil.IsAliasSymbolDeclaration);
    }

    internal Type getTypeOfSymbolWithDeferredType(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            ref var deferred = ref deferredSymbolLinks.Get(symbol);
            if ((deferred.parent.flags & TypeFlags.Union) != 0)
            {
                links.resolvedType = getUnionType(deferred.constituents);
            }
            else
            {
                links.resolvedType = getIntersectionType(deferred.constituents);
            }
        }
        return links.resolvedType;
    }

    internal Type getWriteTypeOfSymbolWithDeferredType(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.getWriteType() == null)
        {
            ref var deferred = ref deferredSymbolLinks.Get(symbol);
            if (len(deferred.writeConstituents) != 0)
            {
                if ((deferred.parent.flags & TypeFlags.Union) != 0)
                {
                    links.setWriteType(this, getUnionType(deferred.writeConstituents));
                }
                else
                {
                    links.setWriteType(this, getIntersectionType(deferred.writeConstituents));
                }
            }
            else
            {
                links.setWriteType(this, getTypeOfSymbolWithDeferredType(symbol));
            }
        }
        return links.getWriteType();
    }

    // Distinct write types come only from set accessors, but synthetic union and intersection
    // properties deriving from set accessors will either pre-compute or defer the union or
    // intersection of the writeTypes of their constituents.
    internal Type getWriteTypeOfSymbol(Symbol symbol)
    {
        if ((symbol.CheckFlags() & CheckFlags.SyntheticProperty) != 0)
        {
            if ((symbol.CheckFlags() & CheckFlags.DeferredType) != 0)
            {
                return getWriteTypeOfSymbolWithDeferredType(symbol);
            }
            ref var links = ref valueSymbolLinks.Get(symbol);
            return links.getWriteType() ?? links.resolvedType;
        }
        if ((symbol.Flags() & SymbolFlags.Property) != 0)
        {
            return removeMissingType(getTypeOfSymbol(symbol), (symbol.Flags() & SymbolFlags.Optional) != 0);
        }
        if ((symbol.Flags() & SymbolFlags.Accessor) != 0)
        {
            if ((symbol.CheckFlags() & CheckFlags.Instantiated) != 0)
            {
                return getWriteTypeOfInstantiatedSymbol(symbol);
            }
            return getWriteTypeOfAccessors(symbol);
        }
        return getTypeOfSymbol(symbol);
    }

    public Type GetTypeOfSymbolAtLocation(Symbol symbol, Node location)
    {
        symbol = getExportSymbolOfValueSymbolIfExported(symbol);
        if (location != null)
        {
            // If we have an identifier or a property access at the given location, if the location is
            // an dotted name expression, and if the location is not an assignment target, obtain the type
            // of the expression (which will reflect control flow analysis). If the expression indeed
            // resolved to the given symbol, return the narrowed type.
            if ((AstUtil.IsIdentifier(location) || AstUtil.IsPrivateIdentifier(location)) &&
                !(AstUtil.IsJsxTagName(location) || AstUtil.IsJsxAttribute(location.Parent) || AstUtil.IsJsxNamespacedName(location.Parent)))
            {
                if (AstUtil.IsRightSideOfQualifiedNameOrPropertyAccess(location))
                {
                    location = location.Parent;
                }
                if (AstUtil.IsExpressionNode(location) && (!AstUtil.IsAssignmentTarget(location) || AstUtil.IsWriteAccess(location)))
                {
                    Type t;
                    if (AstUtil.IsWriteAccess(location) && location.Kind == Kind.PropertyAccessExpression)
                    {
                        t = checkPropertyAccessExpression(location, CheckMode.Normal, true /*writeOnly*/);
                    }
                    else
                    {
                        t = getTypeOfExpression(location);
                    }
                    if (getExportSymbolOfValueSymbolIfExported(symbolNodeLinks.Get(location).resolvedSymbol) == symbol)
                    {
                        return removeOptionalTypeMarker(t);
                    }
                }
            }
            if (AstUtil.IsDeclarationName(location) && AstUtil.IsSetAccessorDeclaration(location.Parent) && getAnnotatedAccessorTypeNode(location.Parent) != null)
            {
                return getWriteTypeOfAccessors(location.Parent.Symbol());
            }
            // The location isn't a reference to the given symbol, meaning we're being asked
            // a hypothetical question of what type the symbol would have if there was a reference
            // to it at the given location. Since we have no control flow information for the
            // hypothetical reference (control flow information is created and attached by the
            // binder), we simply return the declared type of the symbol.
            if (isRightSideOfAccessExpression(location) && AstUtil.IsWriteAccess(location.Parent))
            {
                return getWriteTypeOfSymbol(symbol);
            }
        }
        return getNonMissingTypeOfSymbol(symbol);
    }

    internal Type getTypeOfSymbol(Symbol symbol)
    {
        if ((symbol.CheckFlags() & CheckFlags.DeferredType) != 0)
        {
            return getTypeOfSymbolWithDeferredType(symbol);
        }
        if ((symbol.CheckFlags() & CheckFlags.Instantiated) != 0)
        {
            return getTypeOfInstantiatedSymbol(symbol);
        }
        if ((symbol.CheckFlags() & CheckFlags.Mapped) != 0)
        {
            return getTypeOfMappedSymbol(symbol);
        }
        if ((symbol.CheckFlags() & CheckFlags.ReverseMapped) != 0)
        {
            return getTypeOfReverseMappedSymbol(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.Accessor) != 0)
        {
            return getTypeOfAccessors(symbol);
        }
        if ((symbol.Flags() & (SymbolFlags.Variable | SymbolFlags.Property)) != 0)
        {
            return getTypeOfVariableOrParameterOrProperty(symbol);
        }
        if ((symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Method | SymbolFlags.Class | SymbolFlags.Enum | SymbolFlags.ValueModule)) != 0)
        {
            return getTypeOfFuncClassEnumModule(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.EnumMember) != 0)
        {
            return getTypeOfEnumMember(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            return getTypeOfAlias(symbol);
        }
        return errorType;
    }

    internal Type getNonMissingTypeOfSymbol(Symbol symbol)
    {
        return removeMissingType(getTypeOfSymbol(symbol), (symbol.Flags() & SymbolFlags.Optional) != 0);
    }

    internal Type getTypeOfInstantiatedSymbol(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            links.resolvedType = instantiateType(getTypeOfSymbol(links.target), links.mapper);
        }
        return links.resolvedType;
    }

    internal Type getWriteTypeOfInstantiatedSymbol(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.getWriteType() == null)
        {
            links.setWriteType(this, instantiateType(getWriteTypeOfSymbol(links.target), links.mapper));
        }
        return links.getWriteType();
    }

    internal Type getTypeOfVariableOrParameterOrProperty(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            var t = getTypeOfVariableOrParameterOrPropertyWorker(symbol);
            if (t == null)
            {
                throw new InvalidOperationException("Unexpected nil type");
            }
            // For a contextually typed parameter it is possible that a type has already
            // been assigned (in assignTypeToParameterAndFixTypeParameters), and we want
            // to preserve this type. In fact, we need to _prefer_ that type, but it won't
            // be assigned until contextual typing is complete, so we need to defer in
            // cases where contextual typing may take place.
            if (links.resolvedType == null && !isParameterOfContextSensitiveSignature(symbol))
            {
                links.resolvedType = t;
            }
            return t;
        }
        return links.resolvedType;
    }

    internal bool isParameterOfContextSensitiveSignature(Symbol symbol)
    {
        var decl = symbol.ValueDeclaration();
        if (decl == null)
        {
            return false;
        }
        if (AstUtil.IsBindingElement(decl))
        {
            decl = AstUtil.WalkUpBindingElementsAndPatterns(decl);
        }
        if (AstUtil.IsParameterDeclaration(decl))
        {
            return isContextSensitiveFunctionOrObjectLiteralMethod(decl.Parent);
        }
        return false;
    }

    internal Type getTypeOfVariableOrParameterOrPropertyWorker(Symbol symbol)
    {
        // Handle prototype property
        if ((symbol.Flags() & SymbolFlags.Prototype) != 0)
        {
            return getTypeOfPrototypeProperty(symbol);
        }
        // CommonsJS require and module both have type any.
        if (symbol == requireSymbol)
        {
            return anyType;
        }
        Debug.Assert(symbol.ValueDeclaration() != null);
        var declaration = symbol.ValueDeclaration();
        if (AstUtil.IsSourceFile(declaration) && AstUtil.IsJsonSourceFile(declaration.AsSourceFile()))
        {
            var statements = declaration.Statements();
            if (len(statements) == 0)
            {
                return emptyObjectType;
            }
            return getWidenedType(getWidenedLiteralType(checkExpression(statements[0].Expression())));
        }
        // Handle variable, parameter or property
        if (!pushTypeResolution(symbol, TypeSystemPropertyName.Type))
        {
            return reportCircularityError(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.ModuleExports) != 0)
        {
            if (symbol.Name() == "exports")
            {
                return getTypeOfSymbol(resolveExternalModuleSymbol(symbol.ValueDeclaration().Symbol(), false /*dontResolveAlias*/));
            }
            return newAnonymousType(symbol, symbol.Members(), null, null, null);
        }
        Type result;
        switch (declaration.Kind)
        {
            case Kind.Parameter:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.VariableDeclaration:
            case Kind.BindingElement:
                result = getWidenedTypeForVariableLikeDeclaration(declaration, !isParameterOfContextSensitiveSignature(symbol)); // only report diagnostics for context-insensitive parameters - context-sensitive ones may have their type fixed to something else
                break;
            case Kind.PropertyAssignment:
                result = checkPropertyAssignment(declaration, CheckMode.Normal);
                break;
            case Kind.ShorthandPropertyAssignment:
                result = checkShorthandPropertyAssignment(declaration, true /*inDestructuringPattern*/, CheckMode.Normal);
                break;
            case Kind.MethodDeclaration:
                result = checkObjectLiteralMethod(declaration, CheckMode.Normal);
                break;
            case Kind.ExportAssignment:
                if (declaration.Type() != null)
                {
                    result = getTypeFromTypeNode(declaration.Type());
                }
                else
                {
                    result = widenTypeForVariableLikeDeclaration(checkExpressionCached(declaration.Expression()), declaration, false /*reportErrors*/);
                }
                break;
            case Kind.BinaryExpression:
            case Kind.CallExpression:
                result = getWidenedTypeForAssignmentDeclaration(symbol);
                break;
            case Kind.JsxAttribute:
                result = checkJsxAttribute(declaration, CheckMode.Normal);
                break;
            case Kind.EnumMember:
                result = getTypeOfEnumMember(symbol);
                break;
            default:
                throw new InvalidOperationException("Unhandled case in getTypeOfVariableOrParameterOrPropertyWorker: " + declaration.Kind.String());
        }
        if (!popTypeResolution())
        {
            return reportCircularityError(symbol);
        }
        return result;
    }

    // Return the type associated with a variable, parameter, or property declaration. In the simple case this is the type
    // specified in a type annotation or inferred from an initializer. However, in the case of a destructuring declaration it
    // is a bit more involved. For example:
    //
    //	var [x, s = ""] = [1, "one"];
    //
    // Here, the array literal [1, "one"] is contextually typed by the type [any, string], which is the implied type of the
    // binding pattern [x, s = ""]. Because the contextual type is a tuple type, the resulting type of [1, "one"] is the
    // tuple type [number, string]. Thus, the type inferred for 'x' is number and the type inferred for 's' is string.
    internal Type getWidenedTypeForVariableLikeDeclaration(Node declaration, bool reportErrors)
    {
        return widenTypeForVariableLikeDeclaration(getTypeForVariableLikeDeclaration(declaration, true /*includeOptionality*/, CheckMode.Normal), declaration, reportErrors);
    }

    // Return the inferred type for a variable, parameter, or property declaration
    internal Type getTypeForVariableLikeDeclaration(Node declaration, bool includeOptionality, CheckMode checkMode)
    {
        // A variable declared in a for..in statement is of type string, or of type keyof T when the
        // right hand expression is of a type parameter type.
        if (AstUtil.IsVariableDeclaration(declaration))
        {
            var grandParent = declaration.Parent.Parent;
            switch (grandParent.Kind)
            {
                case Kind.ForInStatement:
                {
                    var indexType = getIndexType(getNonNullableTypeIfNeeded(checkExpressionEx(grandParent.Expression(), checkMode /*checkMode*/)));
                    if ((indexType.flags & (TypeFlags.TypeParameter | TypeFlags.Index)) != 0)
                    {
                        return getExtractStringType(indexType);
                    }
                    return stringType;
                }
                case Kind.ForOfStatement:
                    // checkRightHandSideOfForOf will return undefined if the for-of expression type was
                    // missing properties/signatures required to get its iteratedType (like
                    // [Symbol.iterator] or next). This may be because we accessed properties from anyType,
                    // or it may have led to an error inside getElementTypeOfIterable.
                    return checkRightHandSideOfForOf(grandParent);
            }
        }
        else if (AstUtil.IsBindingElement(declaration))
        {
            return getTypeForBindingElement(declaration);
        }
        var isProperty = AstUtil.IsPropertyDeclaration(declaration) && !AstUtil.HasAccessorModifier(declaration) || AstUtil.IsPropertySignatureDeclaration(declaration);
        var isOptional = includeOptionality && isOptionalDeclaration(declaration);
        // Use type from type annotation if one is present
        var declaredType = tryGetTypeFromTypeNode(declaration);
        if (AstUtil.IsCatchClauseVariableDeclarationOrBindingElement(declaration))
        {
            if (declaredType != null)
            {
                // If the catch clause is explicitly annotated with any or unknown, accept it, otherwise error.
                if ((declaredType.flags & TypeFlags.AnyOrUnknown) != 0)
                {
                    return declaredType;
                }
                return errorType;
            }
            // If the catch clause is not explicitly annotated, treat it as though it were explicitly
            // annotated with unknown or any, depending on useUnknownInCatchVariables.
            if (useUnknownInCatchVariables)
            {
                return unknownType;
            }
            else
            {
                return anyType;
            }
        }
        if (declaredType != null)
        {
            return addOptionalityEx(declaredType, isProperty, isOptional);
        }
        if (noImplicitAny && AstUtil.IsVariableDeclaration(declaration) && !AstUtil.IsBindingPattern(declaration.Name()) &&
            (getCombinedModifierFlagsCached(declaration) & ModifierFlags.Export) == 0 && (declaration.Flags & NodeFlags.Ambient) == 0)
        {
            // If --noImplicitAny is on or the declaration is in a Javascript file,
            // use control flow tracked 'any' type for non-ambient, non-exported var or let variables with no
            // initializer or a 'null' or 'undefined' initializer.
            var initializer = declaration.Initializer();
            if ((getCombinedNodeFlagsCached(declaration) & NodeFlags.Constant) == 0 && (initializer == null || isNullOrUndefined(initializer)))
            {
                return autoType;
            }
            // Use control flow tracked 'any[]' type for non-ambient, non-exported variables with an empty array
            // literal initializer.
            if (initializer != null && isEmptyArrayLiteral(initializer))
            {
                return autoArrayType;
            }
        }
        if (AstUtil.IsParameterDeclaration(declaration))
        {
            if (declaration.Symbol() == null)
            {
                // parameters of function types defined in JSDoc in TS files don't have symbols
                return null;
            }
            var fn = declaration.Parent;
            // For a parameter of a set accessor, use the type of the get accessor if one is present
            if (AstUtil.IsSetAccessorDeclaration(fn) && hasBindableName(fn))
            {
                var getter = AstUtil.GetDeclarationOfKind(getSymbolOfDeclaration(declaration.Parent), Kind.GetAccessor);
                if (getter != null)
                {
                    var getterSignature = getSignatureFromDeclaration(getter);
                    var thisParameter = getAccessorThisParameter(fn);
                    if (thisParameter != null && declaration == thisParameter)
                    {
                        // Use the type from the *getter*
                        Debug.Assert(thisParameter.Type() == null);
                        return getTypeOfSymbol(getterSignature.ThisParameter());
                    }
                    return getReturnTypeOfSignature(getterSignature);
                }
            }
            var pt = getParameterTypeOfFullSignature(fn, declaration);
            if (pt != null)
            {
                return pt;
            }
            // Use contextual parameter type if one is available
            Type t;
            if (declaration.Symbol().Name() == AstUtil.InternalSymbolNameThis)
            {
                t = getContextualThisParameterType(fn);
            }
            else
            {
                t = getContextuallyTypedParameterType(declaration);
            }
            if (t != null)
            {
                return addOptionalityEx(t, false /*isProperty*/, isOptional);
            }
        }
        // Use the type of the initializer expression if one is present and the declaration is
        // not a parameter of a contextually typed function
        if (declaration.Initializer() != null)
        {
            var t = widenTypeInferredFromInitializer(declaration, checkDeclarationInitializer(declaration, checkMode, null /*contextualType*/));
            return addOptionalityEx(t, isProperty, isOptional);
        }
        if (noImplicitAny && AstUtil.IsPropertyDeclaration(declaration))
        {
            // We have a property declaration with no type annotation or initializer, in noImplicitAny mode or a .js file.
            // Use control flow analysis of this.xxx assignments in the constructor or static block to determine the type of the property.
            if (!AstUtil.HasStaticModifier(declaration))
            {
                var constructor = AstUtil.FindConstructorDeclaration(declaration.Parent);
                Type t = null;
                if (constructor != null)
                {
                    t = getFlowTypeInConstructor(declaration.Symbol(), constructor);
                }
                else if ((declaration.ModifierFlags() & ModifierFlags.Ambient) != 0)
                {
                    t = getTypeOfPropertyInBaseClass(declaration.Symbol());
                }
                if (t == null)
                {
                    return null;
                }
                return addOptionalityEx(t, true /*isProperty*/, isOptional);
            }
            else
            {
                var staticBlocks = CoreUtil.Filter(declaration.Parent.Members(), AstUtil.IsClassStaticBlockDeclaration);
                Type t = null;
                if (len(staticBlocks) != 0)
                {
                    t = getFlowTypeInStaticBlocks(declaration.Symbol(), staticBlocks);
                }
                else if ((declaration.ModifierFlags() & ModifierFlags.Ambient) != 0)
                {
                    t = getTypeOfPropertyInBaseClass(declaration.Symbol());
                }
                if (t == null)
                {
                    return null;
                }
                return addOptionalityEx(t, true /*isProperty*/, isOptional);
            }
        }
        if (AstUtil.IsJsxAttribute(declaration))
        {
            // if JSX attribute doesn't have initializer, by default the attribute will have boolean value of true.
            // I.e <Elem attr /> is sugar for <Elem attr={true} />
            return trueType;
        }
        // If the declaration specifies a binding pattern and is not a parameter of a contextually
        // typed function, use the type implied by the binding pattern
        if (AstUtil.IsBindingPattern(declaration.Name()))
        {
            return getTypeFromBindingPattern(declaration.Name(), false /*includePatternInType*/, true /*reportErrors*/);
        }
        // No type specified and nothing can be inferred
        return null;
    }

    internal Type checkDeclarationInitializer(Node declaration, CheckMode checkMode, Type contextualType)
    {
        var initializer = declaration.Initializer();
        var t = getQuickTypeOfExpression(initializer);
        if (t == null)
        {
            if (contextualType != null)
            {
                t = checkExpressionWithContextualType(initializer, contextualType, null /*inferenceContext*/, checkMode);
            }
            else
            {
                t = checkExpressionCachedEx(initializer, checkMode);
            }
        }
        if (AstUtil.IsParameterDeclaration(AstUtil.GetRootDeclaration(declaration)))
        {
            var name = declaration.Name();
            switch (name.Kind)
            {
                case Kind.ObjectBindingPattern:
                    if (isObjectLiteralType(t))
                    {
                        return padObjectLiteralType(t, name);
                    }
                    break;
                case Kind.ArrayBindingPattern:
                    if (isTupleType(t))
                    {
                        return padTupleType(t, name);
                    }
                    break;
            }
        }
        return t;
    }

    internal Type padObjectLiteralType(Type t, Node pattern)
    {
        List<Node> missingElements = null;
        foreach (var e in pattern.Elements())
        {
            if (e.Initializer() != null)
            {
                var name = getPropertyNameFromBindingElement(e);
                if (name != AstUtil.InternalSymbolNameMissing && getPropertyOfType(t, name) == null)
                {
                    (missingElements ??= new()).Add(e);
                }
            }
        }
        if (len(missingElements) == 0)
        {
            return t;
        }
        var members = AstUtil.NewSymbolTable();
        foreach (var prop in getPropertiesOfObjectType(t) ?? [])
        {
            members.Set(prop.Name(), prop);
        }
        foreach (var e in missingElements)
        {
            var symbol = newSymbol(SymbolFlags.Property | SymbolFlags.Optional, getPropertyNameFromBindingElement(e));
            valueSymbolLinks.Get(symbol).resolvedType = getTypeFromBindingElement(e, false /*includePatternInType*/, false /*reportErrors*/);
            members.Set(symbol.Name(), symbol);
        }
        var result = newAnonymousType(t.symbol, members, null, null, getIndexInfosOfType(t));
        result.objectFlags = t.objectFlags;
        return result;
    }

    internal string getPropertyNameFromBindingElement(Node e)
    {
        var exprType = getLiteralTypeFromPropertyName(e.PropertyNameOrName());
        if (isTypeUsableAsPropertyName(exprType))
        {
            return getPropertyNameFromType(exprType);
        }
        return AstUtil.InternalSymbolNameMissing;
    }

    internal Type padTupleType(Type t, Node pattern)
    {
        var patternElements = pattern.Elements();
        if ((t.TargetTupleType().combinedFlags & ElementFlags.Variable) != 0 || getTypeReferenceArity(t) >= patternElements.Length)
        {
            return t;
        }
        var elementTypes = new List<Type>(getElementTypes(t));
        var elementInfos = new List<TupleElementInfo>(t.TargetTupleType().elementInfos);
        for (var i = getTypeReferenceArity(t); i < patternElements.Length; i++)
        {
            var e = patternElements[i];
            if (i < patternElements.Length - 1 || !(AstUtil.IsBindingElement(e) && hasDotDotDotToken(e)))
            {
                var elementType = anyType;
                if (!AstUtil.IsOmittedExpression(e) && hasDefaultValue(e))
                {
                    elementType = getTypeFromBindingElement(e, false /*includePatternInType*/, false /*reportErrors*/);
                }
                elementTypes.Add(elementType);
                elementInfos.Add(new TupleElementInfo { flags = ElementFlags.Optional });
                if (!AstUtil.IsOmittedExpression(e) && !hasDefaultValue(e))
                {
                    reportImplicitAny(e, anyType, WideningKind.Normal);
                }
            }
        }
        return createTupleTypeEx(elementTypes.ToArray(), elementInfos.ToArray(), t.TargetTupleType().@readonly);
    }

    internal Type widenTypeInferredFromInitializer(Node declaration, Type t)
    {
        var widened = getWidenedLiteralTypeForInitializer(declaration, t);
        if (AstUtil.IsInJSFile(declaration))
        {
            if (isEmptyLiteralType(widened))
            {
                reportImplicitAny(declaration, anyType, WideningKind.Normal);
                return anyType;
            }
            if (isEmptyArrayLiteralType(widened))
            {
                reportImplicitAny(declaration, anyArrayType, WideningKind.Normal);
                return anyArrayType;
            }
        }
        return widened;
    }

    internal Type getWidenedLiteralTypeForInitializer(Node declaration, Type t)
    {
        if ((getCombinedNodeFlagsCached(declaration) & NodeFlags.Constant) != 0 || isDeclarationReadonly(declaration))
        {
            return t;
        }
        return getWidenedLiteralType(t);
    }

    internal Type getTypeOfFuncClassEnumModule(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            links.resolvedType = getTypeOfFuncClassEnumModuleWorker(symbol);
        }
        return links.resolvedType;
    }

    internal Type getTypeOfFuncClassEnumModuleWorker(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.Module) != 0 && isShorthandAmbientModuleSymbol(symbol))
        {
            return anyType;
        }
        else if ((symbol.Flags() & SymbolFlags.ValueModule) != 0 && symbol.ValueDeclaration() != null &&
            AstUtil.IsSourceFile(symbol.ValueDeclaration()) && symbol.ValueDeclaration().AsSourceFile().CommonJSModuleIndicator != null)
        {
            var resolvedModule = resolveExternalModuleSymbol(symbol, false /*dontResolveAlias*/);
            if (resolvedModule != symbol)
            {
                return getTypeOfSymbol(resolvedModule);
            }
        }
        var t = newObjectType(ObjectFlags.Anonymous, symbol);
        if ((symbol.Flags() & SymbolFlags.Class) != 0)
        {
            var baseTypeVariable = getBaseTypeVariableOfClass(symbol);
            if (baseTypeVariable != null)
            {
                return getIntersectionType([t, baseTypeVariable]);
            }
            return t;
        }
        if (strictNullChecks && (symbol.Flags() & SymbolFlags.Optional) != 0)
        {
            return getOptionalType(t, true /*isProperty*/);
        }
        return t;
    }
}

public static partial class CheckerUtil
{
    internal static Node getModuleSpecifierFromNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                return node.ModuleSpecifier();
            case Kind.ExportDeclaration:
                return node.ModuleSpecifier();
        }
        throw new InvalidOperationException("Unhandled case in getModuleSpecifierFromNode: " + node.Kind.String());
    }

    internal static bool resolutionExtensionIsTSOrJson(string ext)
    {
        return TsPathUtil.ExtensionIsTs(ext) || ext == TsPathUtil.ExtensionJson;
    }

    internal static bool isESMFormatImportImportingCommonjsFormatFile(ModuleKind usageMode, ModuleKind targetMode)
    {
        return usageMode == ModuleKind.ESNext && targetMode == ModuleKind.CommonJS;
    }

    // isModuleWrapperSymbol reports whether symbol is that of the object type
    // wrapping a module for a synthetic default import, which has the module's
    // declarations. A module is never within the scope of a type parameter.
    internal static bool isModuleWrapperSymbol(Symbol symbol)
    {
        var d = symbol.Declarations()[0];
        return AstUtil.IsSourceFile(d) || AstUtil.IsModuleDeclaration(d);
    }

    internal static bool isNotReplacableByMethod(Node decl)
    {
        return (decl.Symbol().Flags() & SymbolFlags.ReplaceableByMethod) == 0;
    }
}
