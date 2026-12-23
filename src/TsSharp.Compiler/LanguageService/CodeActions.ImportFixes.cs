// Ported from TypeScript v7.1.2: tsc/internal/ls/codeactions_importfixes.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using static TsSharp.Ast.AstUtil;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.LanguageServices;

internal sealed record fixInfo(Fix fix, string symbolName, string errorIdentifierText, bool isJsxNamespaceFix = false);

/// <param name="isTypeOnly">whether the symbol currently resolves to a type-only import</param>
internal readonly record struct symbolNameInfo(string name, bool isTypeOnly = false);

public static partial class LanguageServiceUtil
{
    private static readonly int[] importFixErrorCodes =
    [
        Diagnostics.Cannot_find_name_0.Code(),
        Diagnostics.Cannot_find_name_0_Did_you_mean_1.Code(),
        Diagnostics.Cannot_find_name_0_Did_you_mean_the_instance_member_this_0.Code(),
        Diagnostics.Cannot_find_name_0_Did_you_mean_the_static_member_1_0.Code(),
        Diagnostics.Cannot_find_namespace_0.Code(),
        Diagnostics.X_0_refers_to_a_UMD_global_but_the_current_file_is_a_module_Consider_adding_an_import_instead.Code(),
        Diagnostics.X_0_only_refers_to_a_type_but_is_being_used_as_a_value_here.Code(),
        Diagnostics.No_value_exists_in_scope_for_the_shorthand_property_0_Either_declare_one_or_provide_an_initializer.Code(),
        Diagnostics.X_0_cannot_be_used_as_a_value_because_it_was_imported_using_import_type.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_jQuery_Try_npm_i_save_dev_types_Slashjquery.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_change_your_target_library_Try_changing_the_lib_compiler_option_to_1_or_later.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_change_your_target_library_Try_changing_the_lib_compiler_option_to_include_dom.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_a_test_runner_Try_npm_i_save_dev_types_Slashjest_or_npm_i_save_dev_types_Slashmocha_and_then_add_jest_or_mocha_to_the_types_field_in_your_tsconfig.Code(),
        Diagnostics.Cannot_find_name_0_Did_you_mean_to_write_this_in_an_async_function.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_jQuery_Try_npm_i_save_dev_types_Slashjquery_and_then_add_jquery_to_the_types_field_in_your_tsconfig.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_a_test_runner_Try_npm_i_save_dev_types_Slashjest_or_npm_i_save_dev_types_Slashmocha.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_node_Try_npm_i_save_dev_types_Slashnode.Code(),
        Diagnostics.Cannot_find_name_0_Do_you_need_to_install_type_definitions_for_node_Try_npm_i_save_dev_types_Slashnode_and_then_add_node_to_the_types_field_in_your_tsconfig.Code(),
        Diagnostics.Cannot_find_namespace_0_Did_you_mean_1.Code(),
        Diagnostics.Cannot_extend_an_interface_0_Did_you_mean_implements.Code(),
        Diagnostics.This_JSX_tag_requires_0_to_be_in_scope_but_it_could_not_be_found.Code(),
    ];

    private const string importFixID = "fixMissingImport";

    /// <summary>ImportFixProvider is the CodeFixProvider for import-related fixes</summary>
    private static readonly CodeFixProvider ImportFixProvider = new()
    {
        ErrorCodes = importFixErrorCodes,
        GetCodeActions = getImportCodeActions,
        FixIds = [importFixID],
        GetAllCodeActions = getAllImportCodeActions,
    };

    private static (List<LsCodeAction> actions, Exception err) getImportCodeActions(Context ctx, CodeFixContext fixContext)
    {
        var (ch, done) = fixContext.Program.GetTypeChecker(ctx);
        try
        {
            var (info, err) = getFixInfos(ch, fixContext, fixContext.ErrorCode, fixContext.Span.Pos);
            if (err != null || info.Count == 0)
            {
                return (null, err);
            }

            List<LsCodeAction> actions = [];
            foreach (var fixInfo in info)
            {
                var (edits, description, ok) = fixInfo.fix.Edits(
                    ctx,
                    fixContext.SourceFile,
                    fixContext.Program.Options(),
                    fixContext.LS.FormatOptions(),
                    fixContext.LS.converters,
                    fixContext.LS.UserPreferences(),
                    fixInfo.symbolName != fixInfo.errorIdentifierText);

                if (ok)
                {
                    actions.Add(new LsCodeAction
                    {
                        Description = description,
                        Changes = edits,
                        FixID = importFixID,
                        FixAllDescription = Diagnostics.Add_all_missing_imports.Localize(LocaleUtil.FromContext(ctx)),
                    });
                }
            }
            return (actions, null);
        }
        finally
        {
            done();
        }
    }

