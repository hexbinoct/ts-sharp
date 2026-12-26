// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 1346-2473: initializeChecker, global and
// module augmentation merging, name resolver callbacks, block-scoped use-before-declaration checks, checkSourceFile,
// checkSourceElement dispatch)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal void initializeChecker()
    {
        // Initialize global symbol table
        // PERF: Go looks at all files and makes a new table in each checker. See GlobalSymbols, also for the exceptions.
        var ambientModuleSymbols = globalSymbols.ambientModules;
        var augmentations = new List<List<Node>>();
        foreach (var file in globalSymbols.files)
        {
            if (!AstUtil.IsExternalOrCommonJSModule(file))
            {
                // It is an error for a non-external-module (i.e. script) to declare its own `globalThis`.
                var fileGlobalThisSymbol = file.Locals.Get("globalThis");
                if (fileGlobalThisSymbol != null)
                {
                    foreach (var d in fileGlobalThisSymbol.Declarations() ?? [])
                    {
                        addDiagnostic(NewDiagnosticForNode(d, Diagnostics.Declaration_name_conflicts_with_built_in_global_identifier_0, "globalThis"));
                    }
                }
            }
            if (file.PatternAmbientModules != null && file.PatternAmbientModules.Count != 0)
            {
                (patternAmbientModules ??= new()).AddRange(file.PatternAmbientModules);
            }
            if (file.ModuleAugmentations != null)
            {
                augmentations.Add(file.ModuleAugmentations);
            }
        }
        if (globalSymbols.table != null)
        {
            foreach (var symbol in globalSymbols.duplicates)
            {
                mergeGlobalSymbol(symbol);
            }
        }
        else
        {
            ambientModuleSymbols = new List<Symbol>();
            mergeGlobalSymbols(ambientModuleSymbols);
        }
        // We do global augmentations separately from module augmentations (and before creating global types) because they
        //  1. Affect global types. We won't have the correct global types until global augmentations are merged. Also,
        //  2. Module augmentation instantiation requires creating the type of a module, which, in turn, can require
        //       checking for an export or property on the module (if export=) which, in turn, can fall back to the
        //       apparent type of the module - either globalObjectType or globalFunctionType - which wouldn't exist if we
        //       did module augmentations prior to finalizing the global types.
        foreach (var list in augmentations)
        {
            foreach (var augmentation in list)
            {
                // Merge 'global' module augmentations. This needs to be done after global symbol table is initialized to
                // make sure that all ambient modules are indexed
                if (AstUtil.IsGlobalScopeAugmentation(augmentation.Parent))
                {
                    mergeModuleAugmentation(augmentation);
                }
            }
        }
        addUndefinedToGlobalsOrErrorOnRedeclaration();
        valueSymbolLinks.Get(undefinedSymbol).resolvedType = undefinedWideningType;
        valueSymbolLinks.Get(argumentsSymbol).resolvedType = getGlobalType("IArguments", 0 /*arity*/, true /*reportErrors*/);
        valueSymbolLinks.Get(unknownSymbol).resolvedType = errorType;
        valueSymbolLinks.Get(globalThisSymbol).resolvedType = newObjectType(ObjectFlags.Anonymous, globalThisSymbol);
        // Initialize special types
        globalArrayType = getGlobalType("Array", 1 /*arity*/, true /*reportErrors*/);
        globalObjectType = getGlobalType("Object", 0 /*arity*/, true /*reportErrors*/);
        globalFunctionType = getGlobalType("Function", 0 /*arity*/, true /*reportErrors*/);
        globalCallableFunctionType = getGlobalStrictFunctionType("CallableFunction");
        globalNewableFunctionType = getGlobalStrictFunctionType("NewableFunction");
        globalStringType = getGlobalType("String", 0 /*arity*/, true /*reportErrors*/);
        globalNumberType = getGlobalType("Number", 0 /*arity*/, true /*reportErrors*/);
        globalBooleanType = getGlobalType("Boolean", 0 /*arity*/, true /*reportErrors*/);
        globalRegExpType = getGlobalType("RegExp", 0 /*arity*/, true /*reportErrors*/);
        anyArrayType = createArrayType(anyType);
        autoArrayType = createArrayType(autoType);
        if (autoArrayType == emptyObjectType)
        {
            // autoArrayType is used as a marker, so even if global Array type is not defined, it needs to be a unique type
            autoArrayType = newAnonymousType(null, null, null, null, null);
        }
        globalReadonlyArrayType = getGlobalType("ReadonlyArray", 1 /*arity*/, false /*reportErrors*/);
        if (globalReadonlyArrayType == emptyGenericType)
        {
            globalReadonlyArrayType = globalArrayType;
        }
        anyReadonlyArrayType = createTypeFromGenericGlobalType(globalReadonlyArrayType, [anyType]);
        globalThisType = getGlobalType("ThisType", 1 /*arity*/, false /*reportErrors*/);
        // Now merge global ambient module declarations
        foreach (var symbol in ambientModuleSymbols)
        {
            mergeGlobalSymbol(symbol);
        }
        mergePatternAmbientModules();
        // merge _nonglobal_ module augmentations.
        // this needs to be done after global symbol table is initialized to make sure that all ambient modules are indexed
        foreach (var list in augmentations)
        {
            foreach (var augmentation in list)
            {
                if (!AstUtil.IsGlobalScopeAugmentation(augmentation.Parent))
                {
                    mergeModuleAugmentation(augmentation);
                }
            }
        }
    }

    /// <summary>One after the other, as Go does it.</summary>
    private void mergeGlobalSymbols(List<Symbol> ambientModuleSymbols)
    {
        foreach (var file in globalSymbols.files)
        {
            if (!AstUtil.IsExternalOrCommonJSModule(file))
            {
                foreach (var (_, symbol) in file.Locals.All())
                {
                    // We defer merging of global ambient module declarations since they may require other global symbols
                    // and types to be resolved. See https://github.com/microsoft/TypeScript/tsc/issues/2953.
                    if (GlobalSymbols.IsAmbientModule(symbol))
                    {
                        ambientModuleSymbols.Add(symbol);
                    }
                    else
                    {
                        mergeGlobalSymbol(symbol);
                    }
                }
            }
            if (file.Symbol != null)
            {
                // Merge in UMD exports with first-in-wins semantics (see #9771)
                foreach (var (name, symbol) in file.GlobalExports.All())
                {
                    if (!globals.Lookup(name).ok)
                    {
                        globals.Set(name, symbol);
                    }
                }
            }
        }
    }

    internal void mergeGlobalSymbol(Symbol symbol)
    {
        var globalSymbol = globals.Get(symbol.Name());
        Symbol merged;
        if (globalSymbol != null)
        {
            merged = mergeSymbol(globalSymbol, symbol, false /*unidirectional*/);
        }
        else
        {
            merged = getMergedSymbol(symbol);
        }
        globals.Set(symbol.Name(), merged);
    }

    // Pattern ambient modules are merged together if they have the same pattern and identical import attributes type.
    internal void mergePatternAmbientModules()
    {
        var groupsByPattern = new Dictionary<string, List<int>>();
        var grouped = new List<PatternAmbientModule>(patternAmbientModules?.Count ?? 0);
        if (patternAmbientModules != null)
        {
            foreach (var module in patternAmbientModules)
            {
                var attributesType = getTypeOfModuleImportAttributes(module.Symbol);
                var groupIndex = -1;
                if (groupsByPattern.TryGetValue(module.Pattern.Text, out var indices))
                {
                    foreach (var index in indices)
                    {
                        if (isTypeIdenticalTo(attributesType, getTypeOfModuleImportAttributes(grouped[index].Symbol)))
                        {
                            groupIndex = index;
                            break;
                        }
                    }
                }
                if (groupIndex == -1)
                {
                    if (indices == null)
                    {
                        indices = new();
                        groupsByPattern[module.Pattern.Text] = indices;
                    }
                    indices.Add(grouped.Count);
                    grouped.Add(new PatternAmbientModule { Pattern = module.Pattern, Symbol = module.Symbol });
                }
                else
                {
                    grouped[groupIndex].Symbol = mergeSymbol(grouped[groupIndex].Symbol, module.Symbol, false /*unidirectional*/);
                }
            }
            foreach (var module in patternAmbientModules)
            {
                if (globals.Lookup(module.Symbol.Name()).ok)
                {
                    globals.Set(module.Symbol.Name(), getMergedSymbol(module.Symbol));
                }
            }
        }
        patternAmbientModules = grouped;
    }

    internal void mergeModuleAugmentation(Node moduleName)
    {
        var moduleNode = moduleName.Parent;
        var moduleAugmentation = moduleNode.AsModuleDeclaration();
        if (moduleAugmentation.Symbol.Declarations()[0] != moduleNode)
        {
            // this is a combined symbol for multiple augmentations within the same file.
            // its symbol already has accumulated information for all declarations
            // so we need to add it just once - do the work only for first declaration
            return;
        }
        if (AstUtil.IsGlobalScopeAugmentation(moduleNode))
        {
            mergeSymbolTable(globals, moduleAugmentation.Symbol.Exports(), false /*unidirectional*/, null /*parent*/);
        }
        else
        {
            // find a module that about to be augmented
            // do not validate names of augmentations that are defined in ambient context
            Message moduleNotFoundError = null;
            if ((moduleName.Parent.Parent.Flags & NodeFlags.Ambient) == 0)
            {
                moduleNotFoundError = Diagnostics.Invalid_module_name_in_augmentation_module_0_cannot_be_found;
            }
            // We ban import attributes on module augmentation declarations.
            var mainModule = resolveExternalModuleNameWorker(moduleName, moduleName, moduleNotFoundError, false /*ignoreErrors*/, true /*isForAugmentation*/, null /*importAttributesType*/);
            if (mainModule == null)
            {
                return;
            }
            // obtain item referenced by 'export='
            mainModule = resolveExternalModuleSymbol(mainModule, false /*dontResolveAlias*/);
            if ((mainModule.Flags() & SymbolFlags.Namespace) != 0)
            {
                // If we're merging an augmentation to a pattern ambient module, we want to
                // perform the merge unidirectionally from the augmentation ('a.foo') to
                // the pattern ('*.foo'), so that 'getMergedSymbol()' on a.foo gives you
                // all the exports both from the pattern and from the augmentation, but
                // 'getMergedSymbol()' on *.foo only gives you exports from *.foo.
                var isPatternTarget = false;
                if (patternAmbientModules != null)
                {
                    foreach (var module in patternAmbientModules)
                    {
                        if (mainModule == getMergedSymbol(module.Symbol))
                        {
                            isPatternTarget = true;
                            break;
                        }
                    }
                }
                if (isPatternTarget)
                {
                    var merged = mergeSymbol(moduleAugmentation.Symbol, mainModule, true /*unidirectional*/);
                    // moduleName will be a StringLiteral since this is not `declare global`.
                    AstUtil.GetSymbolTable(ref patternAmbientModuleAugmentations).Set(moduleName.Text(), merged);
                    AstUtil.GetSymbolTable(ref patternAmbientModuleAugmentationTargets).Set(moduleName.Text(), mainModule);
                }
                else
                {
                    if (mainModule.Exports().Get(AstUtil.InternalSymbolNameExportStar) != null && moduleAugmentation.Symbol.Exports().Len() != 0)
                    {
                        // We may need to merge the module augmentation's exports into the target symbols of the resolved exports
                        var resolvedExports = getResolvedMembersOrExportsOfSymbol(mainModule, MembersOrExportsResolutionKind.ResolvedExports);
                        foreach (var (key, value) in moduleAugmentation.Symbol.Exports().All())
                        {
                            if (resolvedExports.Get(key) != null && mainModule.Exports().Get(key) == null)
                            {
                                mergeSymbol(resolvedExports.Get(key), value, false /*unidirectional*/);
                            }
                        }
                    }
                    mergeSymbol(mainModule, moduleAugmentation.Symbol, false /*unidirectional*/);
                }
            }
            else
            {
                // moduleName will be a StringLiteral since this is not `declare global`.
                error(moduleName, Diagnostics.Cannot_augment_module_0_because_it_resolves_to_a_non_module_entity, moduleName.Text());
            }
        }
    }

    internal void addUndefinedToGlobalsOrErrorOnRedeclaration()
    {
        var name = undefinedSymbol.Name();
        var targetSymbol = globals.Get(name);
        if (targetSymbol != null)
        {
            foreach (var declaration in targetSymbol.Declarations() ?? [])
            {
                if (!AstUtil.IsTypeDeclaration(declaration))
                {
                    addDiagnostic(createDiagnosticForNode(declaration, Diagnostics.Declaration_name_conflicts_with_built_in_global_identifier_0, name));
                }
            }
        }
        else
        {
            globals.Set(name, undefinedSymbol);
        }
    }

    internal NameResolver createNameResolver()
    {
        return new NameResolver
        {
            CompilerOptions = compilerOptions,
            GetSymbolOfDeclaration = getSymbolOfDeclaration,
            Error = error,
            Globals = globals,
            ArgumentsSymbol = argumentsSymbol,
            RequireSymbol = requireSymbol,
            Lookup = getSymbol,
            SymbolReferenced = symbolReferenced,
            SetRequiresScopeChangeCache = setRequiresScopeChangeCache,
            GetRequiresScopeChangeCache = getRequiresScopeChangeCache,
            OnPropertyWithInvalidInitializer = checkAndReportErrorForInvalidInitializer,
            OnFailedToResolveSymbol = onFailedToResolveSymbol,
            OnSuccessfullyResolvedSymbol = onSuccessfullyResolvedSymbol,
        };
    }

    internal NameResolver createNameResolverForSuggestion()
    {
        return new NameResolver
        {
            CompilerOptions = compilerOptions,
            GetSymbolOfDeclaration = getSymbolOfDeclaration,
            Error = error,
            Globals = globals,
            ArgumentsSymbol = argumentsSymbol,
            RequireSymbol = requireSymbol,
            Lookup = getSuggestionForSymbolNameLookup,
            SymbolReferenced = symbolReferenced,
            SetRequiresScopeChangeCache = setRequiresScopeChangeCache,
            GetRequiresScopeChangeCache = getRequiresScopeChangeCache,
        };
    }

    internal void symbolReferenced(Symbol symbol, SymbolFlags meaning)
    {
        symbolReferenceLinks.Get(symbol).referenceKinds |= meaning;
    }

    internal Tristate getRequiresScopeChangeCache(Node node) => nodeLinks.Get(node).declarationRequiresScopeChange;

    internal void setRequiresScopeChangeCache(Node node, Tristate value)
    {
        nodeLinks.Get(node).declarationRequiresScopeChange = value;
    }

    // The invalid initializer error is needed in two situation:
    // 1. When result is undefined, after checking for a missing "this."
    // 2. When result is defined
    internal bool checkAndReportErrorForInvalidInitializer(Node errorLocation, string name, Node propertyWithInvalidInitializer, Symbol result)
    {
        if (!compilerOptions.GetEmitStandardClassFields())
        {
            if (errorLocation != null && result == null && checkAndReportErrorForMissingPrefix(errorLocation, name))
            {
                return true;
            }
            // We have a match, but the reference occurred within a property initializer and the identifier also binds
            // to a local variable in the constructor where the code will be emitted. Note that this is actually allowed
            // with emitStandardClassFields because the scope semantics are different.
            var prop = propertyWithInvalidInitializer.AsPropertyDeclaration();
            var message = CoreUtil.IfElse(errorLocation != null && prop.Type != null && prop.Type.Loc.ContainsInclusive(errorLocation.Pos()),
                Diagnostics.Type_of_instance_member_variable_0_cannot_reference_identifier_1_declared_in_the_constructor,
                Diagnostics.Initializer_of_instance_member_variable_0_cannot_reference_identifier_1_declared_in_the_constructor);
            error(errorLocation, message, ScannerUtil.DeclarationNameToString(prop.Name()), name);
            return true;
        }
        return false;
    }

    internal bool checkAndReportErrorForMissingPrefix(Node errorLocation, string name)
    {
        if (!AstUtil.IsIdentifier(errorLocation) || errorLocation.Text() != name || isTypeReferenceIdentifier(errorLocation) || IsInTypeQuery(errorLocation))
        {
            return false;
        }
        var container = getThisContainer(errorLocation, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
        for (var location = container; location.Parent != null; location = location.Parent)
        {
            if (AstUtil.IsClassLike(location.Parent))
            {
                var classSymbol = getSymbolOfDeclaration(location.Parent);
                if (classSymbol == null)
                {
                    break;
                }
                // Check to see if a static member exists.
                var constructorType = getTypeOfSymbol(classSymbol);
                if (getPropertyOfType(constructorType, name) != null)
                {
                    error(errorLocation, Diagnostics.Cannot_find_name_0_Did_you_mean_the_static_member_1_0, name, symbolToString(classSymbol));
                    return true;
                }
                // No static member is present.
                // Check if we're in an instance method and look for a relevant instance member.
                if (location == container && !AstUtil.IsStatic(location))
                {
                    var instanceType = getDeclaredTypeOfSymbol(classSymbol).AsInterfaceType().thisType;
                    // TODO: GH#18217
                    if (getPropertyOfType(instanceType, name) != null)
                    {
                        error(errorLocation, Diagnostics.Cannot_find_name_0_Did_you_mean_the_instance_member_this_0, name);
                        return true;
                    }
                }
            }
        }
        return false;
    }

    internal void onFailedToResolveSymbol(Node errorLocation, string name, SymbolFlags meaning, Message nameNotFoundMessage)
    {
        // The `const` in a `const` assertion (`x as const`) is a syntactic marker, not a real
        // type reference, and must never be resolved or reported as an unresolvable name.
        if (isConstTypeReferenceName(errorLocation))
        {
            return;
        }
        if (errorLocation != null && (errorLocation.Parent.Kind == Kind.JSDocLink ||
            checkAndReportErrorForMissingPrefix(errorLocation, name) ||
            checkAndReportErrorForExtendingInterface(errorLocation) ||
            checkAndReportErrorForUsingTypeAsNamespace(errorLocation, name, meaning) ||
            checkAndReportErrorForExportingPrimitiveType(errorLocation, name) ||
            checkAndReportErrorForUsingNamespaceAsTypeOrValue(errorLocation, name, meaning) ||
            checkAndReportErrorForUsingTypeAsValue(errorLocation, name, meaning) ||
            checkAndReportErrorForUsingValueAsType(errorLocation, name, meaning)))
        {
            return;
        }
        var declarationName = name;
        if (errorLocation != null && AstUtil.IsIdentifier(errorLocation) && errorLocation.Text() == name)
        {
            declarationName = ScannerUtil.DeclarationNameToString(errorLocation); // use escape sequences from original file
        }
        // Report missing lib first
        var suggestedLib = getSuggestedLibForNonExistentName(name);
        if (suggestedLib != "")
        {
            error(errorLocation, nameNotFoundMessage, declarationName, suggestedLib);
            return;
        }
        // Then spelling suggestions
        var suggestion = getSuggestedSymbolForNonexistentSymbol(errorLocation, name, meaning);
        if (suggestion != null && !(suggestion.ValueDeclaration() != null && AstUtil.IsAmbientModule(suggestion.ValueDeclaration()) && AstUtil.IsGlobalScopeAugmentation(suggestion.ValueDeclaration())))
        {
            var suggestionName = symbolToString(suggestion);
            var isUncheckedJS = isUncheckedJSSuggestion(errorLocation, suggestion, false /*excludeClasses*/);
            var message = CoreUtil.IfElse(meaning == SymbolFlags.Namespace, Diagnostics.Cannot_find_namespace_0_Did_you_mean_1,
                CoreUtil.IfElse(isUncheckedJS, Diagnostics.Could_not_find_name_0_Did_you_mean_1, Diagnostics.Cannot_find_name_0_Did_you_mean_1));
            var diagnostic = NewDiagnosticForNode(errorLocation, message, declarationName, suggestionName);
            if (suggestion.ValueDeclaration() != null)
            {
                diagnostic.AddRelatedInfo(NewDiagnosticForNode(suggestion.ValueDeclaration(), Diagnostics.X_0_is_declared_here, suggestionName));
            }
            addErrorOrSuggestion(!isUncheckedJS, diagnostic);
            return;
        }
        // And then fall back to unspecified "not found"
        error(errorLocation, nameNotFoundMessage, declarationName);
    }

    internal bool checkAndReportErrorForUsingTypeAsNamespace(Node errorLocation, string name, SymbolFlags meaning)
    {
        if (meaning == SymbolFlags.Namespace)
        {
            var symbol = resolveSymbol(resolveName(errorLocation, name, SymbolFlags.Type & ~SymbolFlags.Namespace, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/));
            if (symbol != null)
            {
                var parent = errorLocation.Parent;
                if (AstUtil.IsQualifiedName(parent))
                {
                    Debug.Assert(parent.AsQualifiedName().Left == errorLocation, "Should only be resolving left side of qualified name as a namespace");
                    var propName = parent.AsQualifiedName().Right.Text();
                    var propType = getPropertyOfType(getDeclaredTypeOfSymbol(symbol), propName);
                    if (propType != null)
                    {
                        error(parent, Diagnostics.Cannot_access_0_1_because_0_is_a_type_but_not_a_namespace_Did_you_mean_to_retrieve_the_type_of_the_property_1_in_0_with_0_1, name, propName);
                        return true;
                    }
                }
                error(errorLocation, Diagnostics.X_0_only_refers_to_a_type_but_is_being_used_as_a_namespace_here, name);
                return true;
            }
        }
        return false;
    }

    internal bool checkAndReportErrorForExportingPrimitiveType(Node errorLocation, string name)
    {
        if (isPrimitiveTypeName(name) && errorLocation.Parent.Kind == Kind.ExportSpecifier)
        {
            error(errorLocation, Diagnostics.Cannot_export_0_Only_local_declarations_can_be_exported_from_a_module, name);
            return true;
        }
        return false;
    }

    internal bool checkAndReportErrorForUsingNamespaceAsTypeOrValue(Node errorLocation, string name, SymbolFlags meaning)
    {
        if ((meaning & (SymbolFlags.Value & ~SymbolFlags.Type)) != 0)
        {
            var symbol = resolveSymbol(resolveName(errorLocation, name, SymbolFlags.NamespaceModule, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/));
            if (symbol != null)
            {
                // `export = ns` may legitimately reference a namespace; checkExportAssignment decides
                // whether that is an error, so don't report "cannot use namespace as a value" here.
                if (!isExportAssignmentExpressionName(errorLocation))
                {
                    error(errorLocation, Diagnostics.Cannot_use_namespace_0_as_a_value, name);
                }
                return true;
            }
        }
        else if ((meaning & (SymbolFlags.Type & ~SymbolFlags.Value)) != 0)
        {
            var symbol = resolveSymbol(resolveName(errorLocation, name, SymbolFlags.Module, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/));
            if (symbol != null)
            {
                error(errorLocation, Diagnostics.Cannot_use_namespace_0_as_a_type, name);
                return true;
            }
        }
        return false;
    }

    internal bool checkAndReportErrorForUsingTypeAsValue(Node errorLocation, string name, SymbolFlags meaning)
    {
        if ((meaning & SymbolFlags.Value) != 0)
        {
            if (isPrimitiveTypeName(name))
            {
                var grandparent = errorLocation.Parent.Parent;
                if (grandparent != null && grandparent.Parent != null && AstUtil.IsHeritageClause(grandparent))
                {
                    var heritageKind = grandparent.AsHeritageClause().Token;
                    var containerKind = grandparent.Parent.Kind;
                    if (containerKind == Kind.InterfaceDeclaration && heritageKind == Kind.ExtendsKeyword)
                    {
                        error(errorLocation, Diagnostics.An_interface_cannot_extend_a_primitive_type_like_0_It_can_only_extend_other_named_object_types, name);
                    }
                    else if (AstUtil.IsClassLike(grandparent.Parent) && heritageKind == Kind.ExtendsKeyword)
                    {
                        error(errorLocation, Diagnostics.A_class_cannot_extend_a_primitive_type_like_0_Classes_can_only_extend_constructable_values, name);
                    }
                    else if (AstUtil.IsClassLike(grandparent.Parent) && heritageKind == Kind.ImplementsKeyword)
                    {
                        error(errorLocation, Diagnostics.A_class_cannot_implement_a_primitive_type_like_0_It_can_only_implement_other_named_object_types, name);
                    }
                }
                else
                {
                    error(errorLocation, Diagnostics.X_0_only_refers_to_a_type_but_is_being_used_as_a_value_here, name);
                }
                return true;
            }
            var symbol = resolveSymbol(resolveName(errorLocation, name, SymbolFlags.Type & ~SymbolFlags.Value, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/));
            if (symbol != null)
            {
                var allFlags = getSymbolFlags(symbol);
                if ((allFlags & SymbolFlags.Value) == 0)
                {
                    // `export = SomeType` may legitimately reference a type-only name; checkExportAssignment
                    // decides whether that is an error, so don't report "used as a value" here.
                    if (isExportAssignmentExpressionName(errorLocation))
                    {
                        return true;
                    }
                    if (isES2015OrLaterConstructorName(name))
                    {
                        error(errorLocation, Diagnostics.X_0_only_refers_to_a_type_but_is_being_used_as_a_value_here_Do_you_need_to_change_your_target_library_Try_changing_the_lib_compiler_option_to_es2015_or_later, name);
                    }
                    else if (maybeMappedType(errorLocation, symbol))
                    {
                        error(errorLocation, Diagnostics.X_0_only_refers_to_a_type_but_is_being_used_as_a_value_here_Did_you_mean_to_use_1_in_0, name, CoreUtil.IfElse(name == "K", "P", "K"));
                    }
                    else
                    {
                        error(errorLocation, Diagnostics.X_0_only_refers_to_a_type_but_is_being_used_as_a_value_here, name);
                    }
                    return true;
                }
            }
        }
        return false;
    }

    internal bool maybeMappedType(Node node, Symbol symbol)
    {
        while (true)
        {
            node = node.Parent;
            if (!(AstUtil.IsComputedPropertyName(node) || AstUtil.IsPropertySignatureDeclaration(node)))
            {
                break;
            }
        }
        if (AstUtil.IsTypeLiteralNode(node) && len(node.Members()) == 1)
        {
            var t = getDeclaredTypeOfSymbol(symbol);
            return (t.flags & TypeFlags.Union) != 0 && allTypesAssignableToKindEx(t, TypeFlags.StringOrNumberLiteral, true /*strict*/);
        }
        return false;
    }

    internal bool checkAndReportErrorForUsingValueAsType(Node errorLocation, string name, SymbolFlags meaning)
    {
        if ((meaning & (SymbolFlags.Type & ~SymbolFlags.Namespace)) != 0)
        {
            var symbol = resolveSymbol(resolveName(errorLocation, name, ~SymbolFlags.Type & SymbolFlags.Value, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/));
            if (symbol != null && (symbol.Flags() & SymbolFlags.Namespace) == 0)
            {
                error(errorLocation, Diagnostics.X_0_refers_to_a_value_but_is_being_used_as_a_type_here_Did_you_mean_typeof_0, name);
                return true;
            }
        }
        return false;
    }

    internal string getSuggestedLibForNonExistentName(string name)
    {
        var featureMap = getFeatureMap();
        if (featureMap.TryGetValue(name, out var typeFeatures))
        {
            return typeFeatures[0].lib;
        }
        return "";
    }

    internal Symbol getSuggestedSymbolForNonexistentSymbol(Node location, string outerName, SymbolFlags meaning)
    {
        return resolveNameForSymbolSuggestion(location, outerName, meaning, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/);
    }

    internal Symbol getSuggestionForSymbolNameLookup(SymbolTable symbols, string name, SymbolFlags meaning)
    {
        var symbol = getSymbol(symbols, name, meaning);
        if (symbol != null)
        {
            return symbol;
        }
        IEnumerable<Symbol> extras = null;
        if ((meaning & SymbolFlags.GlobalLookup) != 0)
        {
            extras = getPrimitiveTypeAliasSuggestions(symbols);
        }
        return getSpellingSuggestionForName(name, CoreUtil.ConcatenateSeq(symbols.Values(), extras), meaning);
    }

    // Given a name and a list of symbols whose names are *not* equal to the name, return a spelling suggestion if there is
    // one that is close enough. Names less than length 3 only check for case-insensitive equality, not levenshtein distance.
    //
    // If there is a candidate that's the same except for case, return that.
    // If there is a candidate that's within one edit of the name, return that.
    // Otherwise, return the candidate with the smallest Levenshtein distance,
    //
    // Except for candidates:
    //   - With no name
    //   - Whose meaning doesn't match the `meaning` parameter.
    //   - Whose length differs from the target name by more than 0.34 of the length of the name.
    //   - Whose levenshtein distance is more than 0.4 of the length of the name (0.4 allows 1 substitution/transposition
    //     for every 5 characters, and 1 insertion/deletion at 3 characters)
    internal Symbol getSpellingSuggestionForName(string name, IEnumerable<Symbol> symbols, SymbolFlags meaning)
    {
        string getCandidateName(Symbol candidate)
        {
            var candidateName = AstUtil.SymbolName(candidate);
            if (candidateName.Length == 0 || candidateName[0] == '"' || candidateName[0] == AstUtil.InternalSymbolNamePrefixChar)
            {
                return "";
            }
            if ((candidate.Flags() & meaning) != 0)
            {
                return candidateName;
            }
            if ((candidate.Flags() & SymbolFlags.Alias) != 0)
            {
                var alias = tryResolveAlias(candidate);
                if (alias != null && (alias.Flags() & meaning) != 0)
                {
                    return candidateName;
                }
            }
            return "";
        }
        return CoreUtil.GetSpellingSuggestion(name, symbols, getCandidateName, (a, b) => compareSymbols(a, b));
    }

    internal void onSuccessfullyResolvedSymbol(Node errorLocation, Symbol result, SymbolFlags meaning, Node lastLocation, Node associatedDeclarationForContainingInitializerOrBindingName, bool withinDeferredContext)
    {
        var name = result.Name();
        var isInExternalModule = lastLocation != null && AstUtil.IsSourceFile(lastLocation) && AstUtil.IsExternalOrCommonJSModule(lastLocation.AsSourceFile());
        // Only check for block-scoped variable if we have an error location and are looking for the
        // name with variable meaning
        //      For example,
        //          declare module foo {
        //              interface bar {}
        //          }
        //      const foo/*1*/: foo/*2*/.bar;
        // The foo at /*1*/ and /*2*/ will share same symbol with two meanings:
        // block-scoped variable and namespace module. However, only when we
        // try to resolve name in /*1*/ which is used in variable position,
        // we want to check for block-scoped
        if (errorLocation != null && ((meaning & SymbolFlags.BlockScopedVariable) != 0 || (meaning & (SymbolFlags.Class | SymbolFlags.Enum)) != 0 && (meaning & SymbolFlags.Value) == SymbolFlags.Value))
        {
            var exportOrLocalSymbol = getExportSymbolOfValueSymbolIfExported(result);
            if ((exportOrLocalSymbol.Flags() & (SymbolFlags.BlockScopedVariable | SymbolFlags.Class | SymbolFlags.Enum)) != 0)
            {
                checkResolvedBlockScopedVariable(exportOrLocalSymbol, errorLocation);
            }
        }
        // If we're in an external module, we can't reference value symbols created from UMD export declarations
        if (isInExternalModule && (meaning & SymbolFlags.Value) == SymbolFlags.Value && (errorLocation.Flags & NodeFlags.JSDoc) == 0)
        {
            var merged = getMergedSymbol(result);
            if (len(merged.Declarations()) != 0 && CoreUtil.Every(merged.Declarations(), d =>
                AstUtil.IsNamespaceExportDeclaration(d) || AstUtil.IsSourceFile(d) && d.AsSourceFile().GlobalExports != null))
            {
                errorOrSuggestion(compilerOptions.AllowUmdGlobalAccess != Tristate.TSTrue, errorLocation, Diagnostics.X_0_refers_to_a_UMD_global_but_the_current_file_is_a_module_Consider_adding_an_import_instead, name);
            }
        }
        // If we're in a parameter initializer or binding name, we can't reference the values of the parameter whose initializer we're within or parameters to the right
        if (associatedDeclarationForContainingInitializerOrBindingName != null && !withinDeferredContext && (meaning & SymbolFlags.Value) == SymbolFlags.Value)
        {
            var candidate = getMergedSymbol(getLateBoundSymbol(result));
            var root = AstUtil.GetRootDeclaration(associatedDeclarationForContainingInitializerOrBindingName);
            // A parameter initializer or binding pattern initializer within a parameter cannot refer to itself
            if (candidate == getSymbolOfDeclaration(associatedDeclarationForContainingInitializerOrBindingName))
            {
                error(errorLocation, Diagnostics.Parameter_0_cannot_reference_itself, ScannerUtil.DeclarationNameToString(associatedDeclarationForContainingInitializerOrBindingName.Name()));
            }
            else if (candidate.ValueDeclaration() != null && candidate.ValueDeclaration().Pos() > associatedDeclarationForContainingInitializerOrBindingName.Pos() && root.Parent.Locals() != null && getSymbol(root.Parent.Locals(), candidate.Name(), meaning) == candidate)
            {
                error(errorLocation, Diagnostics.Parameter_0_cannot_reference_identifier_1_declared_after_it, ScannerUtil.DeclarationNameToString(associatedDeclarationForContainingInitializerOrBindingName.Name()), ScannerUtil.DeclarationNameToString(errorLocation));
            }
        }
        if (errorLocation != null && (meaning & SymbolFlags.Value) != 0 && (result.Flags() & SymbolFlags.Alias) != 0 && (result.Flags() & SymbolFlags.Value) == 0 && !AstUtil.IsValidTypeOnlyAliasUseSite(errorLocation))
        {
            var typeOnlyDeclaration = getTypeOnlyAliasDeclarationEx(result, SymbolFlags.Value);
            if (typeOnlyDeclaration != null)
            {
                var message = CoreUtil.IfElse(AstUtil.NodeKindIs(typeOnlyDeclaration, Kind.ExportSpecifier, Kind.ExportDeclaration, Kind.NamespaceExport),
                    Diagnostics.X_0_cannot_be_used_as_a_value_because_it_was_exported_using_export_type,
                    Diagnostics.X_0_cannot_be_used_as_a_value_because_it_was_imported_using_import_type);
                addTypeOnlyDeclarationRelatedInfo(error(errorLocation, message, name), typeOnlyDeclaration, name);
            }
        }
        // Look at 'compilerOptions.isolatedModules' and not 'getIsolatedModules(...)' (which considers 'verbatimModuleSyntax')
        // here because 'verbatimModuleSyntax' will already have an error for importing a type without 'import type'.
        if (compilerOptions.IsolatedModules == Tristate.TSTrue && result != null && isInExternalModule && (meaning & SymbolFlags.Value) == SymbolFlags.Value)
        {
            var isGlobal = getSymbol(globals, name, meaning) == result;
            Symbol nonValueSymbol = null;
            if (isGlobal && AstUtil.IsSourceFile(lastLocation))
            {
                nonValueSymbol = getSymbol(lastLocation.Locals(), name, ~SymbolFlags.Value);
            }
            if (nonValueSymbol != null)
            {
                var importDecl = CoreUtil.Find(nonValueSymbol.Declarations(), d =>
                    AstUtil.NodeKindIs(d, Kind.ImportSpecifier, Kind.ImportClause, Kind.NamespaceImport, Kind.ImportEqualsDeclaration));
                if (importDecl != null && !AstUtil.IsTypeOnlyImportDeclaration(importDecl))
                {
                    error(importDecl, Diagnostics.Import_0_conflicts_with_global_value_used_in_this_file_so_must_be_declared_with_a_type_only_import_when_isolatedModules_is_enabled, name);
                }
            }
        }
    }

    internal void checkResolvedBlockScopedVariable(Symbol result, Node errorLocation)
    {
        Debug.Assert((result.Flags() & SymbolFlags.BlockScopedVariable) != 0 || (result.Flags() & SymbolFlags.Class) != 0 || (result.Flags() & SymbolFlags.Enum) != 0);
        if ((result.Flags() & (SymbolFlags.Function | SymbolFlags.FunctionScopedVariable | SymbolFlags.Assignment)) != 0 && (result.Flags() & SymbolFlags.Class) != 0)
        {
            // constructor functions aren't block scoped
            return;
        }
        // Block-scoped variables cannot be used before their definition
        var declaration = CoreUtil.Find(result.Declarations(), d =>
            AstUtil.IsBlockOrCatchScoped(d) || AstUtil.IsClassLike(d) || AstUtil.IsEnumDeclaration(d));
        if (declaration == null)
        {
            throw new InvalidOperationException("checkResolvedBlockScopedVariable could not find block-scoped declaration");
        }
        if ((declaration.Flags & NodeFlags.Ambient) == 0 && !isBlockScopedNameDeclaredBeforeUse(declaration, errorLocation))
        {
            Diagnostic diagnostic = null;
            var declarationName = ScannerUtil.DeclarationNameToString(AstUtil.GetNameOfDeclaration(declaration));
            if ((result.Flags() & SymbolFlags.BlockScopedVariable) != 0)
            {
                diagnostic = error(errorLocation, Diagnostics.Block_scoped_variable_0_used_before_its_declaration, declarationName);
            }
            else if ((result.Flags() & SymbolFlags.Class) != 0)
            {
                diagnostic = error(errorLocation, Diagnostics.Class_0_used_before_its_declaration, declarationName);
            }
            else if ((result.Flags() & SymbolFlags.RegularEnum) != 0)
            {
                diagnostic = error(errorLocation, Diagnostics.Enum_0_used_before_its_declaration, declarationName);
            }
            else
            {
                Debug.Assert((result.Flags() & SymbolFlags.ConstEnum) != 0);
                if (compilerOptions.GetIsolatedModules())
                {
                    diagnostic = error(errorLocation, Diagnostics.Enum_0_used_before_its_declaration, declarationName);
                }
            }
            if (diagnostic != null)
            {
                diagnostic.AddRelatedInfo(createDiagnosticForNode(declaration, Diagnostics.X_0_is_declared_here, declarationName));
            }
        }
    }

    internal bool isBlockScopedNameDeclaredBeforeUse(Node declaration, Node usage)
    {
        var declarationFile = AstUtil.GetSourceFileOfNode(declaration);
        var useFile = AstUtil.GetSourceFileOfNode(usage);
        var declContainer = AstUtil.GetEnclosingBlockScopeContainer(declaration);
        if (declarationFile != useFile)
        {
            // nodes are in different files and order cannot be determined
            return true;
        }
        // deferred usage in a type context is always OK regardless of the usage position:
        if ((usage.Flags & NodeFlags.JSDoc) != 0 || IsInTypeQuery(usage) || isInAmbientOrTypeNode(usage))
        {
            return true;
        }
        if (declaration.Pos() <= usage.Pos() && !(AstUtil.IsPropertyDeclaration(declaration) && isThisProperty(usage.Parent) && declaration.Initializer() == null && !isExclamationToken(declaration.PostfixToken())))
        {
            // declaration is before usage
            if (declaration.Kind == Kind.BindingElement)
            {
                // still might be illegal if declaration and usage are both binding elements (eg var [a = b, b = b] = [1, 2])
                var errorBindingElement = AstUtil.FindAncestorKind(usage, Kind.BindingElement);
                if (errorBindingElement != null)
                {
                    return AstUtil.FindAncestor(errorBindingElement, AstUtil.IsBindingElement) != AstUtil.FindAncestor(declaration, AstUtil.IsBindingElement) || declaration.Pos() < errorBindingElement.Pos();
                }
                // or it might be illegal if usage happens before parent variable is declared (eg var [a] = a)
                return isBlockScopedNameDeclaredBeforeUse(AstUtil.FindAncestorKind(declaration, Kind.VariableDeclaration), usage);
            }
            else if (declaration.Kind == Kind.VariableDeclaration)
            {
                // still might be illegal if usage is in the initializer of the variable declaration (eg var a = a)
                return !isImmediatelyUsedInInitializerOfBlockScopedVariable(declaration, usage, declContainer);
            }
            else if (AstUtil.IsClassLike(declaration))
            {
                // still might be illegal if the usage is within a computed property name in the class (eg class A { static p = "a"; [A.p]() {} })
                // or when used within a decorator in the class (e.g. `@dec(A.x) class A { static x = "x" }`),
                // except when used in a function that is not an IIFE (e.g., `@dec(() => A.x) class A { ... }`)
                var container = usage;
                while (container != null && container != declaration)
                {
                    if (AstUtil.IsComputedPropertyName(container) && container.Parent.Parent == declaration ||
                        !legacyDecorators && AstUtil.IsDecorator(container) && (container.Parent == declaration ||
                            AstUtil.IsMethodDeclaration(container.Parent) && container.Parent.Parent == declaration ||
                            AstUtil.IsAccessor(container.Parent) && container.Parent.Parent == declaration ||
                            AstUtil.IsPropertyDeclaration(container.Parent) && container.Parent.Parent == declaration ||
                            AstUtil.IsParameterDeclaration(container.Parent) && container.Parent.Parent.Parent == declaration))
                    {
                        break;
                    }
                    container = container.Parent;
                }
                if (container == null || container == declaration)
                {
                    return true;
                }
                if (!legacyDecorators && AstUtil.IsDecorator(container))
                {
                    var n = usage;
                    while (n != null && n != container)
                    {
                        if (AstUtil.IsFunctionLike(n) && AstUtil.GetImmediatelyInvokedFunctionExpression(n) == null)
                        {
                            break;
                        }
                        n = n.Parent;
                    }
                    return n != null && n != container;
                }
                return false;
            }
            else if (AstUtil.IsPropertyDeclaration(declaration))
            {
                // still might be illegal if a self-referencing property initializer (eg private x = this.x)
                return !isPropertyImmediatelyReferencedWithinDeclaration(declaration, usage, false /*stopAtAnyPropertyDeclaration*/);
            }
            else if (AstUtil.IsParameterPropertyDeclaration(declaration, declaration.Parent))
            {
                // foo = this.bar is illegal in emitStandardClassFields when bar is a parameter property
                return !(emitStandardClassFields && AstUtil.GetContainingClass(declaration) == AstUtil.GetContainingClass(usage) && isUsedInFunctionOrInstanceProperty(usage, declaration, declContainer));
            }
            return true;
        }
        // declaration is after usage, but it can still be legal if usage is deferred:
        // 1. inside an export specifier
        // 2. inside a function
        // 3. inside an instance property initializer, a reference to a non-instance property
        //    (except when emitStandardClassFields: true and the reference is to a parameter property)
        // 4. inside a static property initializer, a reference to a static method in the same class
        // 5. inside a TS export= declaration (since we will move the export statement during emit to avoid TDZ)
        if (AstUtil.IsExportSpecifier(usage.Parent) || AstUtil.IsExportAssignment(usage.Parent) && usage.Parent.AsExportAssignment().IsExportEquals)
        {
            // export specifiers do not use the variable, they only make it available for use
            return true;
        }
        // When resolving symbols for exports, the `usage` location passed in can be the export site directly
        if (AstUtil.IsExportAssignment(usage) && usage.AsExportAssignment().IsExportEquals)
        {
            return true;
        }
        if (isUsedInFunctionOrInstanceProperty(usage, declaration, declContainer))
        {
            if (emitStandardClassFields && AstUtil.GetContainingClass(declaration) != null && (AstUtil.IsPropertyDeclaration(declaration) || AstUtil.IsParameterPropertyDeclaration(declaration, declaration.Parent)))
            {
                return !isPropertyImmediatelyReferencedWithinDeclaration(declaration, usage, true /*stopAtAnyPropertyDeclaration*/);
            }
            return true;
        }
        return false;
    }

    internal bool isUsedInFunctionOrInstanceProperty(Node usage, Node declaration, Node declContainer)
    {
        return AstUtil.FindAncestorOrQuit(usage, current =>
        {
            if (current == declContainer)
            {
                return FindAncestorResult.Quit;
            }
            if (AstUtil.IsFunctionLike(current))
            {
                return AstUtil.ToFindAncestorResult(AstUtil.GetImmediatelyInvokedFunctionExpression(current) == null);
            }
            if (AstUtil.IsClassStaticBlockDeclaration(current))
            {
                return AstUtil.ToFindAncestorResult(declaration.Pos() < usage.Pos());
            }

            if (current.Parent != null && AstUtil.IsPropertyDeclaration(current.Parent))
            {
                var propertyDeclaration = current.Parent;
                var initializerOfProperty = propertyDeclaration.Initializer() == current;
                if (initializerOfProperty)
                {
                    if (AstUtil.IsStatic(current.Parent))
                    {
                        if (AstUtil.IsMethodDeclaration(declaration))
                        {
                            return FindAncestorResult.True;
                        }
                        if (AstUtil.IsPropertyDeclaration(declaration) && AstUtil.GetContainingClass(usage) == AstUtil.GetContainingClass(declaration))
                        {
                            var propName = declaration.Name();
                            if (AstUtil.IsIdentifier(propName) || AstUtil.IsPrivateIdentifier(propName))
                            {
                                var t = getTypeOfSymbol(getSymbolOfDeclaration(declaration));
                                var staticBlocks = CoreUtil.Filter(declaration.Parent.Members(), AstUtil.IsClassStaticBlockDeclaration);
                                if (isPropertyInitializedInStaticBlocks(propName, t, staticBlocks, declaration.Parent.Pos(), current.Pos()))
                                {
                                    return FindAncestorResult.True;
                                }
                            }
                        }
                    }
                    else
                    {
                        var isDeclarationInstanceProperty = AstUtil.IsPropertyDeclaration(declaration) && !AstUtil.IsStatic(declaration);
                        if (!isDeclarationInstanceProperty || AstUtil.GetContainingClass(usage) != AstUtil.GetContainingClass(declaration))
                        {
                            return FindAncestorResult.True;
                        }
                    }
                }
            }

            if (current.Parent != null && AstUtil.IsDecorator(current.Parent))
            {
                var decorator = current.Parent.AsDecorator();
                if (decorator.Expression == current)
                {
                    if (AstUtil.IsParameterDeclaration(decorator.Parent))
                    {
                        if (isUsedInFunctionOrInstanceProperty(decorator.Parent.Parent.Parent, declaration, declContainer))
                        {
                            return FindAncestorResult.True;
                        }
                        return FindAncestorResult.Quit;
                    }
                    if (AstUtil.IsMethodDeclaration(decorator.Parent))
                    {
                        if (isUsedInFunctionOrInstanceProperty(decorator.Parent.Parent, declaration, declContainer))
                        {
                            return FindAncestorResult.True;
                        }
                        return FindAncestorResult.Quit;
                    }
                }
            }

            return FindAncestorResult.False;
        }) != null;
    }

    // Return the type-only declaration node (if any) for the given alias symbol (non-transitively)
    internal Node getTypeOnlyAliasDeclaration(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            resolveAlias(symbol);
            return aliasSymbolLinks.Get(symbol).typeOnlyDeclaration;
        }
        return null;
    }

    // Return the first type-only alias declaration node (if any) in the resolution chain that affects
    // the symbol for the given meaning
    internal Node getTypeOnlyAliasDeclarationEx(Symbol symbol, SymbolFlags meaning)
    {
        while ((symbol.Flags() & SymbolFlags.Alias) != 0 && (symbol.Flags() & meaning) == 0)
        {
            var resolved = resolveAlias(symbol);
            ref var links = ref aliasSymbolLinks.Get(symbol);
            if (links.typeOnlyDeclaration != null)
            {
                return links.typeOnlyDeclaration;
            }
            symbol = resolved;
        }
        return null;
    }

    internal Symbol getImmediateAliasedSymbol(Symbol symbol)
    {
        Debug.Assert((symbol.Flags() & SymbolFlags.Alias) != 0, "Should only get Alias here.");
        ref var links = ref aliasSymbolLinks.Get(symbol);
        if (links.immediateTarget == null)
        {
            var node = getDeclarationOfAliasSymbol(symbol);
            if (node == null)
            {
                throw new InvalidOperationException("Unexpected nil in getImmediateAliasedSymbol");
            }
            links.immediateTarget = getTargetOfAliasDeclaration(node, true /*dontRecursivelyResolve*/);
        }
        return links.immediateTarget;
    }

    internal Diagnostic addTypeOnlyDeclarationRelatedInfo(Diagnostic diagnostic, Node typeOnlyDeclaration, string name)
    {
        if (typeOnlyDeclaration == null)
        {
            return diagnostic;
        }
        var isExport = AstUtil.IsExportSpecifier(typeOnlyDeclaration) || AstUtil.IsExportDeclaration(typeOnlyDeclaration) || AstUtil.IsNamespaceExport(typeOnlyDeclaration);
        return diagnostic.AddRelatedInfo(NewDiagnosticForNode(typeOnlyDeclaration, CoreUtil.IfElse(isExport, Diagnostics.X_0_was_exported_here, Diagnostics.X_0_was_imported_here), name));
    }

    internal Symbol getSymbol(SymbolTable symbols, string name, SymbolFlags meaning)
    {
        if ((meaning & SymbolFlags.All) != 0)
        {
            var symbol = getMergedSymbol(symbols.Get(name));
            if (symbol != null)
            {
                if ((symbol.Flags() & meaning) != 0)
                {
                    return symbol;
                }
                if ((symbol.Flags() & SymbolFlags.Alias) != 0)
                {
                    var targetFlags = getSymbolFlags(symbol);
                    // `targetFlags` will be `SymbolFlags.All` if an error occurred in alias resolution; this avoids cascading errors
                    if ((targetFlags & meaning) != 0)
                    {
                        return symbol;
                    }
                }
            }
        }
        // return nil if we can't find a symbol
        return null;
    }

    internal void checkSourceFile(System.Threading.CancellationToken ctx, SourceFile sourceFile, bool checkUnused)
    {
        this.ctx = ctx;
        var links = sourceFileLinks.Get(sourceFile);
        // Go: the tracer's `defer tr.Push(...)()` inside the `if` still pops at function return.
        Action pop = null;
        try
        {
            if (!links.typeChecked)
            {
                var tr = tracer;
                if (tr != null)
                {
                    pop = tr.Push(Phase.Check, "checkSourceFile", new Dictionary<string, object> { ["path"] = sourceFile.FileName() }, true);
                }
                // Grammar checking
                checkGrammarSourceFile(sourceFile);
                renamedBindingElementsInTypes = null;
                checkSourceElements(sourceFile.Statements.Nodes);
                checkDeferredNodes(sourceFile);
                if (AstUtil.IsExternalOrCommonJSModule(sourceFile))
                {
                    checkExternalModuleExports(sourceFile.AsNode());
                    registerForUnusedIdentifiersCheck(sourceFile.AsNode());
                }
                if (!sourceFile.IsDeclarationFile && !isCanceled())
                {
                    checkUnusedRenamedBindingElements();
                }
                produceDeferredDiagnostics();
                reportedUnreachableNodes.Clear();
                links.typeChecked = true;
            }
            if (checkUnused && !links.unusedChecked)
            {
                // The unused identifiers check relies on a full type check having first been performed
                if (!sourceFile.IsDeclarationFile && !isCanceled())
                {
                    checkUnusedIdentifiers(links.identifierCheckNodes?.ToArray());
                }
                links.unusedChecked = true;
            }
            if (isCanceled())
            {
                wasCanceled = true;
            }
            this.ctx = default;
        }
        finally
        {
            pop?.Invoke();
        }
    }

    internal void checkSourceElements(Node[] nodes)
    {
        if (nodes == null)
        {
            return;
        }
        foreach (var node in nodes)
        {
            if (isCanceled())
            {
                break;
            }
            checkSourceElement(node);
        }
    }

    internal bool checkSourceElement(Node node)
    {
        if (node != null)
        {
            var saveCurrentNode = currentNode;
            var saveWithinUnreachableCode = withinUnreachableCode;
            currentNode = node;
            instantiationCount = 0;
            checkSourceElementWorker(node);
            currentNode = saveCurrentNode;
            withinUnreachableCode = saveWithinUnreachableCode;
        }
        return false;
    }

    internal void checkSourceElementWorker(Node node)
    {
        var jsdocs = node.EagerJSDoc(null);
        if (jsdocs != null)
        {
            foreach (var jsdoc in jsdocs)
            {
                checkJSDocComments(jsdoc);
                var tags = jsdoc.AsJSDoc().Tags;
                if (tags != null)
                {
                    foreach (var tag in tags.Nodes ?? [])
                    {
                        checkJSDocComments(tag);
                    }
                }
            }
        }

        if (!withinUnreachableCode && compilerOptions.AllowUnreachableCode != Tristate.TSTrue)
        {
            if (checkSourceElementUnreachable(node))
            {
                withinUnreachableCode = true;
            }
        }

        switch (node.Kind)
        {
            case Kind.TypeParameter:
                checkTypeParameter(node);
                break;
            case Kind.Parameter:
                checkParameter(node);
                break;
            case Kind.PropertyDeclaration:
                checkPropertyDeclaration(node);
                break;
            case Kind.PropertySignature:
                checkPropertySignature(node);
                break;
            case Kind.ConstructorType:
            case Kind.FunctionType:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.IndexSignature:
                checkSignatureDeclaration(node);
                break;
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                checkMethodDeclaration(node);
                break;
            case Kind.ClassStaticBlockDeclaration:
                checkClassStaticBlockDeclaration(node);
                break;
            case Kind.Constructor:
                checkConstructorDeclaration(node);
                break;
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                checkAccessorDeclaration(node);
                break;
            case Kind.TypeReference:
                checkTypeReferenceNode(node);
                break;
            case Kind.TypePredicate:
                checkTypePredicate(node);
                break;
            case Kind.TypeQuery:
                checkTypeQuery(node);
                break;
            case Kind.TypeLiteral:
                checkTypeLiteral(node);
                break;
            case Kind.ArrayType:
                checkArrayType(node);
                break;
            case Kind.TupleType:
                checkTupleType(node);
                break;
            case Kind.UnionType:
            case Kind.IntersectionType:
                checkUnionOrIntersectionType(node);
                break;
            case Kind.ParenthesizedType:
            case Kind.OptionalType:
            case Kind.RestType:
                node.ForEachChild(checkSourceElement);
                break;
            case Kind.ThisType:
                checkThisType(node);
                break;
            case Kind.TypeOperator:
                checkTypeOperator(node);
                break;
            case Kind.ConditionalType:
                checkConditionalType(node);
                break;
            case Kind.InferType:
                checkInferType(node);
                break;
            case Kind.TemplateLiteralType:
                checkTemplateLiteralType(node);
                break;
            case Kind.ImportType:
                checkImportType(node);
                break;
            case Kind.NamedTupleMember:
                checkNamedTupleMember(node);
                break;
            case Kind.IndexedAccessType:
                checkIndexedAccessType(node);
                break;
            case Kind.MappedType:
                checkMappedType(node);
                break;
            case Kind.FunctionDeclaration:
                checkFunctionDeclaration(node);
                break;
            case Kind.Block:
            case Kind.ModuleBlock:
                checkBlock(node);
                break;
            case Kind.VariableStatement:
                checkVariableStatement(node);
                break;
            case Kind.ExpressionStatement:
                checkExpressionStatement(node);
                break;
            case Kind.IfStatement:
                checkIfStatement(node);
                break;
            case Kind.DoStatement:
                checkDoStatement(node);
                break;
            case Kind.WhileStatement:
                checkWhileStatement(node);
                break;
            case Kind.ForStatement:
                checkForStatement(node);
                break;
            case Kind.ForInStatement:
                checkForInStatement(node);
                break;
            case Kind.ForOfStatement:
                checkForOfStatement(node);
                break;
            case Kind.ContinueStatement:
            case Kind.BreakStatement:
                checkBreakOrContinueStatement(node);
                break;
            case Kind.ReturnStatement:
                checkReturnStatement(node);
                break;
            case Kind.WithStatement:
                checkWithStatement(node);
                break;
            case Kind.SwitchStatement:
                checkSwitchStatement(node);
                break;
            case Kind.LabeledStatement:
                checkLabeledStatement(node);
                break;
            case Kind.ThrowStatement:
                checkThrowStatement(node);
                break;
            case Kind.TryStatement:
                checkTryStatement(node);
                break;
            case Kind.VariableDeclaration:
                checkVariableDeclaration(node);
                break;
            case Kind.BindingElement:
                checkBindingElement(node);
                break;
            case Kind.ClassDeclaration:
                checkClassDeclaration(node);
                break;
            case Kind.InterfaceDeclaration:
                checkInterfaceDeclaration(node);
                break;
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                checkTypeAliasDeclaration(node);
                break;
            case Kind.EnumDeclaration:
                checkEnumDeclaration(node);
                break;
            case Kind.EnumMember:
                checkEnumMember(node);
                break;
            case Kind.ModuleDeclaration:
                checkModuleDeclaration(node);
                break;
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                checkImportDeclaration(node);
                break;
            case Kind.ImportEqualsDeclaration:
                checkImportEqualsDeclaration(node);
                break;
            case Kind.ExportDeclaration:
                checkExportDeclaration(node);
                break;
            case Kind.ExportAssignment:
                checkExportAssignment(node);
                break;
            case Kind.EmptyStatement:
                checkGrammarStatementInAmbientContext(node);
                break;
            case Kind.DebuggerStatement:
                checkGrammarStatementInAmbientContext(node);
                break;
            case Kind.MissingDeclaration:
                checkMissingDeclaration(node);
                break;
            case Kind.JSDocNonNullableType:
            case Kind.JSDocNullableType:
            case Kind.JSDocAllType:
            case Kind.JSDocTypeLiteral:
                checkJSDocType(node);
                break;
        }
    }
}

