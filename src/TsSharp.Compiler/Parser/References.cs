// Ported from TypeScript v7.1.2: tsc/internal/parser/references.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Parsing;

public static partial class ParserUtil
{
    internal static void collectExternalModuleReferences(SourceFile file)
    {
        foreach (var node in file.Statements.Nodes)
        {
            collectModuleReferences(file, node, false /*inAmbientModule*/);
        }

        if ((file.Flags & NodeFlags.PossiblyContainsDynamicImport) != 0 || AstUtil.IsInJSFile(file.AsNode()))
        {
            AstUtil.ForEachDynamicImportOrRequireCall(file /*includeTypeSpaceImports*/, true /*requireStringLiteralLikeArgument*/, true, (node, moduleSpecifier) =>
            {
                AstUtil.SetImportsOfSourceFile(file, append(file.Imports(), moduleSpecifier));
                return false;
            });
        }
    }

    private static Node[] append(Node[] imports, Node node)
    {
        // Go: append(file.Imports(), x). PERF-neutral: imports are few.
        if (imports == null || imports.Length == 0)
        {
            return [node];
        }
        var result = new Node[imports.Length + 1];
        imports.CopyTo(result, 0);
        result[^1] = node;
        return result;
    }

    internal static void collectModuleReferences(SourceFile file, Node node, bool inAmbientModule)
    {
        if (AstUtil.IsAnyImportOrReExport(node))
        {
            var moduleNameExpr = AstUtil.GetExternalModuleName(node);
            // TypeScript 1.0 spec (April 2014): 12.1.6
            // An ExternalImportDeclaration in an AmbientExternalModuleDeclaration may reference other external modules
            // only through top - level external module names. Relative external module names are not permitted.
            if (moduleNameExpr != null && AstUtil.IsStringLiteral(moduleNameExpr))
            {
                var moduleName = moduleNameExpr.Text();
                if (moduleName != "" && (!inAmbientModule || !TsPathUtil.IsExternalModuleNameRelative(moduleName)))
                {
                    AstUtil.SetImportsOfSourceFile(file, append(file.Imports(), moduleNameExpr));
                    // !!! removed `&& p.currentNodeModulesDepth == 0`
                    if (file.UsesUriStyleNodeCoreModules != Tristate.TSTrue && !file.IsDeclarationFile)
                    {
                        if (moduleName.StartsWith("node:", System.StringComparison.Ordinal) && !CoreUtil.ExclusivelyPrefixedNodeCoreModules.Contains(moduleName))
                        {
                            // Presence of `node:` prefix takes precedence over unprefixed node core modules
                            file.UsesUriStyleNodeCoreModules = Tristate.TSTrue;
                        }
                        else if (file.UsesUriStyleNodeCoreModules == Tristate.TSUnknown && CoreUtil.UnprefixedNodeCoreModules.Contains(moduleName))
                        {
                            // Avoid `unprefixedNodeCoreModules.has` for every import
                            file.UsesUriStyleNodeCoreModules = Tristate.TSFalse;
                        }
                    }
                }
            }
            return;
        }
        if (AstUtil.IsModuleDeclaration(node) && AstUtil.IsAmbientModule(node) && (inAmbientModule || AstUtil.HasSyntacticModifier(node, ModifierFlags.Ambient) || file.IsDeclarationFile))
        {
            var nameText = node.AsModuleDeclaration().Name().Text();
            // Ambient module declarations can be interpreted as augmentations for some existing external modules.
            // This will happen in two cases:
            // - if current file is external module then module augmentation is a ambient module declaration defined in the top level scope
            // - if current file is not external module then module augmentation is an ambient module declaration with non-relative module name
            //   immediately nested in top level ambient module declaration .
            if (AstUtil.IsExternalModule(file) || (inAmbientModule && !TsPathUtil.IsExternalModuleNameRelative(nameText)))
            {
                file.ModuleAugmentations ??= new();
                file.ModuleAugmentations.Add(node.AsModuleDeclaration().Name());
            }
            else if (!inAmbientModule)
            {
                file.AmbientModuleNames ??= new();
                file.AmbientModuleNames.Add(nameText);
                // An AmbientExternalModuleDeclaration declares an external module.
                // This type of declaration is permitted only in the global module.
                // The StringLiteral must specify a top - level external module name.
                // Relative external module names are not permitted
                // NOTE: body of ambient module is always a module block, if it exists
                if (node.Body() != null)
                {
                    foreach (var statement in node.Body().Statements())
                    {
                        collectModuleReferences(file, statement, true /*inAmbientModule*/);
                    }
                }
            }
        }
    }
}
