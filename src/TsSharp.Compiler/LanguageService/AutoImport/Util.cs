// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.WrapVfs;
using static TsSharp.Ast.AstUtil;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.LanguageServices.AutoImport;

/// <summary>
/// The checkers that extract the exports of a project's files, as many as run at the same time.
/// Go waits for a free checker when all are in use. A thread of the pool must not, so here the work group that uses the
/// checkers runs at most <see cref="MaxSize"/> functions at once, and there always is one.
/// </summary>
internal sealed class CheckerPool(Checking.Program program)
{
    public static readonly int MaxSize = Environment.ProcessorCount;

    private readonly ConcurrentBag<Checker> pool = [];
    private int created;

    public Checker Get()
    {
        if (pool.TryTake(out var checker))
        {
            return checker;
        }
        Interlocked.Increment(ref created);
        return CheckerUtil.NewChecker(program, null).Item1;
    }

    public void Return(Checker checker) => pool.Add(checker);

    public int CreatedCount() => created;
}

internal sealed class ResolutionHost(IFS fs, RootedDirectoryPath currentDirectory) : IResolutionHost
{
    public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;

    public IFS FS() => fs;
}

public static partial class AutoImportUtil
{
    /// <summary>The file name is empty for an ambient module.</summary>
    internal static (ModuleID moduleID, RootedFilePath fileName, bool ok) tryGetModuleIDAndFileNameOfModuleSymbol(Symbol symbol)
    {
        if (!symbol.IsExternalModule())
        {
            return default;
        }
        var decl = GetNonAugmentationDeclaration(symbol);
        if (decl == null)
        {
            return default;
        }
        if (decl.Kind == Kind.SourceFile)
        {
            return (fileModuleID(decl.AsSourceFile().PathKey()), decl.AsSourceFile().FileName(), true);
        }
        if (IsModuleWithStringLiteralName(decl))
        {
            return (ambientModuleID(decl.Name().Text()), default, true);
        }
        return default;
    }

    /// <summary>
    /// wordIndices splits an identifier into its constituent words based on camelCase and snake_case conventions
    /// by returning the starting indices of each word. The first index is always 0.
    ///   - CamelCase
    ///     ^    ^
    ///   - snake_case
    ///     ^     ^
    ///   - ParseURL
    ///     ^    ^
    ///   - __proto__
    ///     ^
    /// </summary>
    internal static void wordIndices(ReadOnlySpan<char> s, ref ValueListBuilder<int> indices)
    {
        int size;
        for (int index = 0; index < s.Length; index += size)
        {
            int rune = decodeRune(s, index, out size);
            if (index == 0)
            {
                indices.Append(index);
                continue;
            }
            if (rune == '_')
            {
                if (index + 1 < s.Length && s[index + 1] != '_')
                {
                    indices.Append(index + 1);
                }
                continue;
            }
            // UTF16: Go looks for a lower case letter one byte after the start of this one, so it never finds one after a
            // letter that is not ASCII.
            if (CharUtil.IsUpper(rune) &&
                (CharUtil.IsLower(CharUtil.CodePointBefore(s, index, out _)) ||
                    rune < CharUtil.RuneSelf && index + 1 < s.Length && CharUtil.IsLower(decodeRune(s, index + 1, out _))))
            {
                indices.Append(index);
            }
        }
    }

    internal static Set<string> getPackageNamesInNodeModules(RootedDirectoryPath nodeModulesDir, IFS fs)
    {
        var packageNames = new Set<string>();
        if (nodeModulesDir.AsPath().BaseName() != "node_modules")
        {
            throw new InvalidOperationException("nodeModulesDir is not a node_modules directory");
        }
        // A missing node_modules directory yields no entries (GetAccessibleEntries returns
        // empty), so there's no need to check existence first: a deleted node_modules is
        // handled upstream in updateBucketAndDirectoryExistence, which drops the bucket.
        foreach (string baseName in fs.GetAccessibleEntries(nodeModulesDir).Directories ?? [])
        {
            if (baseName[0] == '.')
            {
                continue;
            }
            if (baseName[0] == '@')
            {
                var scopedDirPath = nodeModulesDir.ResolveDirectory(baseName);
                foreach (string scopedPackageDirName in fs.GetAccessibleEntries(scopedDirPath).Directories ?? [])
                {
                    string scopedBaseName = TsPathUtil.GetBaseFileName(scopedPackageDirName);
                    string name = TsPathUtil.CombinePaths(baseName, scopedBaseName);
                    packageNames.Add(baseName == "@types" ? ModuleUtil.GetPackageNameFromTypesPackageName(name) : name);
                }
                continue;
            }
            packageNames.Add(baseName);
        }
        return packageNames;
    }

