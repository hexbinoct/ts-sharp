// Ported from TypeScript v7.1.2: tsc/internal/compiler/program.go (lines 1080-1657: verifyCompilerOptions,
// blockEmittingOfFile, IsEmitBlocked, verifyProjectReferences, hasZeroOrOneAsteriskCharacter,
// moduleResolutionSupportsPackageJsonExportsAndImports, emitModuleKindIsNonNodeESM)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Json;
using TsSharp.NativePath;
using TsSharp.OutputPathing;
using TsSharp.Parsing;
using TsSharp.Scanning;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Compiling;

public sealed partial class Program
{
    internal void verifyCompilerOptions()
    {
        var options = Options();

        SourceFile sourceFile() => opts.Config.ConfigFile?.SourceFile;

        RootedFilePath configFilePath()
        {
            var file = sourceFile();
            if (file != null)
            {
                return file.FileName();
            }
            return default;
        }

        bool compilerOptionsPropertyComputed = false;
        PropertyAssignment compilerOptionsPropertyValue = null;
        PropertyAssignment getCompilerOptionsPropertySyntax()
        {
            if (!compilerOptionsPropertyComputed)
            {
                compilerOptionsPropertyValue = TsOptionsUtil.ForEachTsConfigPropArray(sourceFile(), "compilerOptions", static (PropertyAssignment p) => p);
                compilerOptionsPropertyComputed = true;
            }
            return compilerOptionsPropertyValue;
        }

        bool compilerOptionsObjectLiteralComputed = false;
        ObjectLiteralExpression compilerOptionsObjectLiteralValue = null;
        ObjectLiteralExpression getCompilerOptionsObjectLiteralSyntax()
        {
            if (!compilerOptionsObjectLiteralComputed)
            {
                var compilerOptionsProperty = getCompilerOptionsPropertySyntax();
                if (compilerOptionsProperty != null &&
                    compilerOptionsProperty.Initializer != null &&
                    AstUtil.IsObjectLiteralExpression(compilerOptionsProperty.Initializer))
                {
                    compilerOptionsObjectLiteralValue = compilerOptionsProperty.Initializer.AsObjectLiteralExpression();
                }
                compilerOptionsObjectLiteralComputed = true;
            }
            return compilerOptionsObjectLiteralValue;
        }

        Diagnostic createOptionDiagnosticInObjectLiteralSyntax(ObjectLiteralExpression objectLiteral, bool onKey, string key1, string key2, Message message, params object[] args)
        {
            var diag = TsOptionsUtil.ForEachPropertyAssignment(objectLiteral, key1, property =>
                TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(sourceFile(), onKey ? property.Name() : property.Initializer, message, args), key2);
            if (diag != null)
            {
                (programDiagnostics ??= []).Add(diag);
            }
            return diag;
        }

        Diagnostic createCompilerOptionsDiagnostic(Message message, params object[] args)
        {
            var compilerOptionsProperty = getCompilerOptionsPropertySyntax();
            Diagnostic diag;
            if (compilerOptionsProperty != null)
            {
                diag = TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(sourceFile(), compilerOptionsProperty.Name(), message, args);
            }
            else
            {
                diag = AstUtil.NewCompilerDiagnostic(message, args);
            }
            (programDiagnostics ??= []).Add(diag);
            return diag;
        }

        Diagnostic createDiagnosticForOption(bool onKey, string option1, string option2, Message message, params object[] args)
        {
            var diag = createOptionDiagnosticInObjectLiteralSyntax(getCompilerOptionsObjectLiteralSyntax(), onKey, option1, option2, message, args);
            diag ??= createCompilerOptionsDiagnostic(message, args);
            return diag;
        }

        void createDiagnosticForOptionName(Message message, string option1, string option2, params object[] args)
        {
            var newArgs = new object[args.Length + 2];
            newArgs[0] = option1;
            newArgs[1] = option2;
            args.CopyTo(newArgs, 2);
            createDiagnosticForOption(true /*onKey*/, option1, option2, message, newArgs);
        }

        void createOptionValueDiagnostic(string option1, Message message, params object[] args)
        {
            createDiagnosticForOption(false /*onKey*/, option1, "", message, args);
        }

        void createRemovedOptionDiagnostic(string name, string value, string useInstead)
        {
            Message message;
            object[] args;
            if (value == "")
            {
                message = Diagnostics.Option_0_has_been_removed_Please_remove_it_from_your_configuration;
                args = [name];
            }
            else
            {
                message = Diagnostics.Option_0_1_has_been_removed_Please_remove_it_from_your_configuration;
                args = [name, value];
            }

            var diag = createDiagnosticForOption(value == "", name, "", message, args);
            if (useInstead != "")
            {
                diag.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.Use_0_instead, useInstead));
            }
        }

        // Removed in TS7

        if (!options.BaseUrl.IsEmpty)
        {
            // BaseUrl will have been turned absolute by this point.
            string useInstead = "";
            if (!configFilePath().IsEmpty)
            {
                string relative = TsPathUtil.GetRelativePathFromFile(configFilePath().AsString(), options.BaseUrl.AsString(), caseSensitivity);
                if (!(relative.StartsWith("./", StringComparison.Ordinal) || relative.StartsWith("../", StringComparison.Ordinal)))
                {
                    relative = "./" + relative;
                }
                string suggestion = TsPathUtil.CombinePaths(relative, "*");
                var (json, err) = JsonUtil.Marshal(suggestion);
                if (err != null)
                {
                    throw err;
                }
                useInstead = "\"paths\": {\"*\": [" + json + "]}";
            }
            createRemovedOptionDiagnostic("baseUrl", "", useInstead);
        }

        if (!options.OutFile.IsEmpty)
        {
            createRemovedOptionDiagnostic("outFile", "", "");
        }

        if (options.Target == ScriptTarget.ES5)
        {
            createRemovedOptionDiagnostic("target", "ES5", "");
        }

        if (options.Module == ModuleKind.AMD)
        {
            createRemovedOptionDiagnostic("module", "AMD", "");
        }
        if (options.Module == ModuleKind.System)
        {
            createRemovedOptionDiagnostic("module", "System", "");
        }
        if (options.Module == ModuleKind.UMD)
        {
            createRemovedOptionDiagnostic("module", "UMD", "");
        }

        if (options.ModuleResolution == ModuleResolutionKind.Classic)
        {
            createRemovedOptionDiagnostic("moduleResolution", "Classic", "");
        }

        if (options.AlwaysStrict.IsFalse())
        {
            createRemovedOptionDiagnostic("alwaysStrict", "false", "");
        }

        if (options.ESModuleInterop.IsFalse())
        {
            createRemovedOptionDiagnostic("esModuleInterop", "false", "");
        }

        if (options.AllowSyntheticDefaultImports.IsFalse())
        {
            createRemovedOptionDiagnostic("allowSyntheticDefaultImports", "false", "");
        }

        if (options.ModuleResolution == ModuleResolutionKind.Node10)
        {
            createRemovedOptionDiagnostic("moduleResolution", "node10", "");
        }

        if (!options.DownlevelIteration.IsUnknown())
        {
            createRemovedOptionDiagnostic("downlevelIteration", "", "");
        }

        if (options.StrictPropertyInitialization.IsTrue() && !options.GetStrictOptionValue(options.StrictNullChecks))
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1, "strictPropertyInitialization", "strictNullChecks");
        }
        if (options.ExactOptionalPropertyTypes.IsTrue() && !options.GetStrictOptionValue(options.StrictNullChecks))
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1, "exactOptionalPropertyTypes", "strictNullChecks");
        }

        if (options.IsolatedDeclarations.IsTrue())
        {
            if (options.GetAllowJS())
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_with_option_1, "allowJs", "isolatedDeclarations");
            }
            if (!options.GetEmitDeclarations())
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1_or_option_2, "isolatedDeclarations", "declaration", "composite");
            }
        }

        if (options.InlineSourceMap.IsTrue())
        {
            if (options.SourceMap.IsTrue())
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_with_option_1, "sourceMap", "inlineSourceMap");
            }
            if (!options.MapRoot.IsEmpty)
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_with_option_1, "mapRoot", "inlineSourceMap");
            }
        }

        if (options.Composite.IsTrue())
        {
            if (options.Declaration.IsFalse())
            {
                createDiagnosticForOptionName(Diagnostics.Composite_projects_may_not_disable_declaration_emit, "declaration", "");
            }
            if (options.Incremental.IsFalse())
            {
                createDiagnosticForOptionName(Diagnostics.Composite_projects_may_not_disable_incremental_compilation, "declaration", "");
            }
        }

        if (options.TsBuildInfoFile.IsEmpty && options.Incremental.IsTrue() && options.ConfigFilePath.IsEmpty)
        {
            createCompilerOptionsDiagnostic(Diagnostics.Option_incremental_is_only_valid_with_a_known_configuration_file_like_tsconfig_json_or_when_tsBuildInfoFile_is_explicitly_provided);
        }

        verifyProjectReferences();

        if (options.Composite.IsTrue())
        {
            var rootPaths = new Set<PathKey>();
            foreach (var fileName in opts.Config.FileNames() ?? [])
            {
                rootPaths.Add(caseSensitivity.PathKey(fileName.AsPath()));
            }

            foreach (var file in files)
            {
                var rootPath = file.PathKey();
                var canonical = file.CanonicalSourceFile();
                if (canonical != null)
                {
                    rootPath = canonical.PathKey();
                }
                if (CompilerUtil.sourceFileMayBeEmitted(file, this, false, false) && !rootPaths.Has(rootPath))
                {
                    addProcessingDiagnostic(new processingDiagnostic
                    {
                        kind = processingDiagnosticKind.ExplainingFileInclude,
                        explanation = new includeExplainingDiagnostic
                        {
                            file = file.PathKey(),
                            message = Diagnostics.File_0_is_not_listed_within_the_file_list_of_project_1_Projects_must_list_all_files_or_use_an_include_pattern,
                            args = [file.FileName().AsString(), configFilePath().AsString()],
                        },
                    });
                }
            }
        }

        Diagnostic forEachOptionPathsSyntax(Func<PropertyAssignment, Diagnostic> callback) =>
            TsOptionsUtil.ForEachPropertyAssignment(getCompilerOptionsObjectLiteralSyntax(), "paths", callback);

        Diagnostic createDiagnosticForOptionPaths(bool onKey, string key, Message message, params object[] args)
        {
            var diag = forEachOptionPathsSyntax(pathProp =>
            {
                if (AstUtil.IsObjectLiteralExpression(pathProp.Initializer))
                {
                    return createOptionDiagnosticInObjectLiteralSyntax(pathProp.Initializer.AsObjectLiteralExpression(), onKey, key, "", message, args);
                }
                return null;
            });
            diag ??= createCompilerOptionsDiagnostic(message, args);
            return diag;
        }

        Diagnostic createDiagnosticForOptionPathKeyValue(string key, int valueIndex, Message message, params object[] args)
        {
            var diag = forEachOptionPathsSyntax(pathProp =>
            {
                if (AstUtil.IsObjectLiteralExpression(pathProp.Initializer))
                {
                    return TsOptionsUtil.ForEachPropertyAssignment(pathProp.Initializer.AsObjectLiteralExpression(), key, keyProps =>
                    {
                        var initializer = keyProps.Initializer;
                        if (AstUtil.IsArrayLiteralExpression(initializer))
                        {
                            var elements = initializer.ElementList();
                            if (elements != null && elements.Nodes.Length > valueIndex)
                            {
                                var d = TsOptionsUtil.CreateDiagnosticForNodeInSourceFile(sourceFile(), elements.Nodes[valueIndex], message, args);
                                (programDiagnostics ??= []).Add(d);
                                return d;
                            }
                        }
                        return null;
                    });
                }
                return null;
            });
            diag ??= createCompilerOptionsDiagnostic(message, args);
            return diag;
        }

        if (options.Paths != null)
        {
            foreach (var (key, value) in options.Paths.Entries())
            {
                // !!! This code does not handle cases where where the path mappings have the wrong types,
                // as that information is mostly lost during the parsing process.
                if (!CompilerUtil.hasZeroOrOneAsteriskCharacter(key))
                {
                    createDiagnosticForOptionPaths(true /*onKey*/, key, Diagnostics.Pattern_0_can_have_at_most_one_Asterisk_character, key);
                }
                if (value == null)
                {
                    createDiagnosticForOptionPaths(false /*onKey*/, key, Diagnostics.Substitutions_for_pattern_0_should_be_an_array, key);
                }
                else if (value.Length == 0)
                {
                    createDiagnosticForOptionPaths(false /*onKey*/, key, Diagnostics.Substitutions_for_pattern_0_shouldn_t_be_an_empty_array, key);
                }
                for (int i = 0; i < (value?.Length ?? 0); i++)
                {
                    string subst = value[i];
                    if (!CompilerUtil.hasZeroOrOneAsteriskCharacter(subst))
                    {
                        createDiagnosticForOptionPathKeyValue(key, i, Diagnostics.Substitution_0_in_pattern_1_can_have_at_most_one_Asterisk_character, subst, key);
                    }
                    if (!TsPathUtil.PathIsRelative(subst) && !TsPathUtil.PathIsAbsolute(subst))
                    {
                        createDiagnosticForOptionPathKeyValue(key, i, Diagnostics.Non_relative_paths_are_not_allowed_Did_you_forget_a_leading_Slash);
                    }
                    else if (NativePathUtil.IsNetworkPath(TsPathUtil.GetNormalizedAbsolutePath(subst, options.GetPathsBasePath(GetCurrentDirectory()))))
                    {
                        createDiagnosticForOptionPathKeyValue(key, i, Diagnostics.Network_path_0_is_not_supported, subst);
                    }
                }
            }
        }

        if (options.SourceMap.IsFalseOrUnknown() && options.InlineSourceMap.IsFalseOrUnknown())
        {
            if (options.InlineSources.IsTrue())
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_can_only_be_used_when_either_option_inlineSourceMap_or_option_sourceMap_is_provided, "inlineSources", "");
            }
            if (!options.SourceRoot.IsEmpty)
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_can_only_be_used_when_either_option_inlineSourceMap_or_option_sourceMap_is_provided, "sourceRoot", "");
            }
        }

        if (!options.MapRoot.IsEmpty && !(options.SourceMap.IsTrue() || options.DeclarationMap.IsTrue()))
        {
            // Error to specify --mapRoot without --sourcemap
            createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1_or_option_2, "mapRoot", "sourceMap", "declarationMap");
        }

        if (!options.DeclarationDir.IsEmpty)
        {
            if (!options.GetEmitDeclarations())
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1_or_option_2, "declarationDir", "declaration", "composite");
            }
        }

        if (options.DeclarationMap.IsTrue() && !options.GetEmitDeclarations())
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1_or_option_2, "declarationMap", "declaration", "composite");
        }

        if (options.Lib != null && options.NoLib.IsTrue())
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_with_option_1, "lib", "noLib");
        }

        if (options.IsolatedModules.IsTrue() || options.VerbatimModuleSyntax.IsTrue())
        {
            if (options.PreserveConstEnums.IsFalse())
            {
                createDiagnosticForOptionName(Diagnostics.Option_preserveConstEnums_cannot_be_disabled_when_0_is_enabled, options.VerbatimModuleSyntax.IsTrue() ? "verbatimModuleSyntax" : "isolatedModules", "preserveConstEnums");
            }
        }

        if (!options.OutDir.IsEmpty ||
            !options.RootDir.IsEmpty ||
            !options.SourceRoot.IsEmpty ||
            !options.MapRoot.IsEmpty ||
            (options.GetEmitDeclarations() && !options.DeclarationDir.IsEmpty))
        {
            // !!! sheetal checkSourceFilesBelongToPath - for root Dir and configFile - explaining why file is in the program
            var dir = CommonSourceDirectory();
            if (!options.OutDir.IsEmpty && dir.IsEmpty && Array.Exists(files, static f => f.FileName().RootLength() > 1))
            {
                createDiagnosticForOptionName(Diagnostics.Cannot_find_the_common_subdirectory_path_for_the_input_files, "outDir", "");
            }
        }

        if (!options.NoEmit.IsTrue() &&
            !options.Composite.IsTrue() &&
            options.RootDir.IsEmpty &&
            !options.ConfigFilePath.IsEmpty &&
            (!options.OutDir.IsEmpty ||
                (options.GetEmitDeclarations() && !options.DeclarationDir.IsEmpty) ||
                !options.OutFile.IsEmpty))
        {
            // Check if rootDir inferred changed and issue diagnostic
            var dir = CommonSourceDirectory();
            List<RootedFilePath> emittedFiles = null;
            foreach (var file in files)
            {
                if (!file.IsDeclarationFile && CompilerUtil.sourceFileMayBeEmitted(file, this, false, false))
                {
                    (emittedFiles ??= []).Add(file.FileName());
                }
            }
            var dir59 = OutputPathsUtil.GetComputedCommonSourceDirectory(emittedFiles?.ToArray(), BaseDirectory(), CaseSensitivity());
            if (!dir59.IsEmpty && caseSensitivity.ComparePaths(dir.AsPath(), dir59.AsPath()) != 0)
            {
                // change in layout
                string option1;
                if (!options.OutFile.IsEmpty)
                {
                    option1 = "outFile";
                }
                else if (!options.OutDir.IsEmpty)
                {
                    option1 = "outDir";
                }
                else
                {
                    option1 = "declarationDir";
                }
                string option2 = "";
                if (options.OutFile.IsEmpty && !options.OutDir.IsEmpty)
                {
                    option2 = "declarationDir";
                }
                string commonSourceDirectory = dir59.AsString();
                var (relativePath, ok) = caseSensitivity.RelativePathFromFileToPath(options.ConfigFilePath, dir59.AsPath());
                if (ok)
                {
                    commonSourceDirectory = relativePath.AsModuleSpecifier().AsString();
                }
                var diag = createDiagnosticForOption(
                    true /*onKey*/,
                    option1,
                    option2,
                    Diagnostics.The_common_source_directory_of_0_is_1_The_rootDir_setting_must_be_explicitly_set_to_this_or_another_path_to_adjust_your_output_s_file_layout,
                    options.ConfigFilePath.BaseName(),
                    commonSourceDirectory);
                diag.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.Visit_https_Colon_Slash_Slashaka_ms_Slashts6_for_migration_information));
            }
        }

        if (options.CheckJs.IsTrue() && !options.GetAllowJS())
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1, "checkJs", "allowJs");
        }

        if (options.EmitDeclarationOnly.IsTrue())
        {
            if (!options.GetEmitDeclarations())
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1_or_option_2, "emitDeclarationOnly", "declaration", "composite");
            }
        }

        if (options.EmitDecoratorMetadata.IsTrue() && options.ExperimentalDecorators.IsFalseOrUnknown())
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1, "emitDecoratorMetadata", "experimentalDecorators");
        }

        if (!string.IsNullOrEmpty(options.JsxFactory))
        {
            if (!string.IsNullOrEmpty(options.ReactNamespace))
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_with_option_1, "reactNamespace", "jsxFactory");
            }
            if (options.Jsx == JsxEmit.ReactJSX || options.Jsx == JsxEmit.ReactJSXDev)
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_when_option_jsx_is_1, "jsxFactory", options.Jsx.String());
            }
            if (ParserUtil.ParseIsolatedEntityName(options.JsxFactory) == null)
            {
                createOptionValueDiagnostic("jsxFactory", Diagnostics.Invalid_value_for_jsxFactory_0_is_not_a_valid_identifier_or_qualified_name, options.JsxFactory);
            }
        }
        else if (!string.IsNullOrEmpty(options.ReactNamespace) && !ScannerUtil.IsIdentifierText(options.ReactNamespace, LanguageVariant.Standard))
        {
            createOptionValueDiagnostic("reactNamespace", Diagnostics.Invalid_value_for_reactNamespace_0_is_not_a_valid_identifier, options.ReactNamespace);
        }

        if (!string.IsNullOrEmpty(options.JsxFragmentFactory))
        {
            if (string.IsNullOrEmpty(options.JsxFactory))
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_without_specifying_option_1, "jsxFragmentFactory", "jsxFactory");
            }
            if (options.Jsx == JsxEmit.ReactJSX || options.Jsx == JsxEmit.ReactJSXDev)
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_when_option_jsx_is_1, "jsxFragmentFactory", options.Jsx.String());
            }
            if (ParserUtil.ParseIsolatedEntityName(options.JsxFragmentFactory) == null)
            {
                createOptionValueDiagnostic("jsxFragmentFactory", Diagnostics.Invalid_value_for_jsxFragmentFactory_0_is_not_a_valid_identifier_or_qualified_name, options.JsxFragmentFactory);
            }
        }

        if (!string.IsNullOrEmpty(options.ReactNamespace))
        {
            if (options.Jsx == JsxEmit.ReactJSX || options.Jsx == JsxEmit.ReactJSXDev)
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_when_option_jsx_is_1, "reactNamespace", options.Jsx.String());
            }
        }

        if (!string.IsNullOrEmpty(options.JsxImportSource))
        {
            if (options.Jsx == JsxEmit.React)
            {
                createDiagnosticForOptionName(Diagnostics.Option_0_cannot_be_specified_when_option_jsx_is_1, "jsxImportSource", options.Jsx.String());
            }
        }

        var moduleKind = options.GetEmitModuleKind();

        if (options.AllowImportingTsExtensions.IsTrue() && !(options.NoEmit.IsTrue() || options.EmitDeclarationOnly.IsTrue() || options.RewriteRelativeImportExtensions.IsTrue()))
        {
            createOptionValueDiagnostic("allowImportingTsExtensions", Diagnostics.Option_allowImportingTsExtensions_can_only_be_used_when_one_of_noEmit_emitDeclarationOnly_or_rewriteRelativeImportExtensions_is_set);
        }

        var moduleResolution = options.GetModuleResolutionKind();
        if (options.ResolvePackageJsonExports.IsTrue() && !CompilerUtil.moduleResolutionSupportsPackageJsonExportsAndImports(moduleResolution))
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_can_only_be_used_when_moduleResolution_is_set_to_node16_nodenext_or_bundler, "resolvePackageJsonExports", "");
        }
        if (options.ResolvePackageJsonImports.IsTrue() && !CompilerUtil.moduleResolutionSupportsPackageJsonExportsAndImports(moduleResolution))
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_can_only_be_used_when_moduleResolution_is_set_to_node16_nodenext_or_bundler, "resolvePackageJsonImports", "");
        }
        if (options.CustomConditions != null && !CompilerUtil.moduleResolutionSupportsPackageJsonExportsAndImports(moduleResolution))
        {
            createDiagnosticForOptionName(Diagnostics.Option_0_can_only_be_used_when_moduleResolution_is_set_to_node16_nodenext_or_bundler, "customConditions", "");
        }

        if (moduleResolution == ModuleResolutionKind.Bundler && !CompilerUtil.emitModuleKindIsNonNodeESM(moduleKind) && moduleKind != ModuleKind.Preserve && moduleKind != ModuleKind.CommonJS)
        {
            createOptionValueDiagnostic("moduleResolution", Diagnostics.Option_0_can_only_be_used_when_module_is_set_to_preserve_commonjs_or_es2015_or_later, "bundler");
        }

        if (ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext &&
            !(ModuleResolutionKind.Node16 <= moduleResolution && moduleResolution <= ModuleResolutionKind.NodeNext))
        {
            string moduleKindName = moduleKind.String();
            string moduleResolutionName;
            if (CoreUtil.ModuleKindToModuleResolutionKind.TryGetValue(moduleKind, out var v))
            {
                moduleResolutionName = v.String();
            }
            else
            {
                moduleResolutionName = "Node16";
            }
            createOptionValueDiagnostic("moduleResolution", Diagnostics.Option_moduleResolution_must_be_set_to_0_or_left_unspecified_when_option_module_is_set_to_1, moduleResolutionName, moduleKindName);
        }
        else if (ModuleResolutionKind.Node16 <= moduleResolution && moduleResolution <= ModuleResolutionKind.NodeNext &&
            !(ModuleKind.Node16 <= moduleKind && moduleKind <= ModuleKind.NodeNext))
        {
            string moduleResolutionName = moduleResolution.String();
            createOptionValueDiagnostic("module", Diagnostics.Option_module_must_be_set_to_0_when_option_moduleResolution_is_set_to_1, moduleResolutionName, moduleResolutionName);
        }

        // !!! The below needs filesByName, which is not equivalent to p.filesByPath.

        // If the emit is enabled make sure that every output file is unique and not overwriting any of the input files
        if (!options.NoEmit.IsTrue() && !options.SuppressOutputPathCheck.IsTrue())
        {
            var emitFilesSeen = new Set<PathKey>();

            // Verify that all the emit files are unique and don't overwrite input files
            void verifyEmitFilePath(RootedFilePath emitFileName)
            {
                if (!emitFileName.IsEmpty)
                {
                    var emitFilePath = PathKeyForFileName(emitFileName);
                    // Report error if the output overwrites input file
                    if (filesByPath.ContainsKey(emitFilePath))
                    {
                        var diag = AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_write_file_0_because_it_would_overwrite_input_file, emitFileName);
                        if (configFilePath().IsEmpty)
                        {
                            // The program is from either an inferred project or an external project
                            diag.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.Adding_a_tsconfig_json_file_will_help_organize_projects_that_contain_both_TypeScript_and_JavaScript_files_Learn_more_at_https_Colon_Slash_Slashaka_ms_Slashtsconfig));
                        }
                        blockEmittingOfFile(emitFileName, diag);
                    }

                    // Report error if multiple files write into same file
                    if (emitFilesSeen.Has(emitFilePath))
                    {
                        // Already seen the same emit file - report error
                        blockEmittingOfFile(emitFileName, AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_write_file_0_because_it_would_be_overwritten_by_multiple_input_files, emitFileName));
                    }
                    else
                    {
                        emitFilesSeen.Add(emitFilePath);
                    }
                }
            }

            var externalOutputSourceFiles = new List<SourceFile>();
            foreach (var sf in SourceFiles())
            {
                if (sf.ContentMapper() != "" &&
                    !IsSourceFileFromExternalLibrary(sf) &&
                    GetProjectReferenceFromSource(sf.PathKey()) == null)
                {
                    externalOutputSourceFiles.Add(sf);
                }
            }
            OutputPathsUtil.ForEachEmittedFile(this, options, (emitFileNames, _) =>
            {
                verifyEmitFilePath(emitFileNames.JsFilePath());
                verifyEmitFilePath(emitFileNames.SourceMapFilePath());
                verifyEmitFilePath(emitFileNames.DeclarationFilePath());
                verifyEmitFilePath(emitFileNames.DeclarationMapPath());
                verifyEmitFilePath(emitFileNames.ExternalOutputFilePath());
                return false;
            }, getSourceFilesToEmit(null, false, false), externalOutputSourceFiles.ToArray(), false);
            verifyEmitFilePath(opts.Config.GetBuildInfoFileName());
        }
    }

    internal void blockEmittingOfFile(RootedFilePath emitFileName, Diagnostic diag)
    {
        hasEmitBlockingDiagnostics.Add(PathKeyForFileName(emitFileName));
        (programDiagnostics ??= []).Add(diag);
    }

    public bool IsEmitBlocked(RootedFilePath emitFileName) => hasEmitBlockingDiagnostics.Has(PathKeyForFileName(emitFileName));

    internal void verifyProjectReferences()
    {
        var buildInfoFileName = !Options().SuppressOutputPathCheck.IsTrue() ? opts.Config.GetBuildInfoFileName() : default;
        void createDiagnosticForReference(ParsedCommandLine config, int index, Message message, params object[] args)
        {
            var diag = TsOptionsUtil.CreateDiagnosticAtReferenceSyntax(config, index, message, args);
            diag ??= AstUtil.NewCompilerDiagnostic(message, args);
            (programDiagnostics ??= []).Add(diag);
        }

        RangeResolvedProjectReference((path, config, parent, index) =>
        {
            var @ref = parent.ProjectReferences()[index];
            // !!! Deprecated in 5.0 and removed since 5.5
            // verifyRemovedProjectReference(ref, parent, index);
            if (config == null)
            {
                createDiagnosticForReference(parent, index, Diagnostics.File_0_not_found, @ref.Path);
                return true;
            }
            var refOptions = config.CompilerOptions();
            if (!refOptions.Composite.IsTrue() || refOptions.NoEmit.IsTrue())
            {
                if ((parent.FileNames()?.Length ?? 0) > 0)
                {
                    if (!refOptions.Composite.IsTrue())
                    {
                        createDiagnosticForReference(parent, index, Diagnostics.Referenced_project_0_must_have_setting_composite_Colon_true, @ref.Path);
                    }
                    if (refOptions.NoEmit.IsTrue())
                    {
                        createDiagnosticForReference(parent, index, Diagnostics.Referenced_project_0_may_not_disable_emit, @ref.Path);
                    }
                }
            }
            if (!buildInfoFileName.IsEmpty && buildInfoFileName == config.GetBuildInfoFileName())
            {
                createDiagnosticForReference(parent, index, Diagnostics.Cannot_write_file_0_because_it_will_overwrite_tsbuildinfo_file_generated_by_referenced_project_1, buildInfoFileName, @ref.Path);
                hasEmitBlockingDiagnostics.Add(PathKeyForFileName(buildInfoFileName));
            }
            return true;
        });
    }
}

public static partial class CompilerUtil
{
    internal static bool hasZeroOrOneAsteriskCharacter(string str)
    {
        bool seenAsterisk = false;
        foreach (char ch in str)
        {
            if (ch == '*')
            {
                if (!seenAsterisk)
                {
                    seenAsterisk = true;
                }
                else
                {
                    // have already seen asterisk
                    return false;
                }
            }
        }
        return true;
    }

    internal static bool moduleResolutionSupportsPackageJsonExportsAndImports(ModuleResolutionKind moduleResolution) =>
        moduleResolution >= ModuleResolutionKind.Node16 && moduleResolution <= ModuleResolutionKind.NodeNext ||
        moduleResolution == ModuleResolutionKind.Bundler;

    internal static bool emitModuleKindIsNonNodeESM(ModuleKind moduleKind) =>
        moduleKind >= ModuleKind.ES2015 && moduleKind <= ModuleKind.ESNext;
}