    private static (CombinedCodeActions actions, Exception err) getAllImportCodeActions(Context ctx, CodeFixContext fixContext)
    {
        if (fixContext.SourceFile.FileName().IsDynamic())
        {
            return (null, null);
        }

        List<Diagnostic> importDiags = [];
        foreach (var diag in fixContext.Program.GetSemanticDiagnostics(ctx, fixContext.SourceFile))
        {
            if (isFixableDiagnostic(diag, importFixErrorCodes))
            {
                importDiags.Add(diag);
            }
        }

        if (importDiags.Count == 0)
        {
            return (null, null);
        }

        var (ch, done) = fixContext.Program.GetTypeChecker(ctx);
        try
        {
            var (view, err) = fixContext.LS.getPreparedAutoImportView(fixContext.SourceFile, ch);
            if (err != null)
            {
                return (null, err);
            }

            var importAdder = AutoImportUtil.NewImportAdder(ctx, ch, view, fixContext.LS.FormatOptions(), fixContext.LS.converters, fixContext.LS.UserPreferences());

            foreach (var diag in importDiags)
            {
                err = addImportFromDiagnostic(ch, importAdder, diag, fixContext);
                if (err != null)
                {
                    return (null, err);
                }
            }

            return !importAdder.HasFixes()
                ? (null, null)
                : (new CombinedCodeActions(Diagnostics.Add_all_missing_imports.Localize(LocaleUtil.FromContext(ctx)), importAdder.Edits()), null);
        }
        finally
        {
            done();
        }
    }

    /// <summary>addImportFromDiagnostic finds the best import fix for a diagnostic and adds it to the adder.</summary>
    private static Exception addImportFromDiagnostic(Checker ch, ImportAdder importAdder, Diagnostic diag, CodeFixContext fixContext)
    {
        var (infos, err) = getFixInfos(ch, new CodeFixContext
        {
            SourceFile = fixContext.SourceFile,
            Span = diag.Loc(),
            ErrorCode = diag.Code(),
            Program = fixContext.Program,
            LS = fixContext.LS,
        }, diag.Code(), diag.Pos());
        if (err == null && infos.Count > 0)
        {
            importAdder.AddImportFix(infos[0].fix);
        }
        return err;
    }

    private static (List<fixInfo> info, Exception err) getFixInfos(Checker ch, CodeFixContext fixContext, int errorCode, int pos)
    {
        // Can't compute import fixes for dynamic/untitled files since they don't have real file paths
        if (fixContext.SourceFile.FileName().IsDynamic())
        {
            return ([], null);
        }

        bool isUMDReference = errorCode == Diagnostics.X_0_refers_to_a_UMD_global_but_the_current_file_is_a_module_Consider_adding_an_import_instead.Code();
        var symbolToken = AstNavUtil.GetTokenAtPosition(fixContext.SourceFile, pos);
        if (!isUMDReference && !IsIdentifier(symbolToken))
        {
            return ([], null);
        }

        View view;
        List<fixInfo> info = [];

        if (isUMDReference)
        {
            view = fixContext.LS.getCurrentAutoImportView(fixContext.SourceFile, ch);
            info = getFixesInfoForUMDImport(symbolToken, view, ch);
        }
        else if (errorCode == Diagnostics.X_0_cannot_be_used_as_a_value_because_it_was_imported_using_import_type.Code())
        {
            List<fixInfo> allTypeOnlyFixes = [];
            foreach (var sn in getSymbolNamesToImport(fixContext.SourceFile, ch, symbolToken, fixContext.Program.Options()))
            {
                if (!sn.isTypeOnly)
                {
                    continue;
                }
                var fix = getTypeOnlyPromotionFix(fixContext.SourceFile, symbolToken, sn.name, ch);
                if (fix != null)
                {
                    allTypeOnlyFixes.Add(new fixInfo(fix, sn.name, symbolToken.Text()));
                }
            }

            // For JSX opening tags, there can be separate type-only errors for both the tag name
            // identifier and the JSX namespace identifier. When both produce valid fixes, we
            // disambiguate using the diagnostic message, which quotes the symbol name in single
            // quotes (e.g., "'React' cannot be used as a value..."). If filtering yields nothing
            // (e.g., due to localization), fall back to returning all candidates.
            string diagnosticMessage = fixContext.Diagnostic?.Message.AsString() ?? "";
            if (allTypeOnlyFixes.Count > 1 && diagnosticMessage != "")
            {
                foreach (var fi in allTypeOnlyFixes)
                {
                    if (diagnosticMessage.Contains("'" + fi.symbolName + "'", StringComparison.Ordinal))
                    {
                        info.Add(fi);
                    }
                }
            }
            return (info.Count == 0 ? allTypeOnlyFixes : info, null);
        }
        else
        {
            (view, var err) = fixContext.LS.getPreparedAutoImportView(fixContext.SourceFile, ch);
            if (err != null)
            {
                return ([], err);
            }
            info = getFixesInfoForNonUMDImport(fixContext, symbolToken, view, ch);
        }

        // Sort fixes by preference
        sortFixInfo(info, view);
        return (info, null);
    }