    internal static string getDefaultLikeExportNameFromDeclaration(Symbol symbol)
    {
        foreach (var d in symbol.Declarations() ?? [])
        {
            // "export default" in this case. See `ExportAssignment`for more details.
            if (IsExportAssignment(d))
            {
                var innerExpression = SkipOuterExpressions(d.Expression(), OuterExpressionKinds.OEKAll);
                if (IsIdentifier(innerExpression))
                {
                    return innerExpression.Text();
                }
                continue;
            }
            // "export { ~ as default }"
            if (IsExportSpecifier(d) && d.Symbol().Flags() == SymbolFlags.Alias && d.PropertyName() != null)
            {
                if (d.PropertyName().Kind == Kind.Identifier)
                {
                    return d.PropertyName().Text();
                }
                continue;
            }
            // GH#52694
            if (GetNameOfDeclaration(d) is { Kind: Kind.Identifier } name)
            {
                return name.Text();
            }
            if (symbol.Parent() != null && !CheckerUtil.IsExternalModuleSymbol(symbol.Parent()))
            {
                return symbol.Parent().Name();
            }
        }
        return "";
    }

    internal static Set<string> getResolvedPackageNames(Context ctx, Program program)
    {
        var rawNames = program.ResolvedPackageNames();
        var unresolvedPackageNames = program.UnresolvedPackageNames();

        // Normalize @types/ package names to their actual package names
        // (e.g., "@types/react" → "react"). ResolvedPackageNames can contain
        // @types names when the program resolves an import like "react" to
        // "@types/react/index.d.ts" via the PackageId.Name field.
        var resolvedPackageNames = new Set<string>(rawNames.Len());
        foreach (string name in rawNames.Keys() ?? [])
        {
            resolvedPackageNames.Add(ModuleUtil.GetPackageNameFromTypesPackageName(name));
        }

        foreach (string name in program.Options().Types ?? [])
        {
            if (name != "*")
            {
                resolvedPackageNames.Add(ModuleUtil.GetPackageNameFromTypesPackageName(name));
            }
        }

        if (unresolvedPackageNames.Len() > 0)
        {
            var (checker, done) = program.GetTypeChecker(ctx);
            try
            {
                foreach (string name in unresolvedPackageNames.Keys())
                {
                    if (checker.TryFindAmbientModule(name) is { } symbol)
                    {
                        var declaringFile = GetSourceFileOfModule(symbol);
                        string packageName = ModuleSpecifiersUtil.GetPackageNameFromDirectory(declaringFile.FileName().AsPath());
                        if (packageName != "")
                        {
                            resolvedPackageNames.Add(ModuleUtil.GetPackageNameFromTypesPackageName(packageName));
                        }
                    }
                }
            }
            finally
            {
                done();
            }
        }
        return resolvedPackageNames;
    }

    /// <summary>
    /// addProjectReferenceOutputMappings adds output .d.ts to source file mappings
    /// from a program's project references to the provided map.
    /// This is used during node_modules bucket building to redirect extraction
    /// from output files to source files when the output is from a project reference.
    /// </summary>
    internal static void addProjectReferenceOutputMappings(Program program, Dictionary<PathKey, RootedFilePath> result)
    {
        foreach (var @ref in program.GetResolvedProjectReferences() ?? [])
        {
            if (@ref == null)
            {
                continue;
            }
            @ref.ParseInputOutputNames();
            foreach (var (outputDtsPath, mapping) in @ref.OutputDtsToProjectReference() ?? [])
            {
                // Only add if not already present (first program wins)
                result.TryAdd(outputDtsPath, mapping.Source);
            }
        }
    }

    /// <summary>
    /// addPackageJsonDependencies adds all dependencies and peerDependencies from a package.json
    /// to the given set, canonicalizing @types package names to their base names.
    /// </summary>
    internal static void addPackageJsonDependencies(PackageJson contents, Set<string> deps) =>
        contents.RangeDependencies((name, _, field) =>
        {
            // Edge cases that could make us blow up probably
            if (name is not ("" or "@types/") && name[0] != '.' && field is "dependencies" or "peerDependencies")
            {
                deps.Add(ModuleUtil.GetPackageNameFromTypesPackageName(name));
            }
            return true;
        });