public static partial class CheckerUtil
{
    internal static bool isPrimitiveTypeName(string s) =>
        s == "any" || s == "string" || s == "number" || s == "boolean" || s == "never" || s == "unknown";

    internal static bool isES2015OrLaterConstructorName(string s) =>
        s == "Promise" || s == "Symbol" || s == "Map" || s == "WeakMap" || s == "Set" || s == "WeakSet";

    internal static IEnumerable<Symbol> getPrimitiveTypeAliasSuggestions(SymbolTable symbols)
    {
        foreach (var (builtinName, suggestion) in primitiveTypeAliasSuggestions())
        {
            if (symbols.Lookup(builtinName).ok)
            {
                yield return suggestion;
            }
        }
    }

    internal static bool isImmediatelyUsedInInitializerOfBlockScopedVariable(Node declaration, Node usage, Node declContainer)
    {
        switch (declaration.Parent.Parent.Kind)
        {
            case Kind.VariableStatement:
            case Kind.ForStatement:
            case Kind.ForOfStatement:
                // variable statement/for/for-of statement case,
                // use site should not be inside variable declaration (initializer of declaration or binding element)
                if (isSameScopeDescendentOf(usage, declaration, declContainer))
                {
                    return true;
                }
                break;
        }
        // ForIn/ForOf case - use site should not be used in expression part
        var grandparent = declaration.Parent.Parent;
        return AstUtil.IsForInOrOfStatement(grandparent) && isSameScopeDescendentOf(usage, grandparent.Expression(), declContainer);
    }

