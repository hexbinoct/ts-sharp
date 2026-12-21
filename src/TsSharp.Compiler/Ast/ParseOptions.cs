// Ported from TypeScript v7.1.2: tsc/internal/ast/parseoptions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Ast;

public struct SourceFileParseOptions
{
    public RootedFilePath FileName;
    public PathKey PathKey;
    public ExternalModuleIndicatorOptions ExternalModuleIndicatorOptions;
}

public struct ExternalModuleIndicatorOptions
{
    public bool JSX;
    public bool Force;
}

public static partial class AstUtil
{
    public static ExternalModuleIndicatorOptions GetExternalModuleIndicatorOptions(RootedFilePath fileName, CompilerOptions options, SourceFileMetaData metadata)
    {
        if (fileName.IsDeclarationFile())
        {
            return default;
        }

        switch (options.GetEmitModuleDetectionKind())
        {
            case ModuleDetectionKind.Force:
                // All non-declaration files are modules, declaration files still do the usual isFileProbablyExternalModule
                return new ExternalModuleIndicatorOptions { Force = true };
            case ModuleDetectionKind.Legacy:
                // Files are modules if they have imports, exports, or import.meta
                return default;
            case ModuleDetectionKind.Auto:
                // If module is nodenext or node16, all esm format files are modules
                // If jsx is react-jsx or react-jsxdev then jsx tags force module-ness
                // otherwise, the presence of import or export statments (or import.meta) implies module-ness
                return new ExternalModuleIndicatorOptions
                {
                    JSX = options.Jsx == JsxEmit.ReactJSX || options.Jsx == JsxEmit.ReactJSXDev,
                    Force = isFileForcedToBeModuleByFormat(fileName, options, metadata),
                };
            default:
                return default;
        }
    }

    private static readonly string[] isFileForcedToBeModuleByFormatExtensions = [TsPathUtil.ExtensionCjs, TsPathUtil.ExtensionCts, TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionMts];

    internal static bool isFileForcedToBeModuleByFormat(RootedFilePath fileName, CompilerOptions options, SourceFileMetaData metadata)
    {
        // Excludes declaration files - they still require an explicit `export {}` or the like
        // for back compat purposes. The only non-declaration files _not_ forced to be a module are `.js` files
        // that aren't esm-mode (meaning not in a `type: module` scope).
        if (GetImpliedNodeFormatForEmitWorker(fileName, options.GetEmitModuleKind(), metadata) == ModuleKind.ESNext || fileName.ExtensionIsOneOf(isFileForcedToBeModuleByFormatExtensions))
        {
            return true;
        }
        return false;
    }

    public static void SetExternalModuleIndicator(SourceFile file, ExternalModuleIndicatorOptions opts) =>
        file.ExternalModuleIndicator = getExternalModuleIndicator(file, opts);

    internal static Node getExternalModuleIndicator(SourceFile file, ExternalModuleIndicatorOptions opts)
    {
        if (file.ScriptKind == ScriptKind.JSON)
        {
            return null;
        }

        var node = isFileProbablyExternalModule(file);
        if (node != null)
        {
            return node;
        }

        if (file.IsDeclarationFile)
        {
            return null;
        }

        if (opts.JSX)
        {
            node = isFileModuleFromUsingJSXTag(file);
            if (node != null)
            {
                return node;
            }
        }

        if (opts.Force)
        {
            return file;
        }

        return null;
    }

    internal static Node isFileProbablyExternalModule(SourceFile sourceFile)
    {
        foreach (var statement in sourceFile.Statements.Nodes)
        {
            if (isAnExternalModuleIndicatorNode(statement))
            {
                return statement;
            }
        }
        return getImportMetaIfNecessary(sourceFile);
    }

    internal static bool isAnExternalModuleIndicatorNode(Node node) =>
        HasSyntacticModifier(node, ModifierFlags.Export) ||
        IsImportEqualsDeclaration(node) && IsExternalModuleReference(node.AsImportEqualsDeclaration().ModuleReference) ||
        IsImportDeclaration(node) || IsExportAssignment(node) || IsExportDeclaration(node);

    internal static Node getImportMetaIfNecessary(SourceFile sourceFile)
    {
        if ((sourceFile.Flags & NodeFlags.PossiblyContainsImportMeta) != 0)
        {
            return findChildNode(sourceFile, IsImportMeta);
        }
        return null;
    }

    internal static Node findChildNode(Node root, System.Func<Node, bool> check)
    {
        Node result = null;
        bool Visit(Node node)
        {
            if (check(node))
            {
                result = node;
                return true;
            }
            return node.ForEachChild(Visit);
        }
        Visit(root);
        return result;
    }

    internal static Node isFileModuleFromUsingJSXTag(SourceFile file) => walkTreeForJSXTags(file);

    /// <summary>
    /// This is a somewhat unavoidable full tree walk to locate a JSX tag - `import.meta` requires the same, but we
    /// avoid that walk (or parts of it) if at all possible using the `PossiblyContainsImportMeta` node flag.
    /// Unfortunately, there's no `NodeFlag` space to do the same for JSX.
    /// </summary>
    internal static Node walkTreeForJSXTags(Node node)
    {
        Node found = null;

        bool Visitor(Node node)
        {
            if (found != null)
            {
                return true;
            }
            if ((node.SubtreeFacts() & SubtreeFacts.SubtreeContainsJsx) == 0)
            {
                return false;
            }
            if (IsJsxOpeningLikeElement(node) || IsJsxFragment(node))
            {
                found = node;
                return true;
            }
            return node.ForEachChild(Visitor);
        }
        Visitor(node);

        return found;
    }
}
