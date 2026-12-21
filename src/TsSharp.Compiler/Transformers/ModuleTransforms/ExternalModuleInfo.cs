// Ported from TypeScript v7.1.2: tsc/internal/transformers/moduletransforms/externalmoduleinfo.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Printing;

namespace TsSharp.Transformers.ModuleTransforms;

internal sealed class externalModuleInfo
{
    internal List<Node> externalImports; // ImportDeclaration | ImportEqualsDeclaration | ExportDeclaration. imports and reexports of other external modules
    internal MultiMap<string, ExportSpecifier> exportSpecifiers = new(); // Maps local names to their associated export specifiers (excludes reexports)
    internal MultiMap<Node, Node> exportedBindings = new(); // Maps local declarations to their associated export aliases
    internal List<Node> exportedNames; // all exported names in the module, both local and re-exported, excluding the names of locally exported function declarations
    internal OrderedSet<Node> exportedFunctions = new(); // all of the top-level exported function declarations
    internal ExportAssignment exportEquals; // an export=/module.exports= declaration if one was present
    internal bool hasExportStarsToExportValues; // whether this module contains export*
}

internal sealed class externalModuleInfoCollector
{
    internal SourceFile sourceFile;
    internal CompilerOptions compilerOptions;
    internal EmitContext emitContext;
    internal ReferenceResolver resolver;
    internal Set<string> uniqueExports = new();
    internal bool hasExportDefault;
    internal externalModuleInfo output;

    internal externalModuleInfo collect()
    {
        var hasImportStar = false;
        var hasImportDefault = false;
        foreach (var node in sourceFile.Statements.Nodes)
        {
            // Look through NotEmittedStatement to find elided export= declarations
            // (e.g., `declare export = x` is elided by the type eraser but must still be collected)
            if (AstUtil.IsNotEmittedStatement(node))
            {
                var original = emitContext.MostOriginal(node);
                if (original != null && AstUtil.IsExportAssignment(original))
                {
                    var n = original.AsExportAssignment();
                    if (n.IsExportEquals && output.exportEquals == null)
                    {
                        output.exportEquals = n;
                    }
                }
                continue;
            }
            switch (node.Kind)
            {
                case Kind.ImportDeclaration:
                {
                    // import "mod"
                    // import x from "mod"
                    // import * as x from "mod"
                    // import { x, y } from "mod"
                    var n = node.AsImportDeclaration();
                    addExternalImport(node);
                    if (!hasImportStar && ModuleTransformsUtil.getImportNeedsImportStarHelper(n))
                    {
                        hasImportStar = true;
                    }
                    if (!hasImportDefault && ModuleTransformsUtil.getImportNeedsImportDefaultHelper(n))
                    {
                        hasImportDefault = true;
                    }
                    break;
                }

                case Kind.ImportEqualsDeclaration:
                {
                    var n = node.AsImportEqualsDeclaration();
                    if (AstUtil.IsExternalModuleReference(n.ModuleReference))
                    {
                        // import x = require("mod")
                        addExternalImport(node);
                    }
                    break;
                }

                case Kind.ExportDeclaration:
                {
                    var n = node.AsExportDeclaration();
                    if (n.ModuleSpecifier != null)
                    {
                        // export * from "mod"
                        // export * as ns from "mod"
                        // export { x, y } from "mod"
                        addExternalImport(node);
                        if (n.ExportClause == null)
                        {
                            // export * from "mod"
                            output.hasExportStarsToExportValues = true;
                        }
                        else if (AstUtil.IsNamedExports(n.ExportClause))
                        {
                            // export { x, y } from "mod"
                            addExportedNamesForExportDeclaration(n);
                            if (!hasImportDefault)
                            {
                                hasImportDefault = ModuleTransformsUtil.containsDefaultReference(n.ExportClause);
                            }
                        }
                        else
                        {
                            // export * as ns from "mod"
                            var name = n.ExportClause.AsNamespaceExport().Name();
                            var nameText = name.Text();
                            if (addUniqueExport(nameText))
                            {
                                addExportedBinding(node, name);
                                addExportedName(name);
                            }
                            // we use the same helpers for `export * as ns` as we do for `import * as ns`
                            hasImportStar = true;
                        }
                    }
                    else
                    {
                        // export { x, y }
                        addExportedNamesForExportDeclaration(node.AsExportDeclaration());
                    }
                    break;
                }

                case Kind.ExportAssignment:
                {
                    var n = node.AsExportAssignment();
                    if (n.IsExportEquals && output.exportEquals == null)
                    {
                        // export = x
                        output.exportEquals = n;
                    }
                    break;
                }

                case Kind.VariableStatement:
                {
                    var n = node.AsVariableStatement();
                    if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Export))
                    {
                        foreach (var decl in n.DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
                        {
                            collectExportedVariableInfo(decl);
                        }
                    }
                    break;
                }

                case Kind.FunctionDeclaration:
                {
                    var n = node.AsFunctionDeclaration();
                    if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Export))
                    {
                        addExportedFunctionDeclaration(n, null /*name*/, AstUtil.HasSyntacticModifier(node, ModifierFlags.Default));
                    }
                    break;
                }