    // Starting from 'initial' node walk up the parent chain until 'stopAt' node is reached.
    // If at any point current node is equal to 'parent' node - return true.
    // If current node is an IIFE, continue walking up.
    // Return false if 'stopAt' node is reached or isFunctionLike(current) === true.
    internal static bool isSameScopeDescendentOf(Node initial, Node parent, Node stopAt)
    {
        if (parent == null)
        {
            return false;
        }
        for (var n = initial; n != null; n = n.Parent)
        {
            if (n == parent)
            {
                return true;
            }
            if (n == stopAt || AstUtil.IsFunctionLike(n) && (AstUtil.GetImmediatelyInvokedFunctionExpression(n) == null || (AstUtil.GetFunctionFlags(n) & FunctionFlags.AsyncGenerator) != 0))
            {
                return false;
            }
        }
        return false;
    }

    // isPropertyImmediatelyReferencedWithinDeclaration is used for detecting ES-standard class field use-before-def errors
    internal static bool isPropertyImmediatelyReferencedWithinDeclaration(Node declaration, Node usage, bool stopAtAnyPropertyDeclaration)
    {
        // always legal if usage is after declaration
        if (usage.End() > declaration.End())
        {
            return false;
        }
        // still might be legal if usage is deferred (e.g. x: any = () => this.x)
        // otherwise illegal if immediately referenced within the declaration (e.g. x: any = this.x)
        for (var node = usage; node != null && node != declaration; node = node.Parent)
        {
            switch (node.Kind)
            {
                case Kind.ArrowFunction:
                    return false;
                case Kind.PropertyDeclaration:
                    // even when stopping at any property declaration, they need to come from the same class
                    return stopAtAnyPropertyDeclaration &&
                        ((AstUtil.IsPropertyDeclaration(declaration) && node.Parent == declaration.Parent) ||
                            (AstUtil.IsParameterPropertyDeclaration(declaration, declaration.Parent) && node.Parent == declaration.Parent.Parent));
                case Kind.Block:
                    switch (node.Parent.Kind)
                    {
                        case Kind.MethodDeclaration:
                        case Kind.GetAccessor:
                        case Kind.SetAccessor:
                            return false;
                    }
                    break;
            }
        }
        return true;
    }
}
