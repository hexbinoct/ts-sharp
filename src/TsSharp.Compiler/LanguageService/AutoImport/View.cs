// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/view.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.PackageJsonParsing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using Program = TsSharp.Compiling.Program;
using UserPreferences = TsSharp.ModuleSpecifiers.UserPreferences;

namespace TsSharp.LanguageServices.AutoImport;

public enum QueryKind
{
    WordPrefix,
    ExactMatch,
    CaseInsensitiveMatch,
}

public sealed partial class View
{
    private readonly Registry registry;
    internal readonly SourceFile importingFile;
    private readonly PathKey importingFilePath;
    internal readonly Program program;
    private readonly Checker checker;
    private readonly UserPreferences preferences;
    private readonly ProjectID projectID;

    private ModuleSpecifierEnding[] allowedEndings;
    private readonly Set<string> conditions;
    private Tristate shouldUseUriStyleNodeCoreModules;
    private MultiMap<ModuleID, existingImport> existingImports;
    private bool? shouldUseRequireForFixes;

    internal View(Registry registry, SourceFile importingFile, ProjectID projectID, Program program, Checker typeChecker, in UserPreferences preferences)
    {
        this.registry = registry;
        this.importingFile = importingFile;
        importingFilePath = (importingFile.CanonicalSourceFile() ?? importingFile).PathKey();
        this.program = program;
        checker = typeChecker;
        this.projectID = projectID;
        this.preferences = preferences;
        conditions = CollectionsUtil.NewSetFromItems<string>(
            ModuleUtil.GetConditions(program.Options(), program.GetDefaultResolutionModeForFile(importingFile)));
        shouldUseUriStyleNodeCoreModules = LsUtilities.ShouldUseUriStyleNodeCoreModules(importingFile, program);
    }

    private ModuleSpecifierEnding[] getAllowedEndings() =>
        allowedEndings ??= ModuleSpecifiersUtil.GetAllowedEndingsInPreferredOrder(
            preferences,
            program,
            program.Options(),
            importingFile,
            "",
            program.GetDefaultResolutionModeForFile(importingFile));

    public List<Export> Search(string query, QueryKind kind) => search(kind switch
    {
        QueryKind.WordPrefix => bucket => bucket.Index.SearchWordPrefix(query),
        QueryKind.ExactMatch => bucket => bucket.Index.Find(query, true),
        QueryKind.CaseInsensitiveMatch => bucket => bucket.Index.Find(query, false),
        _ => throw new InvalidOperationException("unreachable"),
    });

    public List<Export> SearchByExportID(ExportID id) => search(bucket =>
    {
        List<Export> result = [];
        foreach (var e in bucket.Index.entries)
        {
            if (e.ExportID == id)
            {
                result.Add(e);
            }
        }
        return result;
    });

    private List<Export> search(Func<RegistryBucket, List<Export>> searchFn)
    {
        List<Export> results = [];

        RegistryBucket projectBucket = null;
        registry.projects?.TryGetValue(projectID, out projectBucket);
        if (projectBucket != null)
        {
            foreach (var e in searchFn(projectBucket))
            {
                if (!e.ModuleID.IsFile(importingFile.PathKey()))
                {
                    // Don't auto-import from the importing file itself
                    results.Add(e);
                }
            }
        }

        // Compute the set of packages accessible to the importing file.
        // This includes packages from package.json dependencies (aggregated from ancestor directories)
        // plus packages that are directly imported by the project's program files.
        // If no package.json is found, allowedPackages remains null and all packages are allowed.
        Set<string> allowedPackages = null;
        importingFile.PathKey().Parent().ForEachAncestorDirectory(dirPath =>
        {
            if (registry.directories.TryGetValue(dirPath, out var dir) && dir.packageJson.Exists() && dir.packageJson.Contents.Parseable)
            {
                // Initialize to empty set if this is the first package.json we've seen
                allowedPackages ??= new Set<string>();
                AutoImportUtil.addPackageJsonDependencies(dir.packageJson.Contents, allowedPackages);
            }
            return (false, false);
        });
        // If we found at least one package.json, also include packages directly imported by the project
        if (allowedPackages != null && projectBucket != null)
        {
            allowedPackages = allowedPackages.UnionedWith(projectBucket.ResolvedPackageNames);
        }

        var excludePackages = new HashSet<string>();
        importingFile.PathKey().Parent().ForEachAncestorDirectory(dirPath =>
        {
            if (registry.nodeModules != null && registry.nodeModules.TryGetValue(dirPath, out var nodeModulesBucket))
            {
                foreach (var e in searchFn(nodeModulesBucket))
                {
                    // Exclude packages found in lower node_modules (shadowing).
                    // If allowedPackages is null, no package.json was found, so include all packages.
                    // Otherwise, only include packages that are dependencies or directly imported.
                    if (!excludePackages.Contains(e.PackageName) && (allowedPackages == null || allowedPackages.Has(e.PackageName)))
                    {
                        results.Add(e);
                    }
                }

                // As we go up the directory tree, exclude packages found in lower node_modules
                foreach (string pkgName in nodeModulesBucket.PackageFiles.Keys)
                {
                    excludePackages.Add(pkgName);
                }
            }
            return (false, false);
        });
        return results;
    }

