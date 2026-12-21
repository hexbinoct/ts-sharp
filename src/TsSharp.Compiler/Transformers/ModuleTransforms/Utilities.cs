// Ported from TypeScript v7.1.2: tsc/internal/transformers/moduletransforms/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.OutputPathing;
using TsSharp.Printing;
using TsSharp.TsPath;

namespace TsSharp.Transformers.ModuleTransforms;

public static partial class ModuleTransformsUtil
{
    internal static bool isDeclarationNameOfEnumOrNamespace(EmitContext emitContext, Node node)
    {
        var original = emitContext.MostOriginal(node);
        if (original != null && original.Parent != null)
        {
            switch (original.Parent.Kind)
            {
                case Kind.EnumDeclaration:
                case Kind.ModuleDeclaration:
                    return original == original.Parent.Name();
            }
        }
        return false;
    }

    internal static Node rewriteModuleSpecifier(EmitContext emitContext, Node node, CompilerOptions compilerOptions, ExtensionRewrite[] rewrites, CaseSensitivity caseSensitivity, SourceFile sourceFile, Func<RootedFilePath, string> getMapperExtension)
    {
        if (node == null || !AstUtil.IsStringLiteralLike(node) || !compilerOptions.RewriteRelativeImportExtensions.IsTrue())
        {
            return node;
        }
        var specifier = TsPathUtil.ToModuleSpecifier(node.Text());
        var importRewrites = ContentMapperUtil.RewritesForImport(rewrites, sourceFile.FileName(), specifier, getMapperExtension, caseSensitivity);
        if (!specifier.ShouldRewriteExtension(importRewrites, caseSensitivity))
        {
            return node;
        }
        var (updatedSpecifier, rewritten) = specifier.RewriteExtension(importRewrites, caseSensitivity);
        var updatedText = updatedSpecifier.AsString();
        if (!rewritten)
        {
            updatedText = TsPathUtil.ChangeExtension(node.Text(), OutputPathsUtil.GetOutputExtension(node.Text(), compilerOptions.Jsx));
        }
        if (updatedText != node.Text())
        {
            Node updated;
            if (AstUtil.IsStringLiteral(node))
            {
                updated = emitContext.Factory.NewStringLiteral(updatedText, node.AsStringLiteral().TokenFlags);
            }
            else
            {
                updated = emitContext.Factory.NewNoSubstitutionTemplateLiteral(updatedText, node.AsNoSubstitutionTemplateLiteral().TemplateFlags);
            }
            emitContext.SetOriginal(updated, node);
            emitContext.AssignCommentAndSourceMapRanges(updated, node);
            return updated;
        }
        return node;
    }

    internal static Node createEmptyImports(NodeFactory factory)
    {
        return factory.NewExportDeclaration(
            null, /*modifiers*/
            false, /*isTypeOnly*/
            factory.NewNamedExports(factory.NewNodeList(null)),
            null, /*moduleSpecifier*/
            null /*attributes*/);
    }

    /// <summary>
    /// Get the name of a target module from an import/export declaration as should be written in the emitted output.
    /// The emitted output name can be different from the input if:
    ///  1. The module has a /// &lt;amd-module name="&lt;new name&gt;" /&gt;
    ///  2. --out or --outFile is used, making the name relative to the rootDir
    ///     3- The containing SourceFile has an entry in renamedDependencies for the import as requested by some module loaders (e.g. System).
    ///
    /// Otherwise, a new StringLiteral node representing the module name will be returned.
    /// </summary>
    internal static Node getExternalModuleNameLiteral(NodeFactory factory, Node importNode /*ImportDeclaration | ExportDeclaration | ImportEqualsDeclaration | ImportCall*/, SourceFile sourceFile, object host /*EmitHost*/, EmitResolver resolver, CompilerOptions compilerOptions)
    {
        var moduleName = AstUtil.GetExternalModuleName(importNode);
        if (moduleName != null && AstUtil.IsStringLiteral(moduleName))
        {
            var name = tryGetModuleNameFromDeclaration(importNode, host, factory, resolver, compilerOptions);
            if (name == null)
            {
                name = tryRenameExternalModule(factory, moduleName, sourceFile);
            }
            if (name == null)
            { // !!! propagate token flags (will produce new diffs)
                name = factory.NewStringLiteral(moduleName.Text(), TokenFlags.None);
            }
            return name;
        }
        return null;
    }

    /// <summary>
    /// Get the name of a module as should be written in the emitted output.
    /// The emitted output name can be different from the input if:
    ///  1. The module has a /// &lt;amd-module name="&lt;new name&gt;" /&gt;
    ///  2. --out or --outFile is used, making the name relative to the rootDir
    ///
    /// Otherwise, a new StringLiteral node representing the module name will be returned.
    /// </summary>
    internal static Node tryGetModuleNameFromFile(NodeFactory factory, SourceFile file, object host /*EmitHost*/, CompilerOptions options)
    {
        if (file == null)
        {
            return null;
        }
        // !!!
        // if file.moduleName {
        // 	return factory.createStringLiteral(file.moduleName)
        // }
        return null;
    }

    internal static Node tryGetModuleNameFromDeclaration(Node declaration /*ImportEqualsDeclaration | ImportDeclaration | ExportDeclaration | ImportCall*/, object host /*EmitHost*/, NodeFactory factory, EmitResolver resolver, CompilerOptions compilerOptions)
    {
        if (resolver == null)
        {
            return null;
        }
        return tryGetModuleNameFromFile(factory, resolver.GetExternalModuleFileFromDeclaration(declaration), host, compilerOptions);
    }

    /// <summary>Resolves a local path to a path which is absolute to the base of the emit</summary>
    internal static string getExternalModuleNameFromPath(object host /*ResolveModuleNameResolutionHost*/, string fileName, string referencePath)
    {
        // !!!
        return "";
    }

    /// <summary>
    /// Some bundlers (SystemJS builder) sometimes want to rename dependencies.
    /// Here we check if alternative name was provided for a given moduleName and return it if possible.
    /// </summary>
    internal static Node tryRenameExternalModule(NodeFactory factory, Node moduleName, SourceFile sourceFile)
    {
        // !!!
        return null;
    }

    internal static bool isFileLevelReservedGeneratedIdentifier(EmitContext emitContext, Node name)
    {
        var info = emitContext.GetAutoGenerateInfo(name);
        return info != null &&
            info.Flags.IsFileLevel() &&
            info.Flags.IsOptimistic() &&
            info.Flags.IsReservedInNestedScopes();
    }

    /// <summary>
    /// A simple inlinable expression is an expression which can be copied into multiple locations
    /// without risk of repeating any sideeffects and whose value could not possibly change between
    /// any such locations
    /// </summary>
    internal static bool isSimpleInlineableExpression(Node expression)
    {
        return !AstUtil.IsIdentifier(expression) && TransformersUtil.IsSimpleCopiableExpression(expression);
    }
}