                case Kind.ClassDeclaration:
                {
                    var n = node.AsClassDeclaration();
                    if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Export))
                    {
                        if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Default))
                        {
                            // export default class { }
                            if (!hasExportDefault)
                            {
                                var name = n.Name();
                                if (name == null)
                                {
                                    name = emitContext.Factory.NewGeneratedNameForNode(node);
                                }
                                addExportedBinding(node, name);
                                hasExportDefault = true;
                            }
                        }
                        else
                        {
                            // export class x { }
                            var name = n.Name();
                            if (name != null)
                            {
                                if (addUniqueExport(name.Text()))
                                {
                                    addExportedBinding(node, name);
                                    addExportedName(name);
                                }
                            }
                        }
                    }
                    break;
                }
            }
        }

        return output;
    }

    internal bool addUniqueExport(string name)
    {
        if (!uniqueExports.Has(name))
        {
            uniqueExports.Add(name);
            return true;
        }
        return false;
    }

    internal void addExportedBinding(Node decl, Node name)
    {
        output.exportedBindings.Add(emitContext.MostOriginal(decl), name);
    }

    internal void addExternalImport(Node node /*ImportDeclaration | ImportEqualsDeclaration | ExportDeclaration*/)
    {
        (output.externalImports ??= new()).Add(node);
    }

    internal void addExportedName(Node name)
    {
        (output.exportedNames ??= new()).Add(name);
    }

    internal void addExportedNamesForExportDeclaration(ExportDeclaration node)
    {
        foreach (var specifier in node.ExportClause.Elements())
        {
            var specifierNameText = specifier.Name().Text();
            if (addUniqueExport(specifierNameText))
            {
                var name = specifier.PropertyNameOrName();
                if (name.Kind != Kind.StringLiteral)
                {
                    if (node.ModuleSpecifier == null)
                    {
                        output.exportSpecifiers.Add(name.Text(), specifier.AsExportSpecifier());
                    }

                    var decl = resolver.GetReferencedImportDeclaration(emitContext.MostOriginal(name));
                    if (decl == null)
                    {
                        decl = resolver.GetReferencedValueDeclaration(emitContext.MostOriginal(name));
                    }
                    if (decl != null)
                    {
                        if (decl.Kind == Kind.FunctionDeclaration)
                        {
                            uniqueExports.Delete(specifierNameText);
                            addExportedFunctionDeclaration(decl.AsFunctionDeclaration(), specifier.Name(), AstUtil.ModuleExportNameIsDefault(specifier.Name()));
                            continue;
                        }
                        addExportedBinding(decl, specifier.Name());
                    }
                }

                addExportedName(specifier.Name());
            }
        }
    }

    internal void addExportedFunctionDeclaration(FunctionDeclaration node, Node name, bool isDefault)
    {
        output.exportedFunctions.Add(emitContext.MostOriginal(node.AsNode()));
        if (isDefault)
        {
            // export default function() { }
            // function x() { } + export { x as default };
            if (!hasExportDefault)
            {
                if (name == null)
                {
                    name = emitContext.Factory.NewGeneratedNameForNode(node.AsNode());
                }
                addExportedBinding(node.AsNode(), name);
                hasExportDefault = true;
            }
        }
        else
        {
            // export function x() { }
            // function x() { } + export { x }
            if (name == null)
            {
                name = node.Name();
            }
            var nameText = name.Text();
            if (addUniqueExport(nameText))
            {
                addExportedBinding(node.AsNode(), name);
            }
        }
    }

    internal void collectExportedVariableInfo(Node decl /*VariableDeclaration | BindingElement*/)
    {
        if (AstUtil.IsBindingPattern(decl.Name()))
        {
            foreach (var element in decl.Name().Elements())
            {
                var e = element.AsBindingElement();
                if (e.Name() != null)
                {
                    collectExportedVariableInfo(element);
                }
            }
        }
        else if (!emitContext.HasAutoGenerateInfo(decl.Name()))
        {
            var text = decl.Name().Text();
            if (addUniqueExport(text))
            {
                addExportedName(decl.Name());
                if (TransformersUtil.IsLocalName(emitContext, decl.Name()))
                {
                    addExportedBinding(decl, decl.Name());
                }
            }
        }
    }
}