    private static List<fixInfo> getFixesInfoForUMDImport(Node token, View view, Checker ch)
    {
        var umdSymbol = getUmdSymbol(token, ch);
        if (umdSymbol == null)
        {
            return [];
        }

        List<fixInfo> result = [];
        foreach (var fix in view.GetFixes(AutoImportUtil.SymbolToExport(umdSymbol, ch), false, IsValidTypeOnlyAliasUseSite(token), null))
        {
            result.Add(new fixInfo(fix, umdSymbol.Name(), IsIdentifier(token) ? token.Text() : ""));
        }
        return result;
    }

    private static Symbol getUmdSymbol(Node token, Checker ch)
    {
        // try the identifier to see if it is the umd symbol
        var umdSymbol = IsIdentifier(token) ? ch.GetResolvedSymbol(token) : null;
        if (isUMDExportSymbol(umdSymbol))
        {
            return umdSymbol;
        }

        // The error wasn't for the symbolAtLocation, it was for the JSX tag itself, which needs access to e.g. `React`.
        var parent = token.Parent;
        if (IsJsxOpeningLikeElement(parent) && parent.TagName() == token || IsJsxOpeningFragment(parent))
        {
            var location = IsJsxOpeningLikeElement(parent) ? token : parent;
            var parentSymbol = ch.ResolveName(ch.GetJsxNamespace(parent), location, SymbolFlags.Value, false /* excludeGlobals */);
            if (isUMDExportSymbol(parentSymbol))
            {
                return parentSymbol;
            }
        }
        return null;
    }

    private static bool isUMDExportSymbol(Symbol symbol) =>
        symbol?.Declarations() is [{ } first, ..] && IsNamespaceExportDeclaration(first);

    private static List<fixInfo> getFixesInfoForNonUMDImport(CodeFixContext fixContext, Node symbolToken, View view, Checker ch)
    {
        bool isValidTypeOnlyUseSite = IsValidTypeOnlyAliasUseSite(symbolToken);
        var symbolNames = getSymbolNamesToImport(fixContext.SourceFile, ch, symbolToken, fixContext.Program.Options());
        List<fixInfo> allInfo = [];

        // Compute usage position for JSDoc import type fixes
        var (usagePosition, fidelity) = fixContext.LS.converters.ToLSPPosition(fixContext.SourceFile, ScannerUtil.GetTokenPosOfNode(symbolToken, fixContext.SourceFile, false));
        if (!fidelity.IsExact())
        {
            return allInfo;
        }

        foreach (var (symbolName, isTypeOnly) in symbolNames)
        {
            // Type-only imports are handled by the promotion code path, not the auto-import path.
            // "default" is a keyword and not a legal identifier for the import
            if (isTypeOnly || symbolName == "default")
            {
                continue;
            }

            bool isJSXTagName = symbolName == symbolToken.Text() && IsJsxTagName(symbolToken);
            foreach (var export in view.Search(symbolName, isJSXTagName ? QueryKind.CaseInsensitiveMatch : QueryKind.ExactMatch))
            {
                if (isJSXTagName && !(export.Name() == symbolName || export.IsRenameable()))
                {
                    continue;
                }

                foreach (var fix in view.GetFixes(export, isJSXTagName, isValidTypeOnlyUseSite, usagePosition))
                {
                    allInfo.Add(new fixInfo(fix, symbolName, symbolToken.Text(), symbolName != symbolToken.Text()));
                }
            }
        }

        return allInfo;
    }