    /// <summary>
    /// getPackageRealpathFuncs returns functions to transform between symlink and realpath for files within a package.
    /// It calls FS.Realpath once per package directory and uses prefix substitution for files within that directory,
    /// avoiding expensive realpath syscalls for each file. For files outside the package (e.g. re-exported
    /// dependencies reached through node_modules symlinks), it resolves the file's directory realpath once,
    /// finds the symlink boundary (the package root where the symlink lives), and caches that prefix mapping.
    /// All subsequent files under the same symlinked package directory use prefix substitution with no syscalls.
    /// </summary>
    internal static (Func<RootedFilePath, RootedFilePath> toRealpath, Func<RootedFilePath, RootedFilePath> toSymlink) getPackageRealpathFuncs(IFS fs, RootedDirectoryPath packageDirectory)
    {
        var realPackageDirectory = TsPathUtil.RootedDirectoryPathFromPath(fs.Realpath(packageDirectory.AsPath()));
        bool isSymlinked = realPackageDirectory != packageDirectory;
        // Cache of package-directory-level symlink→realpath prefix mappings for
        // external packages encountered via re-exports. Keyed by the node_modules
        // package directory (e.g. "/app/node_modules/dep"), so all files under
        // that package reuse a single realpath lookup.
        var dirCache = new Dictionary<RootedDirectoryPath, RootedDirectoryPath>();
        RootedFilePath toRealpath(RootedFilePath fileName)
        {
            // Fast path: files within the package use prefix substitution.
            if (isSymlinked && fileName.RelativeTo(packageDirectory) is (var inPackage, true))
            {
                return realPackageDirectory.ResolveRelativeFile(inPackage);
            }
            // Files outside the package (e.g. re-exports into symlinked deps):
            // find the node_modules package directory, resolve it once, and cache.
            var filePackageDir = ModuleUtil.NodeModulePackageRootForFile(fileName);
            if (filePackageDir.IsEmpty)
            {
                return fileName;
            }
            // The wrapped FS also calls Realpath while traversing directories.
            // The two parses differ only when the path may be a package root,
            // so establish its kind before using the package cache.
            var directory = TsPathUtil.RootedDirectoryPathFromPath(fileName.AsPath());
            var directoryPackage = ModuleUtil.NodeModulePackageRootForDirectory(directory);
            if (directoryPackage != filePackageDir && fs.DirectoryExists(directory))
            {
                filePackageDir = directoryPackage;
            }
            if (!dirCache.TryGetValue(filePackageDir, out var realDir))
            {
                realDir = TsPathUtil.RootedDirectoryPathFromPath(fs.Realpath(filePackageDir.AsPath()));
                dirCache.Add(filePackageDir, realDir);
            }
            return realDir == filePackageDir ? fileName : realDir.ResolveRelativeFile(fileName.RelativeTo(filePackageDir).Item1);
        }

        if (!isSymlinked)
        {
            return (toRealpath, static fileName => fileName);
        }
        // toSymlink only handles files within the package directory (reversing the
        // packageDir→realPackageDir substitution). It does not handle arbitrary external
        // paths; callers should only use it for files known to be within the package.
        return (toRealpath, fileName => fileName.RelativeTo(realPackageDirectory) is (var relative, true)
            ? packageDirectory.ResolveRelativeFile(relative)
            : fileName);
    }

    /// <summary>
    /// Go starts with the options in <c>registryBuilder.resolverOptions</c>, which nothing sets. Without
    /// <paramref name="realpath"/>, the resolver uses the one of the host.
    /// </summary>
    internal static DefaultResolver getModuleResolver(RegistryCloneHost host, RootedDirectoryPath currentDirectory, Func<RootedFilePath, RootedFilePath> realpath) =>
        ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ResolutionHost(
                realpath == null
                    ? host.FS()
                    : WrapVfsUtil.Wrap(host.FS(), new Replacements { Realpath = path => realpath(TsPathUtil.RootedFilePathFromPath(path)).AsPath() }),
                currentDirectory),
            CompilerOptions = CompilerOptions.EmptyCompilerOptions,
        });
}