public static partial class ModuleTransformsUtil
{
    internal static externalModuleInfo collectExternalModuleInfo(SourceFile sourceFile, CompilerOptions compilerOptions, EmitContext emitContext, ReferenceResolver resolver)
    {
        var c = new externalModuleInfoCollector
        {
            sourceFile = sourceFile,
            compilerOptions = compilerOptions,
            emitContext = emitContext,
            resolver = resolver,
            output = new externalModuleInfo(),
        };
        return c.collect();
    }

    internal const string externalHelpersModuleNameText = "tslib";

    internal static Node createExternalHelpersImportDeclarationIfNeeded(EmitContext emitContext, SourceFile sourceFile, CompilerOptions compilerOptions, ModuleKind fileModuleKind, bool hasExportStarsToExportValues, bool hasImportStar, bool hasImportDefault) /*ImportDeclaration | ImportEqualsDeclaration*/
    {
        if (compilerOptions.ImportHelpers.IsTrue() && AstUtil.IsEffectiveExternalModule(sourceFile, compilerOptions))
        {
            var moduleKind = compilerOptions.GetEmitModuleKind();
            var helpers = getImportedHelpers(emitContext, sourceFile);
            if (fileModuleKind == ModuleKind.CommonJS || fileModuleKind == ModuleKind.None && moduleKind == ModuleKind.CommonJS)
            {
                // When we emit to a non-ES module, generate a synthetic `import tslib = require("tslib")` to be further transformed.
                var externalHelpersModuleName = getOrCreateExternalHelpersModuleNameIfNeeded(emitContext, sourceFile, compilerOptions, helpers, hasExportStarsToExportValues, hasImportStar || hasImportDefault, fileModuleKind);
                if (externalHelpersModuleName != null)
                {
                    var externalHelpersImportDeclaration = emitContext.Factory.NewImportEqualsDeclaration(
                        null, /*modifiers*/
                        false, /*isTypeOnly*/
                        externalHelpersModuleName,
                        emitContext.Factory.NewExternalModuleReference(emitContext.Factory.NewStringLiteral(externalHelpersModuleNameText, TokenFlags.None)));
                    emitContext.AddEmitFlags(externalHelpersImportDeclaration, EmitFlags.EFCustomPrologue);
                    return externalHelpersImportDeclaration;
                }
            }
            else
            {
                // When we emit as an ES module, generate an `import` declaration that uses named imports for helpers.
                // If we cannot determine the implied module kind under `module: preserve` we assume ESM.
                string[] helperNames = null;
                foreach (var helper in CoreUtil.AsSpan(helpers))
                {
                    var importName = helper.ImportName;
                    if (importName.Length > 0)
                    {
                        helperNames = CoreUtil.AppendIfUnique(helperNames, importName);
                    }
                }
                if (helperNames != null && helperNames.Length > 0)
                {
                    GoSort.SortFunc<string>(helperNames, StringUtil.CompareStringsCaseSensitive);
                    // Alias the imports if the names are used somewhere in the file.
                    // NOTE: We don't need to care about global import collisions as this is a module.

                    var importSpecifiers = CoreUtil.Map(helperNames, name =>
                    {
                        if (emitContext.IsFileLevelUniqueName(sourceFile, name, null /*hasGlobalName*/))
                        {
                            return emitContext.Factory.NewImportSpecifier(false /*isTypeOnly*/, null /*propertyName*/, emitContext.Factory.NewIdentifier(name));
                        }
                        else
                        {
                            return emitContext.Factory.NewImportSpecifier(false /*isTypeOnly*/, emitContext.Factory.NewIdentifier(name), emitContext.Factory.NewUnscopedHelperName(name));
                        }
                    });
                    var namedBindings = emitContext.Factory.NewNamedImports(emitContext.Factory.NewNodeList(importSpecifiers));
                    var parseNode = emitContext.MostOriginal(sourceFile.AsNode());
                    emitContext.AddEmitFlags(parseNode, EmitFlags.EFExternalHelpers);

                    var externalHelpersImportDeclaration = emitContext.Factory.NewImportDeclaration(
                        null, /*modifiers*/
                        emitContext.Factory.NewImportClause(Kind.Unknown /*phaseModifier*/, null /*name*/, namedBindings),
                        emitContext.Factory.NewStringLiteral(externalHelpersModuleNameText, TokenFlags.None),
                        null /*attributes*/);

                    emitContext.AddEmitFlags(externalHelpersImportDeclaration, EmitFlags.EFCustomPrologue);
                    return externalHelpersImportDeclaration;
                }
            }
        }
        return null;
    }