    private static Fix getTypeOnlyPromotionFix(SourceFile sourceFile, Node symbolToken, string symbolName, Checker ch)
    {
        // Get the symbol at the token location
        var symbol = ch.ResolveName(symbolName, symbolToken, SymbolFlags.Value, true /* excludeGlobals */);
        if (symbol == null)
        {
            return null;
        }

        // Get the type-only alias declaration
        var typeOnlyAliasDeclaration = ch.GetTypeOnlyAliasDeclaration(symbol);
        if (typeOnlyAliasDeclaration == null || GetSourceFileOfNode(typeOnlyAliasDeclaration) != sourceFile)
        {
            return null;
        }

        return new Fix
        {
            AutoImportFix = new AutoImportFix { Kind = AutoImportFixKind.PromoteTypeOnly },
            TypeOnlyAliasDeclaration = typeOnlyAliasDeclaration,
        };
    }

    private static List<symbolNameInfo> getSymbolNamesToImport(SourceFile sourceFile, Checker ch, Node symbolToken, CompilerOptions compilerOptions)
    {
        var parent = symbolToken.Parent;
        string text = symbolToken.Text();
        if ((IsJsxOpeningLikeElement(parent) || IsJsxClosingElement(parent)) &&
            parent.TagName() == symbolToken &&
            jsxModeNeedsExplicitImport(compilerOptions.Jsx))
        {
            string jsxNamespace = ch.GetJsxNamespace(sourceFile.AsNode());
            if (needsJsxNamespaceFix(jsxNamespace, symbolToken, ch))
            {
                List<symbolNameInfo> result = [];
                if (!ScannerUtil.IsIntrinsicJsxName(text))
                {
                    var compSymbol = ch.ResolveName(text, symbolToken, SymbolFlags.Value, false /* excludeGlobals */);
                    if (compSymbol == null)
                    {
                        result.Add(new(text));
                    }
                    else if (ch.GetTypeOnlyAliasDeclaration(compSymbol) != null)
                    {
                        result.Add(new(text, isTypeOnly: true));
                    }
                }
                result.Add(new(jsxNamespace, resolvesToTypeOnly(jsxNamespace)));
                return result;
            }
        }
        return [new(text, resolvesToTypeOnly(text))];

        bool resolvesToTypeOnly(string name) =>
            ch.ResolveName(name, symbolToken, SymbolFlags.Value, true /* excludeGlobals */) is { } symbol && ch.GetTypeOnlyAliasDeclaration(symbol) != null;
    }

    private static bool needsJsxNamespaceFix(string jsxNamespace, Node symbolToken, Checker ch)
    {
        if (ScannerUtil.IsIntrinsicJsxName(symbolToken.Text()))
        {
            return true;
        }
        var namespaceSymbol = ch.ResolveName(jsxNamespace, symbolToken, SymbolFlags.Value, true /* excludeGlobals */);
        if (namespaceSymbol == null)
        {
            return true;
        }
        foreach (var declaration in namespaceSymbol.Declarations())
        {
            if (IsTypeOnlyImportOrExportDeclaration(declaration))
            {
                return (namespaceSymbol.Flags() & SymbolFlags.Value) == 0;
            }
        }
        return false;
    }

    private static bool jsxModeNeedsExplicitImport(JsxEmit jsx) => jsx is JsxEmit.React or JsxEmit.ReactNative;

    /// <summary>
    /// Sort by:
    /// 1. JSX namespace fixes last
    /// 2. Fix comparison using view.CompareFixes
    /// </summary>
    private static void sortFixInfo(List<fixInfo> fixes, View view) => GoSort.SortFunc(fixes, (a, b) =>
    {
        // JSX namespace fixes should come last
        int cmp = CoreUtil.CompareBooleans(a.isJsxNamespaceFix, b.isJsxNamespaceFix);
        return cmp != 0 ? cmp : view.CompareFixesForSorting(a.fix, b.fix);
    });
}