    private readonly record struct exportGroupKey(ExportID target, string name, string ambientModuleOrPackageName)
    {
        /// <summary>PERF: there are rarely two with the same target.</summary>
        public override int GetHashCode() => target.GetHashCode();
    }

    public List<FixAndExport> GetCompletions(string prefix, Position position, bool forJSX, bool isTypeOnlyLocation)
    {
        var results = Search(prefix, QueryKind.WordPrefix);

        // Go goes through the groups in random order. Here it is the order in which they were found.
        var grouped = new Dictionary<exportGroupKey, List<Export>>(results.Count);
        foreach (var e in results)
        {
            string name = e.Name();
            if (!ScannerUtil.IsIdentifierText(name, LanguageVariant.Standard))
            {
                continue;
            }
            if (forJSX && ScannerUtil.IsIntrinsicJsxName(name) && !e.IsRenameable())
            {
                continue;
            }
            string ambientModuleOrPackageName = e.AmbientModuleName() is var ambient and not "" ? ambient : e.PackageName;
            if ((e.PackageName == "@types/node" || e.Path.ContainsLowercaseDirectorySequence("/node_modules/@types/node/")) &&
                CoreUtil.UnprefixedNodeCoreModules.Contains(ambientModuleOrPackageName))
            {
                // Group URI-style and non-URI style node core modules together so the ranking logic
                // is allowed to drop one if an explicit preference is detected.
                ambientModuleOrPackageName = "node:" + ambientModuleOrPackageName;
            }
            var key = new exportGroupKey(e.Target != default ? e.Target : e.ExportID, name, ambientModuleOrPackageName);
            ref var group = ref CollectionsMarshal.GetValueRefOrAddDefault(grouped, key, out _);
            group ??= [];
            int i = 0;
            while (i < group.Count && group[i].ExportID != e.ExportID)
            {
                i++;
            }
            if (i == group.Count)
            {
                group.Add(e);
                continue;
            }
            var ex = group[i];
            group[i] = new Export
            {
                ModuleID = e.ModuleID,
                ExportName = e.ExportName,
                ModuleFileName = e.ModuleFileName,
                UnresolvedModuleSpecifier = e.UnresolvedModuleSpecifier,
                PackageName = e.PackageName,
                IsTypeOnly = e.IsTypeOnly || ex.IsTypeOnly,
                Syntax = (ExportSyntax)Math.Min((byte)e.Syntax, (byte)ex.Syntax),
                Flags = e.Flags | ex.Flags,
                ScriptElementKind = (ScriptElementKind)Math.Min((int)e.ScriptElementKind, (int)ex.ScriptElementKind),
                ScriptElementKindModifiers = e.ScriptElementKindModifiers | ex.ScriptElementKindModifiers,
                localName = e.localName,
                Target = e.Target,
                Path = e.Path,
            };
        }

        var fixes = new List<FixAndExport>(results.Count);
        List<FixAndExport> fixesForGroup = [];
        Comparison<FixAndExport> compareFixes = (a, b) => CompareFixesForRanking(a.Fix, b.Fix);
        foreach (var exps in grouped.Values)
        {
            fixesForGroup.Clear();
            foreach (var e in exps)
            {
                foreach (var fix in GetFixes(e, forJSX, isTypeOnlyLocation, position))
                {
                    fixesForGroup.Add(new FixAndExport(fix, e));
                }
            }
            if (CoreUtil.MinAllFunc(CollectionsMarshal.AsSpan(fixesForGroup), compareFixes) is { } best)
            {
                fixes.AddRange(best);
            }
        }

        // The client will do additional sorting by SortText and Label, so we don't
        // need to consider the name in our sorting here; we only need to produce a
        // stable relative ordering between completions that the client will consider
        // equivalent.
        GoSort.SortFunc(CollectionsMarshal.AsSpan(fixes), (a, b) => CompareFixesForSorting(a.Fix, b.Fix));

        return fixes;
    }
}

public sealed record FixAndExport(Fix Fix, Export Export);

public static partial class AutoImportUtil
{
    public static View NewView(Registry registry, SourceFile importingFile, ProjectID projectID, Program program, Checker typeChecker, UserPreferences preferences) =>
        new(registry, importingFile, projectID, program, typeChecker, preferences);
}