    internal static List<EmitHelper> getImportedHelpers(EmitContext emitContext, SourceFile sourceFile)
    {
        List<EmitHelper> helpers = null;
        foreach (var helper in CoreUtil.AsSpan(emitContext.GetEmitHelpers(sourceFile.AsNode())))
        {
            if (!helper.Scoped)
            {
                (helpers ??= new()).Add(helper);
            }
        }
        return helpers;
    }

    internal static Node getOrCreateExternalHelpersModuleNameIfNeeded(EmitContext emitContext, SourceFile node, CompilerOptions compilerOptions, List<EmitHelper> helpers, bool hasExportStarsToExportValues, bool hasImportStarOrImportDefault, ModuleKind fileModuleKind)
    {
        var externalHelpersModuleName = emitContext.GetExternalHelpersModuleName(node);
        if (externalHelpersModuleName != null)
        {
            return externalHelpersModuleName;
        }

        var create = (helpers?.Count ?? 0) > 0 ||
            (hasExportStarsToExportValues || hasImportStarOrImportDefault) &&
                fileModuleKind < ModuleKind.System;

        if (create)
        {
            externalHelpersModuleName = emitContext.Factory.NewUniqueName(externalHelpersModuleNameText);
            emitContext.SetExternalHelpersModuleName(node, externalHelpersModuleName);
        }

        return externalHelpersModuleName;
    }

    internal static bool isNamedDefaultReference(Node e /*ImportSpecifier | ExportSpecifier*/)
    {
        return AstUtil.ModuleExportNameIsDefault(e.PropertyNameOrName());
    }

    internal static bool containsDefaultReference(Node node /*NamedImportBindings | NamedExportBindings*/)
    {
        return node != null && (AstUtil.IsNamedImports(node) || AstUtil.IsNamedExports(node)) && CoreUtil.Some<Node>(node.Elements(), isNamedDefaultReference);
    }

    internal static bool getExportNeedsImportStarHelper(ExportDeclaration node)
    {
        return AstUtil.GetNamespaceDeclarationNode(node.AsNode()) != null;
    }

    internal static bool getImportNeedsImportStarHelper(ImportDeclaration node)
    {
        if (AstUtil.GetNamespaceDeclarationNode(node.AsNode()) != null)
        {
            return true;
        }
        if (node.ImportClause == null)
        {
            return false;
        }
        var bindings = node.ImportClause.AsImportClause().NamedBindings;
        if (bindings == null)
        {
            return false;
        }
        if (!AstUtil.IsNamedImports(bindings))
        {
            return false;
        }
        var namedImports = bindings.AsNamedImports();
        var defaultRefCount = 0;
        foreach (var binding in namedImports.Elements.Nodes)
        {
            if (isNamedDefaultReference(binding))
            {
                defaultRefCount++;
            }
        }
        // Import star is required if there's default named refs mixed with non-default refs, or if theres non-default refs and it has a default import
        return (defaultRefCount > 0 && defaultRefCount != namedImports.Elements.Nodes.Length) || ((namedImports.Elements.Nodes.Length - defaultRefCount) != 0 && AstUtil.IsDefaultImport(node.AsNode()));
    }

    internal static bool getImportNeedsImportDefaultHelper(ImportDeclaration node)
    {
        // Import default is needed if there's a default import or a default ref and no other refs (meaning an import star helper wasn't requested)
        return !getImportNeedsImportStarHelper(node) && (AstUtil.IsDefaultImport(node.AsNode()) || (node.ImportClause != null &&
            containsDefaultReference(node.ImportClause.AsImportClause().NamedBindings)));
    }
}
